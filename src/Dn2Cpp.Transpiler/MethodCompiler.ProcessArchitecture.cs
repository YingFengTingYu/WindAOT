using System.Reflection;
using System.Reflection.Metadata;
using Token = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // The host CoreLib has folded these getters into constants. Replace the
    // method bodies so ordinary calls, delegates and reflection all agree.
    private static string? ProcessPropertyExpression(MethodInfo method)
    {
        if (method.Name is not ("get_Size" or "get_Is64BitProcess" or "get_Is64BitOperatingSystem" or "get_ProcessArchitecture"))
            return null;
        var owner = method.DeclaringClass;
        var sig = method.Signature;
        if (method.Module is not { AssemblyName: "System.Private.CoreLib" } || owner.Module != method.Module
            || method.Handle.IsNil || method.Rva == 0 || owner.GenericArity != 0
            || sig.Header.RawValue != 0 || sig.GenericParameterCount != 0 || sig.ParameterTypes.Length != 0)
            return null;
        var reader = method.Module.Reader;
        var definition = reader.GetMethodDefinition(method.Handle);
        const MethodAttributes getter = MethodAttributes.Public | MethodAttributes.Static
            | MethodAttributes.HideBySig | MethodAttributes.SpecialName;
        if (definition.Attributes != getter
            || definition.GetDeclaringType() != owner.Handle || !reader.StringComparer.Equals(definition.Name, method.Name))
            return null;

        bool SystemType(string name) => BinaryIntegerEndianContract.IsNamedType(reader, owner.Handle, "System", name);
        const string interop = "System.Runtime.InteropServices";
        switch (method.Name)
        {
            case "get_Size" when (SystemType("IntPtr") || SystemType("UIntPtr"))
                && sig.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }:
                return "(int32_t)sizeof(intptr_t)";
            case "get_Is64BitProcess" when SystemType("Environment")
                && sig.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }:
                return "(sizeof(void*) == 8 ? 1 : 0)";
            case "get_Is64BitOperatingSystem" when SystemType("Environment")
                && sig.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }:
                return "dn2cpp_env_is_64_bit_os()";
            case "get_ProcessArchitecture" when BinaryIntegerEndianContract.IsNamedType(reader, owner.Handle, interop, "RuntimeInformation")
                && sig.ReturnType is { Kind: TypeKind.Class, Class: { IsEnum: true, EnumUnderlying: PrimitiveTypeCode.Int32, GenericArity: 0 } type }
                && type.Module == method.Module && BinaryIntegerEndianContract.IsNamedType(reader, type.Handle, interop, "Architecture"):
                return "DN2CPP_PROCESS_ARCHITECTURE_ID";
            default:
                return null;
        }
    }

    // Unix CoreLib folds ProcessArchitecture into the negative-result arm
    // of OSArchitecture. Keep its PAL query and s_osArchPlusOne cache: an
    // actual OS value may legitimately differ from this process (e.g. Arm64
    // running Arm). Only replace the fallback literal in the .NET 11 shape.
    private int OSArchitectureFallbackIndex(List<Instruction> il)
    {
        if (_method.Name != "get_OSArchitecture" || _module.AssemblyName != "System.Private.CoreLib"
            || _method.DeclaringClass.Module != _module || !_method.IsStatic
            || !BinaryIntegerEndianContract.IsNamedType(_reader, _method.DeclaringClass.Handle,
                "System.Runtime.InteropServices", "RuntimeInformation")
            || il is not [
                { OpCode: ILOpCode.Ldsfld } read, { OpCode: ILOpCode.Ldc_i4_1 }, { OpCode: ILOpCode.Sub },
                { OpCode: ILOpCode.Stloc_0 }, { OpCode: ILOpCode.Ldloc_0 }, { OpCode: ILOpCode.Ldc_i4_0 },
                { OpCode: ILOpCode.Bge_s or ILOpCode.Bge } cached, { OpCode: ILOpCode.Call } probe,
                { OpCode: ILOpCode.Stloc_0 }, { OpCode: ILOpCode.Ldloc_0 }, { OpCode: ILOpCode.Ldc_i4_0 },
                { OpCode: ILOpCode.Bge_s or ILOpCode.Bge } known,
                { OpCode: >= ILOpCode.Ldc_i4_0 and <= ILOpCode.Ldc_i4_8 or ILOpCode.Ldc_i4_s or ILOpCode.Ldc_i4 },
                { OpCode: ILOpCode.Stloc_0 }, { OpCode: ILOpCode.Ldloc_0 } update, { OpCode: ILOpCode.Ldc_i4_1 },
                { OpCode: ILOpCode.Add }, { OpCode: ILOpCode.Stsfld } write,
                { OpCode: ILOpCode.Ldloc_0 } result, { OpCode: ILOpCode.Ret }]
            || cached.Operand != result.Offset || known.Operand != update.Offset || read.Token != write.Token
            || Token.EntityHandle(read.Token) is not { Kind: HandleKind.FieldDefinition } fieldToken
            || Token.EntityHandle(probe.Token) is not { Kind: HandleKind.MethodDefinition } methodToken)
            return -1;

        var field = _reader.GetFieldDefinition((FieldDefinitionHandle)fieldToken);
        var target = _reader.GetMethodDefinition((MethodDefinitionHandle)methodToken);
        return field.GetDeclaringType() == _method.DeclaringClass.Handle
            && _reader.StringComparer.Equals(field.Name, "s_osArchPlusOne")
            && (target.Attributes & MethodAttributes.PinvokeImpl) != 0
            && _reader.StringComparer.Equals(target.GetImport().Name, "SystemNative_GetOSArchitecture") ? 12 : -1;
    }
}
