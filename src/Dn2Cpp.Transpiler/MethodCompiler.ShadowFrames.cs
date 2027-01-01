using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private bool _unobservableLeaf;
    private int _valueFieldAccesses;

    // The runtime reads the current thread's shadow stack on capture or
    // throw. A leaf without either operation or a call cannot expose its
    // frame. Restrict this proof to scalar arithmetic on ordinary structs.
    // Synchronized bodies, stack locations and synthesized bodies retain
    // the normal guard. No property of the caller is required.
    private bool IsUnobservableLeaf(List<Instruction> insns)
    {
        var owner = _method.DeclaringClass;
        if (_module.IsTargetFramework || !owner.IsValueType || owner.GenericArity != 0 || owner.IsIntrinsicType
            || _method.IsSynchronized || _method.IsUnmanagedCallersOnly || _method.IsRuntimeAsync
            || _method.IsObfuscationTarget || _method.IsSynthetic || _method.Context.MethodArgs.Length != 0
            || _tracePoints is not null || _usedRgctx || _nativeTask || _c.EmitWebGcLiveness
            || _c.EmitCooperativeGcPolls || _c.IsHotUpdate)
            return false;

        bool IsOperand(TypeDesc? type) => IsScalar(type) || type?.Class == owner && type.Kind == TypeKind.Class;
        if (!_method.Signature.ReturnType.IsVoid && !IsOperand(_method.Signature.ReturnType))
            return false;
        foreach (var parameter in _method.Signature.ParameterTypes)
            if (!IsOperand(parameter)) return false;
        foreach (var local in _locals)
            if (!IsOperand(local.Type)) return false;

        int fields = 0;
        foreach (var insn in insns)
        {
            var op = insn.OpCode;
            if (op is ILOpCode.Ldfld or ILOpCode.Stfld)
            {
                fields++;
                continue;
            }
            // No div/rem, checked arithmetic or conversions, static data,
            // boxing, indirect memory accesses, calls or allocations.
            if (ILDecoder.IsBranch(op) || op is ILOpCode.Nop or ILOpCode.Ret or ILOpCode.Dup or ILOpCode.Pop
                or >= ILOpCode.Ldarg_0 and <= ILOpCode.Stloc_3
                or ILOpCode.Ldarg_s or ILOpCode.Ldarg or ILOpCode.Ldloc_s or ILOpCode.Ldloc
                or ILOpCode.Stloc_s or ILOpCode.Stloc
                or >= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_r8
                or >= ILOpCode.Ceq and <= ILOpCode.Clt_un
                or >= ILOpCode.Add and <= ILOpCode.Mul
                or >= ILOpCode.And and <= ILOpCode.Conv_u8
                or ILOpCode.Conv_r_un or ILOpCode.Conv_u2 or ILOpCode.Conv_u1 or ILOpCode.Conv_i or ILOpCode.Conv_u)
                continue;
            return false;
        }
        // An instance opcode can actually name a static field or a
        // runtime intrinsic. Count only the normal lowered accesses.
        return fields == _valueFieldAccesses;
    }

    private static bool IsScalar(TypeDesc? t) => t is
    {
        Kind: TypeKind.Primitive, IsCanonPlaceholder: false,
        Primitive: >= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.Double
            or PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr
    };

    private void ObserveValueField(ClassInfo owner, FieldInfo field, StackEntry receiver)
    {
        if (_c.ShadowStackEnabled && owner == _method.DeclaringClass && !field.IsStatic
            && receiver.Kind is StackKind.Ptr or StackKind.Struct && IsScalar(field.Type))
            _valueFieldAccesses++;
    }
}
