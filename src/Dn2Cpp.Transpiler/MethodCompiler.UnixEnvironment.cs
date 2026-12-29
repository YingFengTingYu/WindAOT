using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Keep both of CoreLib's buffer policies. In particular, the ArrayPool
    // configuration probe must not rent an array to read its own settings.
    private bool EmitUnixEnvironmentGetter(string name)
    {
        var body = Comp.ReachIntrinsicStaticMethod("System.Environment", name, static m =>
            m.Module.AssemblyName == "System.Private.CoreLib" && m.Module == m.DeclaringClass.Module
            && m.Signature.Header.RawValue == 0 && m.Signature.ParameterTypes is [{ IsString: true }]
            && m.Signature.ReturnType.IsString);
        EmitManagedCall(body, isCallvirt: false);
        return true;
    }

    // The Unix CoreCLR packs still declare the environment imports under the
    // nested Interop.Kernel32 type. Keep its marshalling, validation and
    // dictionary construction. Only replace the runtime's UTF-16 ABI.
    private bool TryEmitUnixEnvironment(MethodInfo callee, PInvokeInfo import)
    {
        if (!_c.UsesUnixPal || import.ModuleName != "QCall" || callee.Module.AssemblyName != "System.Private.CoreLib"
            || !callee.IsStatic || callee.Rva != 0 || callee.Handle.IsNil || callee.DeclaringClass.Handle.IsNil
            || callee.Signature.Header.RawValue != 0 || callee.Signature.GenericParameterCount != 0
            || callee.ImplAttributes != MethodImplAttributes.PreserveSig
            || import.RawEntryPoint is not ("GetEnvironmentStringsW" or "FreeEnvironmentStringsW"
                or "GetEnvironmentVariableW" or "SetEnvironmentVariableW"))
            return false;

        var reader = callee.Module.Reader;
        var method = reader.GetMethodDefinition(callee.Handle);
        var owner = reader.GetTypeDefinition(callee.DeclaringClass.Handle);
        var outer = owner.GetDeclaringType();
        if (method.GetDeclaringType() != callee.DeclaringClass.Handle || !reader.StringComparer.Equals(owner.Name, "Kernel32")
            || outer.IsNil || !BinaryIntegerEndianContract.IsNamedType(reader, outer, "", "Interop"))
            return false;

        const MethodImportAttributes native = MethodImportAttributes.ExactSpelling | MethodImportAttributes.CallingConventionWinApi;
        const MethodImportAttributes wide = native | MethodImportAttributes.CharSetUnicode;
        // .NET 10's generated QCalls omit CharSetUnicode. Both versions
        // already marshal to UTF-16 pointers, verified below.
        bool wideImport = import.ImportAttributes == wide
            || (import.ImportAttributes == native && reader.GetAssemblyDefinition().Version.Major == 10);
        static bool Scalar(TypeDesc t, PrimitiveTypeCode code) => t.Kind == TypeKind.Primitive && t.Primitive == code;
        static bool Pointer(TypeDesc t, PrimitiveTypeCode code) =>
            t is { Kind: TypeKind.Pointer, Element: { } element } && Scalar(element, code);
        var ps = callee.Signature.ParameterTypes;
        var ret = callee.Signature.ReturnType;
        switch (import.RawEntryPoint)
        {
            case "GetEnvironmentStringsW" when callee.Name == import.RawEntryPoint && import.ImportAttributes == native
                && ps.Length == 0 && Pointer(ret, PrimitiveTypeCode.Char):
                Push(StackKind.Ptr, CppTypes.Of(ret), "dn2cpp_env_block()");
                break;
            case "FreeEnvironmentStringsW" when callee.Name == import.RawEntryPoint && import.ImportAttributes == native
                && ps is [var block] && Pointer(block, PrimitiveTypeCode.Char)
                && ret.Class is { IsEnum: true, EnumUnderlying: PrimitiveTypeCode.Int32 } flag
                && flag.Module == callee.Module && reader.GetTypeDefinition(flag.Handle).GetDeclaringType() == outer
                && reader.StringComparer.Equals(reader.GetTypeDefinition(flag.Handle).Name, "BOOL"):
                Push(StackKind.I4, "int32_t", $"dn2cpp_env_free_block({Cast(Pop(), "void*")})");
                break;
            case "SetEnvironmentVariableW" when wideImport
                && callee.Name.StartsWith("<SetEnvironmentVariable>g____PInvoke|", StringComparison.Ordinal)
                && ps is [var key, var value] && Pointer(key, PrimitiveTypeCode.UInt16)
                && Pointer(value, PrimitiveTypeCode.UInt16) && Scalar(ret, PrimitiveTypeCode.Int32):
            {
                string data = Cast(Pop(), "const char16_t*");
                string name = Cast(Pop(), "const char16_t*");
                Push(StackKind.I4, "int32_t", $"dn2cpp_env_set_wide({name}, {data})");
                break;
            }
            case "GetEnvironmentVariableW" when wideImport
                && callee.Name.StartsWith("<GetEnvironmentVariable>g____PInvoke|", StringComparison.Ordinal)
                && ps is [var key, var buffer, var length] && Pointer(key, PrimitiveTypeCode.UInt16)
                && Pointer(buffer, PrimitiveTypeCode.Char) && Scalar(length, PrimitiveTypeCode.UInt32)
                && Scalar(ret, PrimitiveTypeCode.UInt32):
            {
                string capacity = Cast(Pop(), "uint32_t");
                string target = Cast(Pop(), "char16_t*");
                string name = Cast(Pop(), "const char16_t*");
                Push(StackKind.I4, "int32_t", $"(int32_t)dn2cpp_env_get_wide({name}, {target}, {capacity})");
                break;
            }
            default: return false;
        }
        _c.NoteBoundary(Method, "intrinsic", import.ModuleName, import.EntryPoint);
        return true;
    }
}
