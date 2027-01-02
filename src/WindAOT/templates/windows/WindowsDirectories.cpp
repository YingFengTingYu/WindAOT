// Track paths only for directory handles opened through CoreLib. The
// tracked path does not grant access. Every child goes through CreateFile2.
#include "WindowsDirectories.h"
#include <stdint.h>
#include <map>
#include <memory>

namespace {
#ifdef DN2CPP_LEGACY_WINDOWS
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
#else
struct Directory
{
    explicit Directory(const wchar_t* name) : path(name) {}
    const std::wstring path;
};
#endif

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

}

DWORD wind_copy_path(const std::wstring& path, wchar_t* output, DWORD capacity)
{
    if (capacity <= path.size()) return static_cast<DWORD>(path.size()) + 1;
    if (!output) { SetLastError(ERROR_INVALID_PARAMETER); return 0; }
    memcpy(output, path.c_str(), (path.size() + 1) * sizeof(wchar_t));
    return static_cast<DWORD>(path.size());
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
    return wind_copy_path(entry->path, output, capacity);
}

#ifdef DN2CPP_LEGACY_WINDOWS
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
#endif

extern "C" int32_t WINAPI windaot_CloseHandle(intptr_t value)
{
    HANDLE handle = reinterpret_cast<HANDLE>(value);
    AcquireSRWLockExclusive(&pathLock);
    directories.erase(handle);
    ReleaseSRWLockExclusive(&pathLock);
    return CloseHandle(handle);
}
