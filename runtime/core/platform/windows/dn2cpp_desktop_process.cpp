#include "dn2cpp_core.h"
#include "dn2cpp_desktop_library.h"
#include "dn2cpp_xp.h"

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0602
extern "C" intptr_t WINAPI dn2cpp_win_LoadLibraryExW(void* filename, intptr_t file, int32_t flags)
{
    auto name = static_cast<LPCWSTR>(filename);
    HMODULE module = ::LoadLibraryExW(name, reinterpret_cast<HANDLE>(file), flags);
    if (!module && ::GetLastError() == ERROR_INVALID_PARAMETER && name && !file &&
        flags == LOAD_LIBRARY_SEARCH_SYSTEM32 &&
        (!_wcsicmp(name, L"ws2_32.dll") || !_wcsicmp(name, L"kernel32.dll") ||
         !_wcsicmp(name, L"advapi32.dll") || !_wcsicmp(name, L"ntdll.dll")))
        module = dn2cpp_desktop::system_library(name);
    return reinterpret_cast<intptr_t>(module);
}
#endif

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0601
namespace
{
HMODULE psapi_module()
{
    static auto module = dn2cpp_desktop::system_library(L"psapi.dll");
    return module;
}

template<class T> T psapi(const char* name)
{
    auto module = psapi_module();
    return module ? reinterpret_cast<T>(::GetProcAddress(module, name)) : nullptr;
}
}

extern "C" int32_t WINAPI dn2cpp_win_K32EnumProcesses(void* ids, int32_t bytes, void* written)
{
    using Enum = BOOL (WINAPI*)(void*, int32_t, void*);
    static auto enumerate = psapi<Enum>("EnumProcesses");
    if (enumerate) return enumerate(ids, bytes, written);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}

extern "C" int32_t WINAPI dn2cpp_win_QueryUnbiasedInterruptTime(void* time)
{
    using Query = BOOL (WINAPI*)(void*);
    static auto query = reinterpret_cast<Query>(
        ::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), "QueryUnbiasedInterruptTime"));
    if (query) return query(time);
    // Tick counts include sleep. They cannot serve as an unbiased clock.
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}
#endif

#ifdef DN2CPP_WIN32_XP
extern "C" intptr_t WINAPI dn2cpp_win_OpenProcess(int32_t access, int32_t inherit, int32_t id)
{
    static auto fullName = dn2cpp_xp::kernel<FARPROC>("QueryFullProcessImageNameW");
    constexpr DWORD limited = 0x1000; // PROCESS_QUERY_LIMITED_INFORMATION
    if (!fullName && (access & limited)) access = (access & ~limited) | PROCESS_QUERY_INFORMATION;
    return reinterpret_cast<intptr_t>(::OpenProcess(access, inherit, id));
}

extern "C" int32_t WINAPI dn2cpp_win_QueryFullProcessImageNameW(intptr_t process, uint32_t flags,
    void* buffer, void* length)
{
    using Query = BOOL (WINAPI*)(intptr_t, uint32_t, void*, void*);
    static auto query = dn2cpp_xp::kernel<Query>("QueryFullProcessImageNameW");
    if (query) return query(process, flags, buffer, length);
    auto size = static_cast<DWORD*>(length);
    if (!buffer || !size || flags > 1) { ::SetLastError(ERROR_INVALID_PARAMETER); return FALSE; }
    using Name = DWORD (WINAPI*)(HANDLE, LPWSTR, DWORD);
    static auto name = psapi<Name>("GetProcessImageFileNameW");
    if (!name) { ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED); return FALSE; }
    // PSAPI returns the NT device path and only requires query access.
    // Avoid opening the target with PROCESS_VM_READ just to fetch a name.
    wchar_t native[32768];
    DWORD count = name(reinterpret_cast<HANDLE>(process), native, 32768);
    if (!count) return FALSE;
    if (count >= 32768) { ::SetLastError(ERROR_INSUFFICIENT_BUFFER); return FALSE; }
    LPCWSTR path = native;
    if (flags == 0)
    {
        wchar_t device[1024], drive[] = L"A:";
        for (; drive[0] <= L'Z'; ++drive[0])
        {
            if (!::QueryDosDeviceW(drive, device, 1024)) continue;
            size_t prefix = std::wcslen(device);
            if (prefix < 2 || prefix >= count || native[prefix] != L'\\' ||
                _wcsnicmp(device, native, prefix)) continue;
            native[prefix - 2] = drive[0];
            native[prefix - 1] = L':';
            path += prefix - 2;
            break;
        }
        if (path == native) { ::SetLastError(ERROR_NOT_SUPPORTED); return FALSE; }
    }
    DWORD chars = count - static_cast<DWORD>(path - native);
    if (chars >= *size) { ::SetLastError(ERROR_INSUFFICIENT_BUFFER); return FALSE; }
    std::memcpy(buffer, path, chars * sizeof(wchar_t));
    static_cast<wchar_t*>(buffer)[chars] = L'\0';
    *size = chars;
    return TRUE;
}

// Process.Start with ordinary standard streams uses STARTUPINFO. Explicit
// handle lists and atomic job assignment require real kernel support.
extern "C" int32_t WINAPI dn2cpp_win_InitializeProcThreadAttributeList(void* list, int32_t count,
    int32_t flags, void* size)
{
    using Init = BOOL (WINAPI*)(void*, int32_t, int32_t, void*);
    static auto init = dn2cpp_xp::kernel<Init>("InitializeProcThreadAttributeList");
    if (!init) dn2cpp_throw_platform_not_supported("Extended process attributes require Windows Vista");
    return init(list, count, flags, size);
}

extern "C" int32_t WINAPI dn2cpp_win_UpdateProcThreadAttribute(void* list, int32_t flags,
    intptr_t attribute, void* value, uintptr_t size, void* previous, void* length)
{
    using Update = BOOL (WINAPI*)(void*, int32_t, intptr_t, void*, uintptr_t, void*, void*);
    static auto update = dn2cpp_xp::kernel<Update>("UpdateProcThreadAttribute");
    if (!update) dn2cpp_throw_platform_not_supported("Extended process attributes require Windows Vista");
    return update(list, flags, attribute, value, size, previous, length);
}

extern "C" void WINAPI dn2cpp_win_DeleteProcThreadAttributeList(void* list)
{
    using Delete = void (WINAPI*)(void*);
    static auto destroy = dn2cpp_xp::kernel<Delete>("DeleteProcThreadAttributeList");
    if (!destroy) dn2cpp_throw_platform_not_supported("Extended process attributes require Windows Vista");
    destroy(list);
}
#endif
