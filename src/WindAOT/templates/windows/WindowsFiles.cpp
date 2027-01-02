// Windows app adapters for the private P/Invokes used by the pinned CoreLib.
// Keep real Windows handles throughout, including the directory scan cursor.
#include "WindowsDirectories.h"
#include <stddef.h>
#include <stdint.h>
#include <string.h>
#include <memory>
#include <new>

using NTSTATUS = LONG;

namespace
{
// Phone kits omit ntstatus.h. CoreLib's status values use the same
// 32-bit MS-ERREF codes in every Windows SDK.
constexpr NTSTATUS File_SUCCESS = static_cast<NTSTATUS>(0x00000000u);
constexpr NTSTATUS File_NO_MORE_FILES = static_cast<NTSTATUS>(0x80000006u);
constexpr NTSTATUS File_UNSUCCESSFUL = static_cast<NTSTATUS>(0xc0000001u);
constexpr NTSTATUS File_INFO_LENGTH_MISMATCH = static_cast<NTSTATUS>(0xc0000004u);
constexpr NTSTATUS File_INVALID_HANDLE = static_cast<NTSTATUS>(0xc0000008u);
constexpr NTSTATUS File_INVALID_PARAMETER = static_cast<NTSTATUS>(0xc000000du);
constexpr NTSTATUS File_NO_MEMORY = static_cast<NTSTATUS>(0xc0000017u);
constexpr NTSTATUS File_ACCESS_DENIED = static_cast<NTSTATUS>(0xc0000022u);
constexpr NTSTATUS File_OBJECT_NAME_INVALID = static_cast<NTSTATUS>(0xc0000033u);
constexpr NTSTATUS File_OBJECT_NAME_NOT_FOUND = static_cast<NTSTATUS>(0xc0000034u);
constexpr NTSTATUS File_OBJECT_PATH_NOT_FOUND = static_cast<NTSTATUS>(0xc000003au);
constexpr NTSTATUS File_DATA_ERROR = static_cast<NTSTATUS>(0xc000003eu);
constexpr NTSTATUS File_NOT_SUPPORTED = static_cast<NTSTATUS>(0xc00000bbu);
constexpr NTSTATUS File_NOT_A_DIRECTORY = static_cast<NTSTATUS>(0xc0000103u);
constexpr NTSTATUS File_NAME_TOO_LONG = static_cast<NTSTATUS>(0xc0000106u);

// CoreLib's NT structures use native alignment even on 32-bit targets.
struct UnicodeString
{
    uint16_t length, maximumLength;
    const void* buffer;
};

struct ObjectAttributes
{
    uint32_t length;
    HANDLE root;
    const void* name;
    uint32_t attributes;
    void* securityDescriptor;
    void* securityQualityOfService;
};

struct IoStatusBlock
{
    uintptr_t statusOrPointer;
    uintptr_t information;
};

static_assert(sizeof(UnicodeString) == 2 * sizeof(void*));
static_assert(sizeof(ObjectAttributes) == 6 * sizeof(void*));
static_assert(sizeof(IoStatusBlock) == 2 * sizeof(void*));
static_assert(offsetof(FILE_FULL_DIR_INFO, FileName) == 68);

NTSTATUS complete(void* io, NTSTATUS status, uintptr_t information = 0)
{
    if (!io) return File_INVALID_PARAMETER;
    IoStatusBlock block{static_cast<uint32_t>(status), information};
    memcpy(io, &block, sizeof(block));
    return status;
}

// The enumerator tests some statuses directly before asking for a Win32
// error. Preserve other Win32 failures in the NTWIN32 facility.
constexpr struct { DWORD error; NTSTATUS status; } errors[] = {
    { ERROR_SUCCESS, File_SUCCESS },
    { ERROR_NO_MORE_FILES, File_NO_MORE_FILES },
    { ERROR_FILE_NOT_FOUND, File_OBJECT_NAME_NOT_FOUND },
    { ERROR_PATH_NOT_FOUND, File_OBJECT_PATH_NOT_FOUND },
    { ERROR_INVALID_NAME, File_OBJECT_NAME_INVALID },
    { ERROR_DIRECTORY, File_NOT_A_DIRECTORY },
    { ERROR_ACCESS_DENIED, File_ACCESS_DENIED },
    { ERROR_INVALID_HANDLE, File_INVALID_HANDLE },
    { ERROR_INVALID_PARAMETER, File_INVALID_PARAMETER },
    { ERROR_NOT_ENOUGH_MEMORY, File_NO_MEMORY },
    { ERROR_FILENAME_EXCED_RANGE, File_NAME_TOO_LONG },
    { ERROR_NOT_SUPPORTED, File_NOT_SUPPORTED },
    { ERROR_BAD_LENGTH, File_INFO_LENGTH_MISMATCH },
    { ERROR_INVALID_DATA, File_DATA_ERROR },
    { ERROR_GEN_FAILURE, File_UNSUCCESSFUL },
};

NTSTATUS lastFailure()
{
    DWORD error = GetLastError();
    if (!error || error > UINT16_MAX) return File_UNSUCCESSFUL;
    for (const auto& pair : errors)
        if (pair.error == error) return pair.status;
    return static_cast<NTSTATUS>(0xc0070000u | error);
}

#ifndef DN2CPP_LEGACY_WINDOWS
// An app can list a directory without being allowed to resolve its full
// normalized name. Recheck the original path against the live directory
// handle before using it. Refuse a stale alias or an unverifiable identity.
struct ParentCheck
{
    HANDLE handle = INVALID_HANDLE_VALUE;
    ~ParentCheck() { if (handle != INVALID_HANDLE_VALUE) CloseHandle(handle); }

    bool matches(HANDLE parent, const wchar_t* path)
    {
        FILE_ID_INFO expected{}, actual{};
        if (!GetFileInformationByHandleEx(parent, FileIdInfo, &expected, sizeof(expected))) return false;
        CREATEFILE2_EXTENDED_PARAMETERS args{};
        args.dwSize = sizeof(args);
        args.dwFileFlags = FILE_FLAG_BACKUP_SEMANTICS;
        // Keep the checked directory open without delete sharing while
        // opening the child. Do not extend the lifetime of the scan.
        handle = CreateFile2(path, FILE_LIST_DIRECTORY | SYNCHRONIZE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, OPEN_EXISTING, &args);
        return handle != INVALID_HANDLE_VALUE &&
            GetFileInformationByHandleEx(handle, FileIdInfo, &actual, sizeof(actual)) &&
            expected.VolumeSerialNumber == actual.VolumeSerialNumber &&
            !memcmp(&expected.FileId, &actual.FileId, sizeof(actual.FileId));
    }
};
#endif

NTSTATUS openChild(const ObjectAttributes& parent, DWORD access, DWORD share, HANDLE& child, bool recorded)
{
    UnicodeString name;
    memcpy(&name, parent.name, sizeof(name));
    if (!name.buffer || !name.length || name.length > name.maximumLength || (name.length & 1))
        return File_OBJECT_NAME_INVALID;

    // CreateFile2 takes a path. Resolve the live parent and append only one
    // counted directory entry. All access checks remain in the app container.
    const DWORD count = name.length / sizeof(wchar_t);
    wchar_t local[512];
    wchar_t* path = local;
    DWORD capacity = ARRAYSIZE(local);
    std::unique_ptr<wchar_t[]> storage;
    DWORD length;
    for (;;)
    {
#ifndef DN2CPP_LEGACY_WINDOWS
        if (!recorded)
            length = GetFinalPathNameByHandleW(parent.root, path, capacity, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
        else
#endif
            length = wind_directory_path(parent.root, path, capacity);
        if (!length) return lastFailure();
        if (length >= 32768 || length + count + 2 > 32768) return File_NAME_TOO_LONG;
        if (length + count + 2 <= capacity) break;
        capacity = length + count + 2;
        storage.reset(new (std::nothrow) wchar_t[capacity]);
        if (!storage) return File_NO_MEMORY;
        path = storage.get();
    }
#ifndef DN2CPP_LEGACY_WINDOWS
    ParentCheck check;
    if (recorded && !check.matches(parent.root, path)) return File_ACCESS_DENIED;
#endif
    if (path[length - 1] != L'\\') path[length++] = L'\\';
    wchar_t* leaf = path + length;
    memcpy(leaf, name.buffer, name.length);
    leaf[count] = L'\0';
    if (leaf[0] == L'.' && (count == 1 || (count == 2 && leaf[1] == L'.')))
        return File_OBJECT_NAME_INVALID;
    for (DWORD i = 0; i < count; ++i)
        if (!leaf[i] || leaf[i] == L'\\' || leaf[i] == L'/' || leaf[i] == L':')
            return File_OBJECT_NAME_INVALID;

    CREATEFILE2_EXTENDED_PARAMETERS parameters{};
    parameters.dwSize = sizeof(parameters);
    parameters.dwFileFlags = FILE_FLAG_BACKUP_SEMANTICS;
    HANDLE opened = CreateFile2(path, access, share, OPEN_EXISTING, &parameters);
    if (opened == INVALID_HANDLE_VALUE) return lastFailure();
#ifdef DN2CPP_LEGACY_WINDOWS
    if (!wind_is_directory(opened, path))
    {
        NTSTATUS error = lastFailure();
        CloseHandle(opened);
        return error;
    }
#else
    FILE_STANDARD_INFO info{};
    BOOL queried = GetFileInformationByHandleEx(opened, FileStandardInfo, &info, sizeof(info));
    if (!queried || !info.Directory)
    {
        NTSTATUS error = queried ? File_NOT_A_DIRECTORY : lastFailure();
        CloseHandle(opened);
        return error;
    }
#endif
    if (!wind_track_directory(opened, path))
    {
        CloseHandle(opened);
        return File_NO_MEMORY;
    }
    child = opened;
    return File_SUCCESS;
}
}

extern "C" intptr_t WINAPI windaot_CreateFileW(void* name, int32_t access, int32_t share, void* security,
    int32_t disposition, int32_t flags, intptr_t original)
{
    if (!name) { SetLastError(ERROR_INVALID_NAME); return -1; }
#ifdef DN2CPP_LEGACY_WINDOWS
    // The historical app libraries do not have thread-pool I/O bindings.
    if (flags & FILE_FLAG_OVERLAPPED) { SetLastError(ERROR_NOT_SUPPORTED); return -1; }
#endif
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

extern "C" uint32_t WINAPI windaot_NtCreateFile(void* result, uint32_t access, void* attributes,
    void* io, void* allocationSize, int32_t fileAttributes, int32_t share, uint32_t disposition,
    uint32_t options, void* extendedAttributes, uint32_t extendedLength)
{
    if (!result || !attributes || !io) return complete(io, File_INVALID_PARAMETER);
    HANDLE child = nullptr;
    memcpy(result, &child, sizeof(child));
    ObjectAttributes parent;
    memcpy(&parent, attributes, sizeof(parent));
    if (parent.length != sizeof(parent) || !parent.name) return complete(io, File_INVALID_PARAMETER);

    // FileSystemEnumerator opens a child for synchronous directory listing.
    constexpr DWORD directoryOptions = 0x1 | 0x20 | 0x4000; // DIRECTORY_FILE, SYNCHRONOUS_IO_NONALERT, OPEN_FOR_BACKUP_INTENT
    if (!parent.root || parent.attributes != 0x40 /* OBJ_CASE_INSENSITIVE */ ||
        parent.securityDescriptor || parent.securityQualityOfService || allocationSize || fileAttributes ||
        extendedAttributes || extendedLength || disposition != 1 /* FILE_OPEN */ ||
        options != directoryOptions || access != (FILE_LIST_DIRECTORY | SYNCHRONIZE))
        return complete(io, File_NOT_SUPPORTED);

#ifdef DN2CPP_LEGACY_WINDOWS
    NTSTATUS status = openChild(parent, access, share, child, true);
#else
    NTSTATUS status = openChild(parent, access, share, child, false);
    if (status == File_ACCESS_DENIED)
        status = openChild(parent, access, share, child, true);
#endif
    if (status != File_SUCCESS) return complete(io, status);
    memcpy(result, &child, sizeof(child));
    return complete(io, File_SUCCESS, 1 /* FILE_OPENED */);
}

extern "C" int32_t WINAPI windaot_NtQueryDirectoryFile(intptr_t handle, intptr_t event,
    intptr_t apc, intptr_t context, void* io, intptr_t buffer, uint32_t length, uint32_t type,
    uint8_t single, void* /* expression */, uint8_t restart)
{
    if (!io || !buffer) return complete(io, File_INVALID_PARAMETER);
    if (event || apc || context || single || type != 2 /* FileFullDirectoryInformation */)
        return complete(io, File_NOT_SUPPORTED);
    if (length < sizeof(FILE_FULL_DIR_INFO)) return complete(io, File_INFO_LENGTH_MISMATCH);

    // CoreLib passes expression as an optimization only. Its managed
    // ShouldIncludePredicate always applies the requested pattern and casing.
    auto* bytes = reinterpret_cast<uint8_t*>(buffer);
#ifdef DN2CPP_LEGACY_WINDOWS
    if (!wind_query_directory(reinterpret_cast<HANDLE>(handle), restart != 0, bytes, length))
        return complete(io, lastFailure());
#else
    auto query = restart ? FileFullDirectoryRestartInfo : FileFullDirectoryInfo;
    if (!GetFileInformationByHandleEx(reinterpret_cast<HANDLE>(handle), query, bytes, length))
        return complete(io, lastFailure());
#endif

    // Win32 returns exactly FILE_FULL_DIR_INFORMATION records, without a
    // separate byte count. Recover the end from the final counted UTF-16 name.
    const DWORD header = offsetof(FILE_FULL_DIR_INFO, FileName);
    DWORD offset = 0;
    while (length - offset >= header)
    {
        FILE_FULL_DIR_INFO record;
        memcpy(&record, bytes + offset, header);
        if ((record.FileNameLength & 1) || record.FileNameLength > length - offset - header)
            break;
        DWORD size = header + record.FileNameLength;
        if (!record.NextEntryOffset) return complete(io, File_SUCCESS, offset + size);
        if (record.NextEntryOffset < size || record.NextEntryOffset > length - offset)
            break;
        offset += record.NextEntryOffset;
    }
    return complete(io, File_DATA_ERROR);
}

extern "C" int32_t WINAPI windaot_NtQueryInformationFile(intptr_t handle, void* io,
    void* buffer, uint32_t length, uint32_t type)
{
    if (!io || !buffer) return complete(io, File_INVALID_PARAMETER);
    FILE_INFO_BY_HANDLE_CLASS query;
    DWORD size;
    switch (type)
    {
        case 4: query = FileBasicInfo; size = sizeof(FILE_BASIC_INFO); break;
        case 5: query = FileStandardInfo; size = sizeof(FILE_STANDARD_INFO); break;
        case 35: query = FileAttributeTagInfo; size = sizeof(FILE_ATTRIBUTE_TAG_INFO); break;
        // SafeFileHandle caches options for path-based opens. FileModeInformation
        // (16) for an externally supplied handle has no UWP equivalent.
        default: return complete(io, File_NOT_SUPPORTED);
    }
    if (length < size) return complete(io, File_INFO_LENGTH_MISMATCH);
    if (!GetFileInformationByHandleEx(reinterpret_cast<HANDLE>(handle), query, buffer, size))
        return complete(io, lastFailure());
    return complete(io, File_SUCCESS, size);
}

extern "C" uint32_t WINAPI windaot_RtlNtStatusToDosError(int32_t status)
{
    for (const auto& pair : errors)
        if (pair.status == status) return pair.error;
    if ((static_cast<uint32_t>(status) >> 16) == 0xc007) return LOWORD(status);
    return ERROR_MR_MID_NOT_FOUND;
}

extern "C" int32_t WINAPI windaot_CancelSynchronousIo(intptr_t /* thread */)
{
    // CancelIoEx targets a file, while CoreLib supplies a thread handle here.
    SetLastError(ERROR_NOT_SUPPORTED);
    return FALSE;
}
