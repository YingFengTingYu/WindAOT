#pragma once
#include <windows.h>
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
namespace dn2cpp_desktop
{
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
        flags == LOAD_LIBRARY_SEARCH_SYSTEM32 &&
        (!_wcsicmp(name, L"ws2_32.dll") || !_wcsicmp(name, L"kernel32.dll") ||
         !_wcsicmp(name, L"advapi32.dll") || !_wcsicmp(name, L"ntdll.dll")))
        module = system_library(name);
    return module;
}
}
#endif
