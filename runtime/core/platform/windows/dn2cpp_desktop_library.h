#pragma once
#include <windows.h>
#include "../../dn2cpp_local_static.h"
#include <cwchar>

#if !defined(DN2CPP_WINDOWS_APP) && (defined(_M_IX86) || defined(__i386__))
#include <cstdint>
#include <string>
namespace dn2cpp_desktop
{
// Apply the x86 stdcall probe to each spelling in the normal W/name/A
// order. NativeLibrary.GetExport and cdecl calls never add this decoration.
inline void* import_address(HMODULE module, const char* name, int32_t stdcallBytes)
{
    FARPROC symbol = ::GetProcAddress(module, name);
    if (!symbol && stdcallBytes >= 0)
    {
        std::string decorated = std::string("_") + name + "@" + std::to_string(stdcallBytes);
        symbol = ::GetProcAddress(module, decorated.c_str());
    }
    return reinterpret_cast<void*>(symbol);
}
}
#endif

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0602
#include <cstring>
namespace dn2cpp_desktop
{
// Only these framework paths have no older provider for the requested
// operation. Preserve the caller's actual DLL search and resolver order.
inline const char* missing_provider(const char* assembly, const char* module, const char* name, int flags)
{
    if (flags == 0x802 && !std::strcmp(assembly, "System.Net.NameResolution") &&
        !std::strcmp(module, "dnsapi.dll") &&
        (!std::strcmp(name, "DnsQueryEx") || !std::strcmp(name, "DnsCancelQuery")))
        return "DNS record queries require DnsQueryEx and DnsCancelQuery on Windows 8 or later";
#if _WIN32_WINNT < 0x0600
    if (flags == LOAD_LIBRARY_SEARCH_SYSTEM32 && !std::strcmp(assembly, "System.Security.Cryptography"))
    {
        if (!std::strcmp(module, "ncrypt.dll") && !std::strncmp(name, "NCrypt", 6))
            return "The requested Windows CNG key storage operation is unavailable";
        if (!std::strcmp(module, "crypt32.dll") && !std::strcmp(name, "CryptImportPublicKeyInfoEx2"))
            return "The Windows CNG public key import operation is unavailable";
    }
    if (flags == LOAD_LIBRARY_SEARCH_SYSTEM32 && !std::strcmp(assembly, "System.Net.HttpListener") &&
        !std::strcmp(module, "httpapi.dll"))
    {
        static const char* const v2[] = {
            "HttpAddUrlToUrlGroup", "HttpCancelHttpRequest", "HttpCloseRequestQueue",
            "HttpCloseServerSession", "HttpCloseUrlGroup", "HttpCreateRequestQueue",
            "HttpCreateServerSession", "HttpCreateUrlGroup", "HttpRemoveUrlFromUrlGroup",
            "HttpSetUrlGroupProperty"
        };
        for (auto entry : v2)
            if (!std::strcmp(name, entry)) return "HttpListener requires Windows HTTP Server API 2.0";
    }
#endif
    return nullptr;
}

// Private system DLL names only. Never retry a user-specified search
// policy with a relative path on a machine without KB2533623.
inline HMODULE system_library(const wchar_t* name)
{
    wchar_t path[MAX_PATH];
    UINT size = ::GetSystemDirectoryW(path, MAX_PATH);
    if (!size) return nullptr;
    size_t length = std::wcslen(name);
    if (size >= MAX_PATH - 1 || length >= MAX_PATH - size - 1)
    {
        ::SetLastError(ERROR_FILENAME_EXCED_RANGE);
        return nullptr;
    }
    path[size++] = L'\\';
    std::wmemcpy(path + size, name, length + 1);
    return ::LoadLibraryW(path);
}

inline HMODULE load_library(LPCWSTR name, HANDLE file, DWORD flags)
{
    HMODULE module = ::LoadLibraryExW(name, file, flags);
    if (!module && ::GetLastError() == ERROR_INVALID_PARAMETER && name && !file &&
        flags == LOAD_LIBRARY_SEARCH_SYSTEM32)
    {
        static const wchar_t* const known[] = {
            L"ws2_32.dll", L"kernel32.dll", L"advapi32.dll", L"ntdll.dll",
            L"crypt32.dll", L"secur32.dll", L"sspicli.dll", L"bcrypt.dll",
            L"ncrypt.dll", L"winhttp.dll", L"user32.dll", L"shell32.dll",
            L"version.dll", L"mswsock.dll", L"oleaut32.dll", L"httpapi.dll",
            L"normaliz.dll", L"websocket.dll", L"dnsapi.dll", L"xolehlp.dll"
        };
        for (auto dll : known)
            if (!_wcsicmp(name, dll)) return system_library(dll);
    }
    return module;
}

#if _WIN32_WINNT < 0x0601
// The desktop framework names the newer client DLL. Older systems
// export the SSPI and LSA entry points directly from Secur32 instead.
inline FARPROC sspi_address(const char* name)
{
    DN2CPP_LOCAL_STATIC(HMODULE, client, system_library(L"sspicli.dll"));
    if (client)
        if (auto symbol = ::GetProcAddress(client, name)) return symbol;
    DN2CPP_LOCAL_STATIC(HMODULE, legacy, system_library(L"secur32.dll"));
    return legacy ? ::GetProcAddress(legacy, name) : nullptr;
}
#endif
}
#endif
