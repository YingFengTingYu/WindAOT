using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // Match the exact MethodDef signatures. A decoded pointer can also represent a
    // function pointer, and the normal signature provider strips custom modifiers.
    internal static bool IsCoreClrSpanMemset(MetadataReader reader, MethodDefinitionHandle method,
        MethodImportAttributes attributes) =>
        attributes == (MethodImportAttributes.ExactSpelling | MethodImportAttributes.CallingConventionCDecl)
        && IsCoreClrLeafImport(reader, method, "System", "SpanHelpers", "memset", "memset",
            MethodAttributes.Private, [0, 3, 0x0f, 1, 0x0f, 1, 8, 0x19]); // static void* (void*, int, nuint)

    internal static bool IsCoreClrMetadataUpdateQuery(MetadataReader reader, MethodDefinitionHandle method,
        MethodImportAttributes attributes) =>
        attributes == (MethodImportAttributes.ExactSpelling | MethodImportAttributes.CallingConventionWinApi)
        && IsCoreClrLeafImport(reader, method, "System.Reflection.Metadata", "MetadataUpdater",
            "<IsApplyUpdateSupported>g____PInvoke|1_0", "AssemblyNative_IsApplyUpdateSupported",
            MethodAttributes.Assembly, [0, 0, 8]); // static int (), converted to bool by LibraryImport

    private static bool IsCoreClrLeafImport(MetadataReader reader, MethodDefinitionHandle method,
        string ns, string type, string name, string entry, MethodAttributes access, ReadOnlySpan<byte> signature)
    {
        if (method.IsNil || !reader.IsAssembly
            || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, "System.Private.CoreLib"))
            return false;
        var definition = reader.GetMethodDefinition(method);
        if (definition.RelativeVirtualAddress != 0 || definition.ImplAttributes != MethodImplAttributes.PreserveSig
            || definition.Attributes != (access | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.PinvokeImpl)
            || !reader.StringComparer.Equals(definition.Name, name) || definition.GetGenericParameters().Count != 0)
            return false;
        var owner = reader.GetTypeDefinition(definition.GetDeclaringType());
        var import = definition.GetImport();
        return owner.GetDeclaringType().IsNil && owner.GetGenericParameters().Count == 0
            && reader.StringComparer.Equals(owner.Namespace, ns) && reader.StringComparer.Equals(owner.Name, type)
            && !import.Module.IsNil && reader.StringComparer.Equals(reader.GetModuleReference(import.Module).Name, "QCall")
            && reader.StringComparer.Equals(import.Name, entry)
            && reader.GetBlobBytes(definition.Signature).AsSpan().SequenceEqual(signature);
    }
}
