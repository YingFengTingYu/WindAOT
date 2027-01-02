#include "dn2cpp_core.h"
#include "dn2cpp_desktop_library.h"
#include "dn2cpp_xp.h"

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0602
extern "C" intptr_t WINAPI dn2cpp_win_LoadLibraryExW(void* filename, intptr_t file, int32_t flags)
{
    HMODULE module = dn2cpp_desktop::load_library(static_cast<LPCWSTR>(filename),
        reinterpret_cast<HANDLE>(file), flags);
    return reinterpret_cast<intptr_t>(module);
}
#endif

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0601
#include <psapi.h>
namespace
{
HMODULE psapi_module()
{
    DN2CPP_LOCAL_STATIC(auto, module, dn2cpp_desktop::system_library(L"psapi.dll"));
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
    DN2CPP_LOCAL_STATIC(auto, enumerate, psapi<Enum>("EnumProcesses"));
    if (enumerate) return enumerate(ids, bytes, written);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}

// CoreLib reads the current working set through the K32 name added in
// Windows 7. Psapi exposes the same counters and byte count on XP/Vista.
extern "C" int32_t WINAPI dn2cpp_win_K32GetProcessMemoryInfo(intptr_t process, void* counters, uint32_t size)
{
    using Query = BOOL (WINAPI*)(HANDLE, void*, DWORD);
    DN2CPP_LOCAL_STATIC(auto, query, psapi<Query>("GetProcessMemoryInfo"));
    if (query) return query(reinterpret_cast<HANDLE>(process), counters, size);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}

extern "C" int32_t WINAPI dn2cpp_win_K32EnumProcessModulesEx(intptr_t process, void* modules,
    int32_t bytes, void* needed, int32_t filter)
{
    using Extended = BOOL (WINAPI*)(HANDLE, HMODULE*, DWORD, DWORD*, DWORD);
    using Basic = BOOL (WINAPI*)(HANDLE, HMODULE*, DWORD, DWORD*);
    DN2CPP_LOCAL_STATIC(auto, extended, psapi<Extended>("EnumProcessModulesEx"));
    auto handle = reinterpret_cast<HANDLE>(process);
    auto result = static_cast<HMODULE*>(modules);
    auto size = static_cast<DWORD*>(needed);
    if (extended) return extended(handle, result, bytes, size, filter);

    // Process.Modules requests LIST_MODULES_ALL. The original PSAPI operation
    // has only one view. Do not return a partial list for a mixed WOW64 target.
    if (filter != 0 && filter != 3) { ::SetLastError(ERROR_NOT_SUPPORTED); return FALSE; }
#ifdef _WIN64
    if (filter == 3)
    {
        BOOL wow64;
        if (!::IsWow64Process(handle, &wow64)) return FALSE;
        if (wow64) { ::SetLastError(ERROR_NOT_SUPPORTED); return FALSE; }
    }
#endif
    DN2CPP_LOCAL_STATIC(auto, basic, psapi<Basic>("EnumProcessModules"));
    if (basic) return basic(handle, result, bytes, size);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}

extern "C" int32_t WINAPI dn2cpp_win_K32GetModuleBaseNameW(intptr_t process, intptr_t module,
    void* buffer, int32_t length)
{
    using Query = DWORD (WINAPI*)(HANDLE, HMODULE, LPWSTR, DWORD);
    DN2CPP_LOCAL_STATIC(auto, query, psapi<Query>("GetModuleBaseNameW"));
    if (query) return query(reinterpret_cast<HANDLE>(process), reinterpret_cast<HMODULE>(module),
        static_cast<LPWSTR>(buffer), length);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return 0;
}

extern "C" int32_t WINAPI dn2cpp_win_K32GetModuleFileNameExW(intptr_t process, intptr_t module,
    void* buffer, int32_t length)
{
    using Query = DWORD (WINAPI*)(HANDLE, HMODULE, LPWSTR, DWORD);
    DN2CPP_LOCAL_STATIC(auto, query, psapi<Query>("GetModuleFileNameExW"));
    if (query) return query(reinterpret_cast<HANDLE>(process), reinterpret_cast<HMODULE>(module),
        static_cast<LPWSTR>(buffer), length);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return 0;
}

extern "C" int32_t WINAPI dn2cpp_win_K32GetModuleInformation(intptr_t process, intptr_t module,
    void* info, int32_t length)
{
    using Query = BOOL (WINAPI*)(HANDLE, HMODULE, LPMODULEINFO, DWORD);
    DN2CPP_LOCAL_STATIC(auto, query, psapi<Query>("GetModuleInformation"));
    if (query) return query(reinterpret_cast<HANDLE>(process), reinterpret_cast<HMODULE>(module),
        static_cast<LPMODULEINFO>(info), length);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}

extern "C" int32_t WINAPI dn2cpp_win_QueryUnbiasedInterruptTime(void* time)
{
    using Query = BOOL (WINAPI*)(void*);
    DN2CPP_LOCAL_STATIC(auto, query, reinterpret_cast<Query>(
        ::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), "QueryUnbiasedInterruptTime")));
    if (query) return query(time);
    // Tick counts include sleep. They cannot serve as an unbiased clock.
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}
#endif

#ifdef DN2CPP_WIN32_XP
// XP Professional x64 SP2 already has the extended calls. XP SP3 x86
// supports the basic limits but has no extended hard-limit flags.
extern "C" int32_t WINAPI dn2cpp_win_GetProcessWorkingSetSizeEx(intptr_t process, void* low,
    void* high, void* flags)
{
    using Query = BOOL (WINAPI*)(HANDLE, PSIZE_T, PSIZE_T, PDWORD);
    DN2CPP_LOCAL_STATIC(auto, query, dn2cpp_xp::kernel<Query>("GetProcessWorkingSetSizeEx"));
    auto handle = reinterpret_cast<HANDLE>(process);
    auto minimum = static_cast<PSIZE_T>(low);
    auto maximum = static_cast<PSIZE_T>(high);
    auto options = static_cast<PDWORD>(flags);
    if (query) return query(handle, minimum, maximum, options);
    if (!options) { ::SetLastError(ERROR_INVALID_PARAMETER); return FALSE; }
    if (!::GetProcessWorkingSetSize(handle, minimum, maximum)) return FALSE;
    *options = 0;
    return TRUE;
}

extern "C" int32_t WINAPI dn2cpp_win_SetProcessWorkingSetSizeEx(intptr_t process, intptr_t low,
    intptr_t high, int32_t flags)
{
    using Set = BOOL (WINAPI*)(HANDLE, SIZE_T, SIZE_T, DWORD);
    DN2CPP_LOCAL_STATIC(auto, set, dn2cpp_xp::kernel<Set>("SetProcessWorkingSetSizeEx"));
    auto handle = reinterpret_cast<HANDLE>(process);
    if (set) return set(handle, low, high, flags);
    if (flags) { ::SetLastError(ERROR_NOT_SUPPORTED); return FALSE; }
    return ::SetProcessWorkingSetSize(handle, low, high);
}

extern "C" intptr_t WINAPI dn2cpp_win_OpenProcess(int32_t access, int32_t inherit, int32_t id)
{
    DN2CPP_LOCAL_STATIC(auto, fullName, dn2cpp_xp::kernel<FARPROC>("QueryFullProcessImageNameW"));
    constexpr DWORD limited = 0x1000; // PROCESS_QUERY_LIMITED_INFORMATION
    if (!fullName && (access & limited)) access = (access & ~limited) | PROCESS_QUERY_INFORMATION;
    return reinterpret_cast<intptr_t>(::OpenProcess(access, inherit, id));
}

extern "C" int32_t WINAPI dn2cpp_win_QueryFullProcessImageNameW(intptr_t process, uint32_t flags,
    void* buffer, void* length)
{
    using Query = BOOL (WINAPI*)(intptr_t, uint32_t, void*, void*);
    DN2CPP_LOCAL_STATIC(auto, query, dn2cpp_xp::kernel<Query>("QueryFullProcessImageNameW"));
    if (query) return query(process, flags, buffer, length);
    auto size = static_cast<DWORD*>(length);
    if (!buffer || !size || flags > 1) { ::SetLastError(ERROR_INVALID_PARAMETER); return FALSE; }
    using Name = DWORD (WINAPI*)(HANDLE, LPWSTR, DWORD);
    DN2CPP_LOCAL_STATIC(auto, name, psapi<Name>("GetProcessImageFileNameW"));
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
    DN2CPP_LOCAL_STATIC(auto, init, dn2cpp_xp::kernel<Init>("InitializeProcThreadAttributeList"));
    if (!init) dn2cpp_throw_platform_not_supported("Extended process attributes require Windows Vista");
    return init(list, count, flags, size);
}

extern "C" int32_t WINAPI dn2cpp_win_UpdateProcThreadAttribute(void* list, int32_t flags,
    intptr_t attribute, void* value, uintptr_t size, void* previous, void* length)
{
    using Update = BOOL (WINAPI*)(void*, int32_t, intptr_t, void*, uintptr_t, void*, void*);
    DN2CPP_LOCAL_STATIC(auto, update, dn2cpp_xp::kernel<Update>("UpdateProcThreadAttribute"));
    if (!update) dn2cpp_throw_platform_not_supported("Extended process attributes require Windows Vista");
    return update(list, flags, attribute, value, size, previous, length);
}

extern "C" void WINAPI dn2cpp_win_DeleteProcThreadAttributeList(void* list)
{
    using Delete = void (WINAPI*)(void*);
    DN2CPP_LOCAL_STATIC(auto, destroy, dn2cpp_xp::kernel<Delete>("DeleteProcThreadAttributeList"));
    if (!destroy) dn2cpp_throw_platform_not_supported("Extended process attributes require Windows Vista");
    destroy(list);
}
#endif
