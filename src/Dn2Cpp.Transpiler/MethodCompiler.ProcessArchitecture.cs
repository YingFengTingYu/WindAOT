using System.Reflection;
using System.Reflection.Metadata;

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
}
