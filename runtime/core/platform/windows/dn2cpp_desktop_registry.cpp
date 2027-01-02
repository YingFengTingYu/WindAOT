#include "dn2cpp_desktop_library.h"
#include "dn2cpp_xp.h"

#ifdef DN2CPP_WIN32_XP
#include <cstdint>
#include <memory>
#include <new>

extern "C" int32_t WINAPI dn2cpp_win_RegDeleteKeyExW(intptr_t key, void* subkey, int32_t view, int32_t reserved)
{
    using Delete = LONG (WINAPI*)(HKEY, LPCWSTR, REGSAM, DWORD);
    DN2CPP_LOCAL_STATIC(auto, remove, reinterpret_cast<Delete>(
        ::GetProcAddress(::GetModuleHandleW(L"advapi32.dll"), "RegDeleteKeyExW")));
    auto root = reinterpret_cast<HKEY>(key);
    auto path = static_cast<LPCWSTR>(subkey);
    if (remove) return remove(root, path, view, reserved);
    if (reserved || (view && view != KEY_WOW64_32KEY && view != KEY_WOW64_64KEY))
        return ERROR_INVALID_PARAMETER;
    if (view)
    {
        SYSTEM_INFO info;
        ::GetNativeSystemInfo(&info);
        if (info.wProcessorArchitecture != PROCESSOR_ARCHITECTURE_INTEL) return ERROR_NOT_SUPPORTED;
    }
    return ::RegDeleteKeyW(root, path);
}

extern "C" int32_t WINAPI dn2cpp_win_RegDeleteTreeW(intptr_t key, void* subkey)
{
    using DeleteTree = LONG (WINAPI*)(HKEY, LPCWSTR);
    DN2CPP_LOCAL_STATIC(auto, remove, reinterpret_cast<DeleteTree>(
        ::GetProcAddress(::GetModuleHandleW(L"advapi32.dll"), "RegDeleteTreeW")));
    auto root = reinterpret_cast<HKEY>(key);
    auto path = static_cast<LPCWSTR>(subkey);
    if (remove) return remove(root, path);
    DN2CPP_LOCAL_STATIC(HMODULE, shlwapi, dn2cpp_desktop::system_library(L"shlwapi.dll"));
    if (!shlwapi) return ERROR_CALL_NOT_IMPLEMENTED;
    DN2CPP_LOCAL_STATIC(auto, subtree, reinterpret_cast<DeleteTree>(::GetProcAddress(shlwapi, "SHDeleteKeyW")));
    if (!subtree) return ERROR_CALL_NOT_IMPLEMENTED;
    if (path && *path) return subtree(root, path);

    // RegistryKey opens the requested subkey and passes an empty string.
    // Remove the contents only. The caller separately deletes the opened key.
    // Value names may contain 16,383 characters, including the unnamed value.
    constexpr DWORD capacity = 16384;
    std::unique_ptr<wchar_t[]> name(new (std::nothrow) wchar_t[capacity]);
    if (!name) return ERROR_NOT_ENOUGH_MEMORY;
    for (;;)
    {
        DWORD length = capacity;
        LONG error = ::RegEnumKeyExW(root, 0, name.get(), &length, nullptr, nullptr, nullptr, nullptr);
        if (error == ERROR_NO_MORE_ITEMS) break;
        if (error) return error;
        error = subtree(root, name.get());
        if (error) return error;
    }
    for (;;)
    {
        DWORD length = capacity;
        LONG error = ::RegEnumValueW(root, 0, name.get(), &length, nullptr, nullptr, nullptr, nullptr);
        if (error == ERROR_NO_MORE_ITEMS) return ERROR_SUCCESS;
        if (error) return error;
        error = ::RegDeleteValueW(root, name.get());
        if (error) return error;
    }
}
#endif
