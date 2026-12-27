using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Keep the first row on the normal path. A run replaces only the varying
    // ldstr operand and the final lvalue. Calls, null checks, cctor guards and
    // write barriers still use their ordinary lowering.
    private const int AssignmentWidth = 7;
    private const int MinimumAssignments = 32;
    private int _checkedAssignmentsUntil;
    private bool _indexedAssignmentKey;
    private FieldInfo? _indexedAssignmentField;

    private bool TryEmitAssignmentRun(List<Instruction> il, int start, MethodBodyBlock body, out int consumed)
    {
        consumed = 0;
        if (start < _checkedAssignmentsUntil || il.Count - start < MinimumAssignments * AssignmentWidth
            || _method.Name != ".ctor" || _method.IsStatic || _method.IsRuntimeAsync || _method.IsSynchronized
            || _method.IsHotPath || _method.IsObfuscationTarget || _method.RgctxParam
            || _c.Phase != EmitPhase.Emission || ParallelWorker || SharedTrial || _backend is not ConsoleBackend
            || _c.IsHotUpdate || _c.ShadowStackEnabled || _c.EmitWebGcLiveness
            || !body.ExceptionRegions.IsEmpty || _labels.Count != 0 || _testedLoads is not null || _stack.Count != 0
            || _constrained is not null || _readonlyAddress || _nullReceiverDictionaryChecks is { Count: > 0 }
            || _args.Count != 2 || _args[0].Kind != StackKind.Ref || _args[1].Kind != StackKind.Ref)
            return false;

        // A token is compared only in this body and instantiation context.
        // Do not collect matching calls across a different row, even with
        // equal signatures. The callee may throw or inspect the partial result.
        int end = start;
        while (il.Count - end >= AssignmentWidth
            && il[end].OpCode == ILOpCode.Ldarg_0 && il[end + 1].OpCode == ILOpCode.Ldarg_1
            && il[end + 2].OpCode == ILOpCode.Ldstr && il[end + 2].Token == il[start + 2].Token
            && il[end + 3].OpCode == ILOpCode.Ldstr
            && il[end + 4].OpCode == ILOpCode.Newobj && il[end + 4].Token == il[start + 4].Token
            && il[end + 5].OpCode == ILOpCode.Callvirt && il[end + 5].Token == il[start + 5].Token
            && il[end + 6].OpCode == ILOpCode.Stfld)
            end += AssignmentWidth;
        _checkedAssignmentsUntil = end;
        int count = (end - start) / AssignmentWidth;
        if (count < MinimumAssignments)
            return false;
        if (_liveness is not null)
            for (int i = start; i < end; i++)
                if (!_liveness.LiveAt(il[i].Offset) || _liveness.ElidedAt(il[i].Offset))
                    return false;

        var fields = new FieldInfo[count];
        try
        {
            if (!CheckAssignmentRun(il, start, fields))
                return false;
        }
        catch (Exception ex) when (!Compilation.IsMustEscape(ex))
        {
            // Nothing has been emitted. Let the normal path handle the site.
            return false;
        }

        // The first row also preserves the first-use order of the key
        // constructor and the dispatcher relative to other literal requests.
        TranslateRow(start, indexed: false);
        var indices = new int[count - 1];
        int maximum = 0;
        for (int i = 1; i < count; i++)
        {
            int token = il[start + i * AssignmentWidth + 3].Token;
            int index = _literals.GetOrAddIndex(_reader.GetUserString(SRME.UserStringHandle(token)));
            indices[i - 1] = index;
            maximum = Math.Max(maximum, index);
        }

        Emit("{");
        EmitTable("assignmentKeys", indices, maximum <= ushort.MaxValue ? "uint16_t" : "uint32_t");
        Emit($"using AssignmentOwner = {_method.DeclaringClass.CppStructName};");
        Emit($"static constexpr decltype(&AssignmentOwner::{fields[1].CppName}) assignmentMembers[] = {{");
        for (int i = 1; i < fields.Length; i++)
            Emit($"    &AssignmentOwner::{fields[i].CppName},");
        Emit("};");
        Emit("static_assert(dn2cpp_array_count(assignmentMembers) == dn2cpp_array_count(assignmentKeys), \"assignment count\");");
        Emit("for (size_t assignmentRow = 0; assignmentRow < dn2cpp_array_count(assignmentMembers); ++assignmentRow) {");
        TranslateRow(start + AssignmentWidth, indexed: true);
        Emit("}");
        Emit("}");
        consumed = end - start - 1;
        return true;

        void TranslateRow(int first, bool indexed)
        {
            try
            {
                for (int part = 0; part < AssignmentWidth; part++)
                {
                    _insnBodyStart = _body.Length;
                    _indexedAssignmentKey = indexed && part == 3;
                    _indexedAssignmentField = indexed && part == 6 ? fields[1] : null;
                    TranslateWithPendingReferenceBarriers(il[first + part]);
                    // If the ordinary store ever moves to an alternative path,
                    // do not silently direct all writes to the representative.
                    if (_indexedAssignmentKey || _indexedAssignmentField is not null)
                        throw new InvalidOperationException("An indexed assignment bypassed its operand.");
                }
                if (_stack.Count != 0)
                    throw new InvalidOperationException("Unbalanced initialization row.");
            }
            finally
            {
                _indexedAssignmentKey = false;
                _indexedAssignmentField = null;
            }
        }
    }

    private bool CheckAssignmentRun(List<Instruction> il, int first, FieldInfo[] fields)
    {
        var owner = _method.DeclaringClass;
        if (owner.IsValueType || owner.IsDelegate || owner.IsInterface || owner.IsExplicitLayout
            || owner.GenericArity != 0 || owner.LayoutPack != 0 || owner.InlineArrayLength != 0
            || !OrdinaryOwner(owner) || _args[0].CppType != owner.CppStructPtrName)
            return false;

        var constructor = ResolveMethodHandle(SRME.EntityHandle(il[first + 4].Token), "newobj");
        var call = ResolveMethodHandle(SRME.EntityHandle(il[first + 5].Token), "callvirt");
        if (!OrdinaryOwner(constructor.DeclaringClass) || !PlainKeyConstructor(constructor)
            || !Compilation.IsGvmCall(call) || Compilation.IsCanonicalMethod(call)
            || !OrdinaryOwner(call.DeclaringClass) || call.DeclaringClass != _args[1].Type?.Class
            || call.Signature.ParameterTypes is not [{ Kind: TypeKind.Class, Class: { } key }]
            || key != constructor.DeclaringClass
            || call.Signature.ReturnType is not
                { Kind: TypeKind.Class, Class: { IsValueType: false, IntrinsicCppName: null } result })
            return false;

        var receiver = new StackEntry(_args[0].Name, StackKind.Ref, _args[0].CppType);
        var distinct = new HashSet<FieldDefinitionHandle>();
        for (int i = 0; i < fields.Length; i++)
        {
            int token = il[first + i * AssignmentWidth + 6].Token;
            if (SRME.EntityHandle(token).Kind != HandleKind.FieldDefinition)
                return false;
            var (declaring, field) = ResolveField(token, ILOpCode.Stfld);
            if (declaring != owner || field.DeclaringClass != owner || field.IsStatic || field.IsLiteral
                || field.IsThreadStatic || field.ByValArraySize >= 0 || field.CppAccess != field.CppName
                || field.Handle != (FieldDefinitionHandle)SRME.EntityHandle(token) || !distinct.Add(field.Handle)
                || field.Type.Kind != TypeKind.Class || field.Type.Class != result
                || LayoutFieldType(owner, field) != result.CppStructPtrName
                || !field.Type.ContainsGcReferences() || CoreIntrinsics.HoldsWeakSlot(field)
                || NeedsFieldCopy(owner, field, receiver))
                return false;
            fields[i] = field;
        }
        return true;

        static bool OrdinaryOwner(ClassInfo type) =>
            type.IntrinsicCppName is null && !Compilation.IsFrameworkAssemblyName(type.Module.AssemblyName)
            && !CoreIntrinsics.IsIntrinsicType(type.FullName) && !CoreIntrinsics.RuntimeOwnsTypeInfo(type);
    }

    // Reusing the key temporary is safe only if the constructor cannot expose
    // its address. Permit validation calls on the string arguments, while
    // each load of this must be consumed immediately by a string field store.
    private static bool PlainKeyConstructor(MethodInfo ctor)
    {
        var key = ctor.DeclaringClass;
        if (!key.IsValueType || key.IsEnum || key.IsByRefLike || key.IsExplicitLayout || key.InlineArrayLength != 0
            || key.GenericArity != 0 || ctor.Name != ".ctor" || ctor.IsStatic || ctor.IsSynthetic
            || ctor.Rva == 0 || ctor.PInvoke is not null || ctor.InlineCppBody is not null
            || ctor.Signature.ParameterTypes is not [{ IsString: true }, { IsString: true }]
            || key.Fields.Count(f => !f.IsStatic) != 2)
            return false;
        var body = ctor.Module.PE.GetMethodBody(ctor.Rva);
        if (!body.ExceptionRegions.IsEmpty)
            return false;
        var il = ILDecoder.Decode(body.GetILBytes()!.ToImmutableArrayCompat());
        var written = new HashSet<FieldDefinitionHandle>();
        for (int i = 0; i < il.Count; i++)
        {
            var op = il[i].OpCode;
            if (op is ILOpCode.Ldarg_1 or ILOpCode.Ldarg_2 or ILOpCode.Ldstr or ILOpCode.Call or ILOpCode.Nop)
                continue;
            if (op == ILOpCode.Ret)
                return i == il.Count - 1 && written.Count == 2;
            if (op != ILOpCode.Ldarg_0 || i + 2 >= il.Count
                || il[i + 1].OpCode is not (ILOpCode.Ldarg_1 or ILOpCode.Ldarg_2)
                || il[i + 2].OpCode != ILOpCode.Stfld)
                return false;
            var handle = SRME.EntityHandle(il[i + 2].Token);
            if (handle.Kind != HandleKind.FieldDefinition || !written.Add((FieldDefinitionHandle)handle)
                || !key.Fields.Any(f =>
                    f.Handle == (FieldDefinitionHandle)handle && !f.IsStatic && f.Type.IsString))
                return false;
            i += 2;
        }
        return false;
    }

    private string IndexedAssignmentLValue(FieldInfo field, StackEntry receiver)
    {
        if (_indexedAssignmentField != field || receiver.Kind != StackKind.Ref
            || receiver.CppType != field.DeclaringClass.CppStructPtrName)
            throw new InvalidOperationException("Unexpected assignment field or receiver.");
        _indexedAssignmentField = null;
        return $"(({NullCheckReceiver(receiver)})->*assignmentMembers[assignmentRow])";
    }
}
