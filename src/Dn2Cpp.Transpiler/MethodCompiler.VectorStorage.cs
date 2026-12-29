using System.Text;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Local to one method. A repeated IL token only suggests a candidate.
    // Bind it during normal resolution, then share exactly the target C++
    // layout expression that an actual byte access would have emitted.
    private FieldOffsetPlan? _fieldOffsets;

    private sealed class FieldOffsetPlan
    {
        private readonly Dictionary<int, int> _uses = new();
        private HashSet<FieldInfo>? _candidates;
        private Dictionary<string, string>? _locals;
        private StringBuilder? _declarations;

        public void CountSite(int token) => _uses[token] = _uses.GetValueOrDefault(token) + 1;

        public void Bind(int token, FieldInfo field)
        {
            if (_uses.GetValueOrDefault(token) >= 3)
                (_candidates ??= new()).Add(field);
        }

        public string Reference(FieldInfo field, string expression, ref int nextTemp)
        {
            if (expression.Length < 32 || _candidates?.Contains(field) != true)
                return expression;

            // The spelling includes the verified layout owner and the full
            // member designator (including an explicit-layout union arm).
            _locals ??= new(StringComparer.Ordinal);
            if (!_locals.TryGetValue(expression, out var local))
            {
                local = $"t{nextTemp++}";
                _locals.Add(expression, local);
                (_declarations ??= new()).Append("    const size_t ").Append(local)
                    .Append(" = ").Append(expression).AppendLine(";");
            }
            return local;
        }

        // Emit before any label or try block. No receiver, address, memory
        // access, or size/slot check is evaluated here.
        public void Declare(StringBuilder code)
        {
            if (_declarations is not null)
                code.Append(_declarations);
        }
    }

    // A byref may denote another struct's storage even if both fields have
    // the same type. C++ also uses the enclosing struct for alias analysis.
    private bool NeedsFieldCopy(ClassInfo owner, FieldInfo field, StackEntry receiver) =>
        owner.IntrinsicCppName is null && (field.HasAliasedObjectSlot
            || _c.ContainsVectorStorage(field.Type)
            || _c.ContainsVectorStorage(TypeDesc.MakeClass(owner))
            || owner.IsValueType && receiver.Kind != StackKind.Struct && receiver.DirectStorage != owner.CppStructName
                && CoreIntrinsicTypeMaps.WellKnownPrimitiveCode(owner.FullName) is null);

    private string ByteFieldAddress(ClassInfo owner, FieldInfo field, StackEntry receiver, string? accessType = null)
    {
        _c.NoteNamedStructSymbol(_method, owner.CppStructName);
        string address = receiver.Kind == StackKind.Struct ? $"&({StructLValue(receiver)})" : NullCheckReceiver(receiver);
        // Form the offset from bytes without first assuming an aligned owner.
        string offset = $"offsetof({owner.CppStructName}, {field.CppAccess})";
        if (_fieldOffsets is not null)
            offset = _fieldOffsets.Reference(field, offset, ref _tempCounter);
        if (accessType is not null && receiver.WholeSlotStorage is { } slot && slot != owner.CppStructName)
            return $"dn2cpp_checked_slot_field((void*)({address}), sizeof({slot}), {offset}, sizeof({accessType}))";
        return $"((uint8_t*)({address}) + {offset})";
    }

    private string? CopiedFieldRead(ClassInfo owner, FieldInfo field, StackEntry receiver)
    {
        // A different reference view may have been stored most recently. Read
        // the pointer bytes without evaluating an inactive C++ union member.
        if ((receiver.Kind == StackKind.Struct && !field.HasAliasedObjectSlot)
            || !NeedsFieldCopy(owner, field, receiver))
            return null;
        string storage = LayoutFieldType(owner, field);
        return CopyFromAddress(storage, ByteFieldAddress(owner, field, receiver, storage));
    }

    private bool TryCopyFieldStore(ClassInfo owner, FieldInfo field, StackEntry receiver, StackEntry value, bool release)
    {
        if (!NeedsFieldCopy(owner, field, receiver))
            return false;
        string storage = LayoutFieldType(owner, field);
        string address = ByteFieldAddress(owner, field, receiver, storage);
        if (release && (CppTypes.KindOf(field.Type) == StackKind.Ref || CoreIntrinsics.HoldsWeakSlot(field)))
            Emit($"dn2cpp_store_release(({storage}*)({address}), {Cast(value, storage)});");
        else
            CopyToAddress(storage, address, Cast(value, storage), release);
        return true;
    }
}
