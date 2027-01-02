// Standalone x86/x64 test of the downlevel SSPI resolver. Only check
// entry point addresses. No authentication or logon session is needed.
#include "../../runtime/core/platform/windows/dn2cpp_desktop_library.h"
#include <cstdio>

int main()
{
    static const char* const required[] = {
        "AcceptSecurityContext", "AcquireCredentialsHandleW", "ApplyControlToken",
        "CompleteAuthToken", "DecryptMessage", "DeleteSecurityContext", "EncryptMessage",
        "EnumerateSecurityPackagesW", "FreeContextBuffer", "FreeCredentialsHandle",
        "InitializeSecurityContextW", "QueryContextAttributesW",
        "LsaFreeReturnBuffer", "LsaGetLogonSessionData"
    };
    static const char* const optional[] = {
        "SetCredentialsAttributesW", "SspiEncodeStringsAsAuthIdentity", "SspiFreeAuthIdentity"
    };
    HMODULE legacy = dn2cpp_desktop::system_library(L"secur32.dll");
    HMODULE client = dn2cpp_desktop::system_library(L"sspicli.dll");
    if (!legacy) return 1;
    auto check = [&](const char* name, bool mustExist) {
        FARPROC preferred = client ? GetProcAddress(client, name) : nullptr;
        FARPROC expected = preferred ? preferred : GetProcAddress(legacy, name);
        std::printf("%s %s\n", name, preferred ? "SspiCli" : expected ? "Secur32" : "unavailable");
        return (!mustExist || expected) && dn2cpp_desktop::sspi_address(name) == expected;
    };
    for (auto name : required) if (!check(name, true)) return 2;
    for (auto name : optional) if (!check(name, false)) return 3;
    if (dn2cpp_desktop::sspi_address("WindAOT_MissingSecurityFunction")) return 4;
    if (client) FreeLibrary(client);
    FreeLibrary(legacy);
    return 0;
}
