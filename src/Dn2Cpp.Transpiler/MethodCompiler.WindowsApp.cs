namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Only reached for verified implementation assemblies of packaged apps.
    // Refuse the call before entering native code, including ldftn forwarders.
    private string? WindowsAppImportRefusal(MethodInfo method, PInvokeInfo import)
    {
        if (_c.WindowsAppModel is "store" or "phone80" or "phone81")
        {
            if (import.ModuleName.Equals("crypt32.dll", StringComparison.OrdinalIgnoreCase) ||
                import.ModuleName.Equals("ncrypt.dll", StringComparison.OrdinalIgnoreCase) ||
                (import.ModuleName.Equals("advapi32.dll", StringComparison.OrdinalIgnoreCase) &&
                 import.EntryPoint == "CryptReleaseContext"))
                return "The Windows 8.x app SDK does not provide desktop certificate stores or key containers.";
            if (import.ModuleName.Equals("bcrypt.dll", StringComparison.OrdinalIgnoreCase))
            {
                // Only send a handle to the provider that created it. No
                // fallback to CNG for unsupported key types or pseudo handles.
                var (ret, ps) = import.NativeSignature(method.Signature);
                if (CppEmitter.WindowsFrameworkImport(_c.WindowsAppModel, import, ret, ps) == null)
                    return "The selected Windows 8.x application provider cannot perform this CNG operation.";
            }
        }
        // Returning a Win32 error would make IPAddressParser silently lose
        // the requested scope. Numeric interface indices bypass IP Helper.
        if (import.ModuleName.Equals("iphlpapi.dll", StringComparison.OrdinalIgnoreCase)
            && import.EntryPoint is "ConvertInterfaceNameToLuidW" or "ConvertInterfaceLuidToIndex"
            && import.NativeSignature(method.Signature) is ("uint32_t", ["void*", "void*"]))
            return "Named IPv6 scopes require desktop IP Helper APIs. Use a numeric interface index.";
        // Virtual slots and asynchronous continuations can keep SSPI helpers
        // reachable even when the public authentication methods are disabled.
        // The import archive and certification list alone are insufficient.
        if (import.ModuleName.Equals("sspicli.dll", StringComparison.OrdinalIgnoreCase)
            || import.ModuleName.Equals("secur32.dll", StringComparison.OrdinalIgnoreCase)
            || (import.ModuleName.Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase)
                && import.EntryPoint == "RtlInitUnicodeString"))
            return "The desktop SSPI and native NT string helpers are outside the Windows app SDK.";
        if (import.ModuleName.Equals("advapi32.dll", StringComparison.OrdinalIgnoreCase) &&
            import.EntryPoint is "ImpersonateLoggedOnUser" or "RevertToSelf")
            return "Windows app partitions do not expose desktop token impersonation.";
        // The Windows BCL contains both CNG and legacy CSP key paths. The
        // latter are outside WINAPI_PARTITION_APP, even in SDKs that resolve
        // those symbols from WindowsApp.lib. Never open a desktop container.
        if (import.ModuleName.Equals("advapi32.dll", StringComparison.OrdinalIgnoreCase)
            && import.EntryPoint is "CryptAcquireContextW" or "CryptCreateHash" or "CryptDecrypt"
                or "CryptDeriveKey" or "CryptDestroyHash" or "CryptDestroyKey" or "CryptDuplicateKey"
                or "CryptEncrypt" or "CryptExportKey" or "CryptGenKey" or "CryptGenRandom"
                or "CryptGetDefaultProviderW" or "CryptGetHashParam" or "CryptGetKeyParam"
                or "CryptGetProvParam" or "CryptGetUserKey" or "CryptHashData" or "CryptImportKey"
                or "CryptSetHashParam" or "CryptSetKeyParam" or "CryptSetProvParam"
                or "CryptSignHashW" or "CryptVerifySignatureW")
            return "Legacy CryptoAPI key providers are unavailable to packaged Windows applications.";
        return null;
    }
}
