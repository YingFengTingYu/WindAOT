// Checked adapters for the private Windows imports in the locked CoreLib.
// Keep handles native so ordinary ReadFile, WriteFile, flushing, directory
// scans and access checks all stay in the 8.x app partition.
#include "LegacyFiles.h"
#include "platform/windows/dn2cpp_legacy_path.h"
#include <stdint.h>
#include <map>
#include <memory>

[[noreturn]] void dn2cpp_throw_platform_not_supported(const char*);

namespace {
// Some providers allow CreateFile2 on a directory but implement only the
// path-based find API. Keep one cursor per open directory, never per path.
// Choose a provider on the first read and never replay a partial scan.
bool unsupported_directory_query(DWORD error)
{
    return error == ERROR_INVALID_HANDLE || error == ERROR_INVALID_PARAMETER ||
           error == ERROR_NOT_SUPPORTED || error == ERROR_INVALID_FUNCTION ||
           error == ERROR_CALL_NOT_IMPLEMENTED;
}

struct Directory
{
    explicit Directory(const wchar_t* name) : path(name) { InitializeSRWLock(&lock); }
    ~Directory() { if (search != INVALID_HANDLE_VALUE) FindClose(search); }

    SRWLOCK lock;
    const std::wstring path;
    enum { Initial, ByHandle, ByName } mode = Initial;
    HANDLE search = INVALID_HANDLE_VALUE;
    bool pending = false;
    bool done = false;
    WIN32_FIND_DATAW entry;

    DWORD read(HANDLE handle, bool restart, void* buffer, DWORD length)
    {
        if (mode != ByName)
        {
            auto query = restart ? FileFullDirectoryRestartInfo : FileFullDirectoryInfo;
            if (GetFileInformationByHandleEx(handle, query, buffer, length))
            {
                mode = ByHandle;
                return ERROR_SUCCESS;
            }
            DWORD error = GetLastError();
            if (mode != Initial || !unsupported_directory_query(error)) return error;
            mode = ByName;
        }

        if (restart)
        {
            if (search != INVALID_HANDLE_VALUE) FindClose(search);
            search = INVALID_HANDLE_VALUE;
            done = pending = false;
        }
        if (done) return ERROR_NO_MORE_FILES;
        if (search == INVALID_HANDLE_VALUE)
        {
            std::wstring mask = path;
            if (mask.empty()) return ERROR_INVALID_NAME;
            if (mask.back() != L'\\') mask += L'\\';
            mask += L'*';
            search = FindFirstFileExW(mask.c_str(), FindExInfoBasic, &entry, FindExSearchNameMatch, nullptr, 0);
            if (search == INVALID_HANDLE_VALUE)
            {
                DWORD error = GetLastError();
                if (error != ERROR_FILE_NOT_FOUND) return error;
                done = true;
                return ERROR_NO_MORE_FILES;
            }
            pending = true;
        }
        if (!pending && !FindNextFileW(search, &entry))
        {
            DWORD error = GetLastError();
            done = error == ERROR_NO_MORE_FILES;
            return error;
        }
        // Return one counted record. Preserve the entry for a larger buffer.
        pending = true;
        constexpr DWORD header = offsetof(FILE_FULL_DIR_INFO, FileName);
        FILE_FULL_DIR_INFO row = {};
        row.FileNameLength = static_cast<DWORD>(wcslen(entry.cFileName) * sizeof(wchar_t));
        if (length < header + row.FileNameLength) return ERROR_BAD_LENGTH;
        row.FileAttributes = entry.dwFileAttributes;
        row.EndOfFile.HighPart = entry.nFileSizeHigh;
        row.EndOfFile.LowPart = entry.nFileSizeLow;
        memcpy(&row.CreationTime, &entry.ftCreationTime, sizeof(FILETIME));
        memcpy(&row.LastWriteTime, &entry.ftLastWriteTime, sizeof(FILETIME));
        memcpy(&row.LastAccessTime, &entry.ftLastAccessTime, sizeof(FILETIME));
        if (row.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) row.EaSize = entry.dwReserved0;
        memcpy(buffer, &row, header);
        memcpy(static_cast<uint8_t*>(buffer) + header, entry.cFileName, row.FileNameLength);
        pending = false;
        return ERROR_SUCCESS;
    }
};

SRWLOCK pathLock = SRWLOCK_INIT;
std::map<HANDLE, std::shared_ptr<Directory>> directories;

std::shared_ptr<Directory> find_directory(HANDLE handle)
{
    AcquireSRWLockShared(&pathLock);
    auto it = directories.find(handle);
    std::shared_ptr<Directory> result;
    if (it != directories.end()) result = it->second;
    ReleaseSRWLockShared(&pathLock);
    return result;
}

DWORD copy_path(const std::wstring& path, wchar_t* output, DWORD capacity)
{
    if (capacity <= path.size()) return static_cast<DWORD>(path.size()) + 1;
    if (!output) { SetLastError(ERROR_INVALID_PARAMETER); return 0; }
    memcpy(output, path.c_str(), (path.size() + 1) * sizeof(wchar_t));
    return static_cast<DWORD>(path.size());
}

DWORD unsupported()
{
    SetLastError(ERROR_NOT_SUPPORTED);
    return 0;
}
}

bool wind_track_directory(HANDLE handle, const wchar_t* path)
{
    AcquireSRWLockExclusive(&pathLock);
    try { directories[handle] = std::make_shared<Directory>(path); }
    catch (...)
    {
        directories.erase(handle);
        ReleaseSRWLockExclusive(&pathLock);
        return false;
    }
    ReleaseSRWLockExclusive(&pathLock);
    return true;
}

DWORD wind_directory_path(HANDLE handle, wchar_t* output, DWORD capacity)
{
    auto entry = find_directory(handle);
    if (!entry) { SetLastError(ERROR_INVALID_HANDLE); return 0; }
    return copy_path(entry->path, output, capacity);
}

bool wind_query_directory(HANDLE handle, bool restart, void* buffer, DWORD length)
{
    auto entry = find_directory(handle);
    if (!entry) { SetLastError(ERROR_INVALID_HANDLE); return false; }
    AcquireSRWLockExclusive(&entry->lock);
    DWORD error;
    try { error = entry->read(handle, restart, buffer, length); }
    catch (...) { error = ERROR_NOT_ENOUGH_MEMORY; }
    ReleaseSRWLockExclusive(&entry->lock);
    if (error) SetLastError(error);
    return !error;
}

bool wind_is_directory(HANDLE handle, const wchar_t* path)
{
    FILE_STANDARD_INFO info;
    bool directory;
    if (GetFileInformationByHandleEx(handle, FileStandardInfo, &info, sizeof(info)))
        directory = info.Directory != 0;
    else
    {
        if (!unsupported_directory_query(GetLastError())) return false;
        WIN32_FILE_ATTRIBUTE_DATA attrs;
        if (!GetFileAttributesExW(path, GetFileExInfoStandard, &attrs)) return false;
        directory = (attrs.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
    }
    if (!directory) SetLastError(ERROR_DIRECTORY);
    return directory;
}

extern "C" intptr_t WINAPI windaot_CreateFileW(void* name, int32_t access, int32_t share, void* security,
    int32_t disposition, int32_t flags, intptr_t original)
{
    if (!name) { SetLastError(ERROR_INVALID_NAME); return -1; }
    // The historical app libraries do not have thread-pool I/O bindings.
    if (flags & FILE_FLAG_OVERLAPPED) { unsupported(); return -1; }
    CREATEFILE2_EXTENDED_PARAMETERS args = {};
    args.dwSize = sizeof(args);
    args.dwFileAttributes = flags & 0xffff;
    args.dwFileFlags = flags & 0xffe00000u;
    args.dwSecurityQosFlags = flags & 0x001f0000u;
#if WINAPI_FAMILY == WINAPI_FAMILY_APP && !defined(WIND_PHONE80)
    // CoreLib sets the CreateFileW presence bit even for SECURITY_ANONYMOUS.
    // Store CreateFile2 has a separate QoS field and rejects that bit on
    // Windows 10 ARM (4252). Preserve all other requests and the file ACL.
    if (args.dwSecurityQosFlags == SECURITY_SQOS_PRESENT)
        args.dwSecurityQosFlags = SECURITY_ANONYMOUS;
#endif
    args.lpSecurityAttributes = static_cast<SECURITY_ATTRIBUTES*>(security);
    args.hTemplateFile = reinterpret_cast<HANDLE>(original);
    const wchar_t* path = static_cast<const wchar_t*>(name);
    HANDLE handle = CreateFile2(path, access, share, disposition, &args);
    if (handle != INVALID_HANDLE_VALUE && (flags & FILE_FLAG_BACKUP_SEMANTICS))
    {
        DWORD last = GetLastError();
        if (!wind_track_directory(handle, path))
        {
            CloseHandle(handle);
            SetLastError(ERROR_NOT_ENOUGH_MEMORY);
            return -1;
        }
        SetLastError(last);
    }
    return reinterpret_cast<intptr_t>(handle);
}

extern "C" int32_t WINAPI windaot_CloseHandle(intptr_t value)
{
    HANDLE handle = reinterpret_cast<HANDLE>(value);
    AcquireSRWLockExclusive(&pathLock);
    directories.erase(handle);
    ReleaseSRWLockExclusive(&pathLock);
    return CloseHandle(handle);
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
        DWORD count = copy_path(path, target, size);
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
        return copy_path(path, static_cast<wchar_t*>(buffer), size);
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
