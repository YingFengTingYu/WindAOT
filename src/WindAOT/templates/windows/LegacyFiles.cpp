// Checked adapters for the private Windows imports in the locked CoreLib.
// Keep handles native so ordinary ReadFile, WriteFile, flushing, directory
// scans and access checks all stay in the 8.x app partition.
#include "WindowsDirectories.h"
#include "platform/windows/dn2cpp_legacy_path.h"
#include <stdint.h>

[[noreturn]] void dn2cpp_throw_platform_not_supported(const char*);

namespace {
DWORD unsupported()
{
    SetLastError(ERROR_NOT_SUPPORTED);
    return 0;
}
}

extern "C" int32_t WINAPI windaot_GetFileType(intptr_t handle)
{
    // Store CreateFile2 opens local files and directories, not pipes.
    FILE_STANDARD_INFO info;
    if (!GetFileInformationByHandleEx(reinterpret_cast<HANDLE>(handle), FileStandardInfo, &info, sizeof(info)))
        return FILE_TYPE_UNKNOWN;
    return FILE_TYPE_DISK;
}

extern "C" uint32_t WINAPI windaot_GetFullPathNameW(void* input, uint32_t size, void* buffer, intptr_t leaf)
{
    try
    {
        std::wstring path;
        DWORD error = dn2cpp_package_full_path(static_cast<const wchar_t*>(input), path);
        if (error) { SetLastError(error); return 0; }
        wchar_t* target = static_cast<wchar_t*>(buffer);
        DWORD count = wind_copy_path(path, target, size);
        if (leaf && count && count < size)
        {
            wchar_t* part = wcsrchr(target, L'\\');
            *reinterpret_cast<wchar_t**>(leaf) = part && part[1] ? part + 1 : nullptr;
        }
        return count;
    }
    catch (...) { SetLastError(ERROR_NOT_ENOUGH_MEMORY); return 0; }
}

extern "C" uint32_t WINAPI windaot_GetLongPathNameW(void* input, void* buffer, uint32_t size)
{
    if (!input) { SetLastError(ERROR_INVALID_NAME); return 0; }
    try
    {
        // CoreLib asks for 8.3 expansion only on an already absolute path.
        // FindFirstFileExW returns the long component, subject to app access.
        std::wstring path(static_cast<const wchar_t*>(input));
        for (size_t at = 0; at < path.size(); )
        {
            size_t end = path.find(L'\\', at);
            if (end == std::wstring::npos) end = path.size();
            if (path.find(L'~', at) < end)
            {
                WIN32_FIND_DATAW item;
                HANDLE info = FindFirstFileExW(path.substr(0, end).c_str(), FindExInfoBasic,
                    &item, FindExSearchNameMatch, nullptr, 0);
                if (info == INVALID_HANDLE_VALUE) return 0;
                FindClose(info);
                path.replace(at, end - at, item.cFileName);
                end = at + wcslen(item.cFileName);
            }
            at = end + 1;
        }
        return wind_copy_path(path, static_cast<wchar_t*>(buffer), size);
    }
    catch (...) { SetLastError(ERROR_NOT_ENOUGH_MEMORY); return 0; }
}

// Store 8.x has no process environment to expand. Unresolved %NAME% tokens
// remain literal. Both the required and written counts include the NUL.
extern "C" uint32_t WINAPI windaot_ExpandEnvironmentStringsW(void* input, void* output, uint32_t capacity)
{
    if (!input || (!output && capacity)) { SetLastError(ERROR_INVALID_PARAMETER); return 0; }
    size_t length = wcslen(static_cast<const wchar_t*>(input));
    if (length >= MAXDWORD) { SetLastError(ERROR_ARITHMETIC_OVERFLOW); return 0; }
    uint32_t required = static_cast<uint32_t>(length) + 1;
    if (capacity >= required) memmove(output, input, required * sizeof(wchar_t));
    return required;
}

// CoreLib uses fixed LocalAlloc blocks and a LocalFree-owned FormatMessage
// result. Use the same heap for allocation, resizing and release. Never
// ask FormatMessageW to allocate a buffer in the Store API partition.
extern "C" intptr_t WINAPI windaot_LocalAlloc(uint32_t flags, uintptr_t size)
{
    if (flags & ~0x40u /* LMEM_ZEROINIT */) return unsupported();
    void* memory = HeapAlloc(GetProcessHeap(), flags ? HEAP_ZERO_MEMORY : 0, size);
    if (!memory) SetLastError(ERROR_NOT_ENOUGH_MEMORY);
    return reinterpret_cast<intptr_t>(memory);
}

extern "C" intptr_t WINAPI windaot_LocalReAlloc(intptr_t memory, uintptr_t size, uint32_t flags)
{
    // Marshal.ReAllocHGlobal passes LMEM_MOVEABLE to allow relocation of
    // its fixed block. It still receives a pointer, never a movable handle.
    constexpr uint32_t moveable = 2, zeroInit = 0x40;
    if (flags & ~(moveable | zeroInit)) return unsupported();
    if (!memory) { SetLastError(ERROR_INVALID_HANDLE); return 0; }
    DWORD options = (flags & moveable) ? 0 : HEAP_REALLOC_IN_PLACE_ONLY;
    if (flags & zeroInit) options |= HEAP_ZERO_MEMORY;
    void* block = HeapReAlloc(GetProcessHeap(), options, reinterpret_cast<void*>(memory), size);
    if (!block) SetLastError(ERROR_NOT_ENOUGH_MEMORY);
    return reinterpret_cast<intptr_t>(block);
}

extern "C" intptr_t WINAPI windaot_LocalFree(intptr_t memory)
{
    if (!memory || HeapFree(GetProcessHeap(), 0, reinterpret_cast<void*>(memory))) return 0;
    SetLastError(ERROR_INVALID_HANDLE);
    return memory;
}

extern "C" int32_t WINAPI windaot_FormatMessageW(int32_t flags, intptr_t source, uint32_t message,
    int32_t language, void* output, int32_t size, intptr_t arguments)
{
    const void* origin = reinterpret_cast<const void*>(source);
    auto args = reinterpret_cast<va_list*>(arguments);
    // CoreLib can request FORMAT_MESSAGE_ALLOCATE_BUFFER even though the
    // 8.x headers omit it. Strip the flag before calling the allowed API.
    constexpr DWORD allocateBuffer = 0x100;
    if (!(flags & allocateBuffer))
        return FormatMessageW(flags, origin, message, language, static_cast<wchar_t*>(output), size, args);
    if (!output || size < 0 || size > 65536) { SetLastError(ERROR_INVALID_PARAMETER); return 0; }
    auto dest = static_cast<wchar_t**>(output);
    *dest = nullptr;
    for (int capacity = size > 512 ? size : 512; ; capacity = capacity > 32768 ? 65536 : 2 * capacity)
    {
        intptr_t buffer = windaot_LocalAlloc(0, capacity * sizeof(wchar_t));
        if (!buffer) return 0;
        auto text = reinterpret_cast<wchar_t*>(buffer);
        DWORD count = FormatMessageW(flags & ~allocateBuffer, origin,
                                     message, language, text, capacity, args);
        if (count) { *dest = text; return count; }
        DWORD error = GetLastError();
        windaot_LocalFree(buffer);
        if (error != ERROR_INSUFFICIENT_BUFFER || capacity == 65536)
        {
            SetLastError(error);
            return 0;
        }
    }
}

// The registry APIs return their error directly. Do not open a desktop
// registry handle or expose a successful empty query in an AppContainer.
extern "C" int32_t WINAPI windaot_RegCloseKey(intptr_t) { return ERROR_ACCESS_DENIED; }
extern "C" int32_t WINAPI windaot_RegOpenKeyExW(intptr_t, void*, int32_t, int32_t, void* result)
{
    if (result) *static_cast<intptr_t*>(result) = 0;
    return ERROR_ACCESS_DENIED;
}
extern "C" int32_t WINAPI windaot_RegEnumKeyExW(intptr_t, int32_t, void*, void*, void*, void*, void*, void*)
{
    return ERROR_ACCESS_DENIED;
}
extern "C" int32_t WINAPI windaot_RegQueryValueExW(intptr_t, void*, void*, void*, void*, void*)
{
    return ERROR_ACCESS_DENIED;
}

// No mount points, thread handles, device controls or desktop overlapped I/O on
// this partition. Report the API's failure result instead of importing
// forbidden desktop symbols. No threadpool I/O handle can be created.
extern "C" int32_t WINAPI windaot_DeleteVolumeMountPointW(void*) { return unsupported(); }
extern "C" intptr_t WINAPI windaot_OpenThread(int32_t, int32_t, int32_t) { return unsupported(); }
extern "C" int32_t WINAPI windaot_SetThreadErrorMode(uint32_t, void*) { return unsupported(); }
extern "C" int32_t WINAPI windaot_CancelIoEx(intptr_t, void*) { return unsupported(); }
extern "C" int32_t WINAPI windaot_GetOverlappedResult(intptr_t, void*, void*, int32_t) { return unsupported(); }
extern "C" int32_t WINAPI windaot_DeviceIoControl(intptr_t, uint32_t, void*, uint32_t, void*, uint32_t, void*, intptr_t)
{
    return unsupported();
}
extern "C" intptr_t WINAPI windaot_CreateThreadpoolIo(intptr_t, void*, intptr_t, intptr_t) { return unsupported(); }
extern "C" void WINAPI windaot_StartThreadpoolIo(intptr_t)
{
    dn2cpp_throw_platform_not_supported("Thread-pool I/O is unavailable to 8.x apps.");
}
extern "C" void WINAPI windaot_CancelThreadpoolIo(intptr_t)
{
    dn2cpp_throw_platform_not_supported("Thread-pool I/O is unavailable to 8.x apps.");
}
extern "C" void WINAPI windaot_CloseThreadpoolIo(intptr_t)
{
    dn2cpp_throw_platform_not_supported("Thread-pool I/O is unavailable to 8.x apps.");
}
