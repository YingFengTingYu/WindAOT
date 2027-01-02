namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private const string PhoneClockUnavailable =
        "Windows Phone 8.0 apps cannot query uptime excluding sleep. Use Stopwatch for elapsed time.";

    // Only reached for verified implementation assemblies of packaged apps.
    // Refuse the call before entering native code, including ldftn forwarders.
    private string? WindowsAppImportRefusal(MethodInfo method, PInvokeInfo import)
    {
        // The locked CoreLib getter can also be retained for reflection.
        // The Phone 8.0 header declares this, but neither architecture has a
        // matching public import. GetTickCount64 includes suspended time.
        if (_c.WindowsAppModel == "phone80" && import.EntryPoint == "QueryUnbiasedInterruptTime"
            && import.ModuleName.Equals("kernel32.dll", StringComparison.OrdinalIgnoreCase))
            return PhoneClockUnavailable;
        // Phone exposes synchronous Winsock, but neither 8.x app partition
        // provides the completion APIs retained by SocketAsyncEventArgs.
        if (_c.WindowsAppModel is "phone80" or "phone81" &&
            import.ModuleName.Equals("kernel32.dll", StringComparison.OrdinalIgnoreCase) &&
            ((import.EntryPoint == "StartThreadpoolIo" &&
              import.NativeSignature(method.Signature) is ("void", ["intptr_t"])) ||
             (import.EntryPoint == "SetFileCompletionNotificationModes" &&
              import.NativeSignature(method.Signature) is ("int32_t", ["intptr_t", "uint8_t"]))))
            return "Windows Phone 8.x apps do not expose Windows thread-pool I/O completion APIs.";
        if (import.ModuleName.Equals("dnsapi.dll", StringComparison.OrdinalIgnoreCase) &&
            (import.EntryPoint is "DnsQueryEx" or "DnsCancelQuery" ||
             (_c.WindowsAppModel != "uwp" && import.EntryPoint == "DnsFree")))
            return "The selected Windows application SDK does not expose the DNS record resolver.";
        if (import.ModuleName.Equals("ws2_32.dll", StringComparison.OrdinalIgnoreCase))
        {
            if (_c.WindowsAppModel == "store")
                return "The Windows Store 8.x SDK does not provide a direct Winsock interface.";
            if (_c.WindowsAppModel is "phone80" or "phone81" && import.EntryPoint is
                "GetAddrInfoW" or "FreeAddrInfoW" or "GetAddrInfoExW" or "GetAddrInfoExCancel" or "FreeAddrInfoExW")
                return "The Windows Phone app partitions do not expose wide-character Winsock name resolution.";
        }
        if (_c.WindowsAppModel is "store" or "phone80" or "phone81")
        {
            if (import.ModuleName.Equals("advapi32.dll", StringComparison.OrdinalIgnoreCase) &&
                import.EntryPoint is "OpenProcessToken" or "OpenThreadToken" or "GetTokenInformation")
                return "The Windows 8.x app partitions do not provide WindowsIdentity token queries.";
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
