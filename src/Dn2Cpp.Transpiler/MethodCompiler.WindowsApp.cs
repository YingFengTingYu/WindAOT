namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Only reached for verified implementation assemblies of packaged apps.
    // Refuse the call before entering native code, including ldftn forwarders.
    private static string? WindowsAppImportRefusal(MethodInfo method, PInvokeInfo import)
    {
        // Returning a Win32 error would make IPAddressParser silently lose
        // the requested scope. Numeric interface indices bypass IP Helper.
        if (import.ModuleName.Equals("iphlpapi.dll", StringComparison.OrdinalIgnoreCase)
            && import.EntryPoint is "ConvertInterfaceNameToLuidW" or "ConvertInterfaceLuidToIndex"
            && import.NativeSignature(method.Signature) is ("uint32_t", ["void*", "void*"]))
            return "Named IPv6 scopes require desktop IP Helper APIs. Use a numeric interface index.";
        return null;
    }
}
