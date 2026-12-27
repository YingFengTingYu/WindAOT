namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // A byref may denote another struct's storage even if both fields have
    // the same type. C++ also uses the enclosing struct for alias analysis.
    private bool NeedsFieldCopy(ClassInfo owner, FieldInfo field, StackEntry receiver) =>
        owner.IntrinsicCppName is null && (_c.ContainsVectorStorage(field.Type)
            || _c.ContainsVectorStorage(TypeDesc.MakeClass(owner))
            || owner.IsValueType && receiver.Kind != StackKind.Struct && receiver.DirectStorage != owner.CppStructName
                && CoreIntrinsicTypeMaps.WellKnownPrimitiveCode(owner.FullName) is null);

    private string ByteFieldAddress(ClassInfo owner, FieldInfo field, StackEntry receiver, string? accessType = null)
    {
        _c.NoteNamedStructSymbol(_method, owner.CppStructName);
        string address = receiver.Kind == StackKind.Struct ? $"&({StructLValue(receiver)})" : NullCheckReceiver(receiver);
        // Form the offset from bytes without first assuming an aligned owner.
        string offset = $"offsetof({owner.CppStructName}, {field.CppAccess})";
        if (accessType is not null && receiver.WholeSlotStorage is { } slot && slot != owner.CppStructName)
            return $"dn2cpp_checked_slot_field((void*)({address}), sizeof({slot}), {offset}, sizeof({accessType}))";
        return $"((uint8_t*)({address}) + {offset})";
    }

    private string? CopiedFieldRead(ClassInfo owner, FieldInfo field, StackEntry receiver)
    {
        if (receiver.Kind == StackKind.Struct || !NeedsFieldCopy(owner, field, receiver))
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
