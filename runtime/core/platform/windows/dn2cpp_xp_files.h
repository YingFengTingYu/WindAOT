#pragma once

#include "dn2cpp_xp.h"

#ifdef DN2CPP_WIN32_XP
#include <cstdint>
#include <winternl.h>
#include <cwchar>
#include <memory>
#include <new>

namespace dn2cpp_xp
{
inline BOOL file_unavailable()
{
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}

// Native file information queries use the same layouts as these particular
// Win32 classes, with different class numbers. In particular the 64-bit
// EndOfFile operation does not disturb the source handle's seek position.
inline BOOL file_information(intptr_t file, int kind, void* buffer, uint32_t size, bool set)
{
    using Operation = NTSTATUS (NTAPI*)(HANDLE, PIO_STATUS_BLOCK, PVOID, ULONG, ULONG);
    using Translate = ULONG (NTAPI*)(NTSTATUS);
    DN2CPP_LOCAL_STATIC(auto, ntdll, ::GetModuleHandleW(L"ntdll.dll"));
    DN2CPP_LOCAL_STATIC(auto, query, reinterpret_cast<Operation>(::GetProcAddress(ntdll, "NtQueryInformationFile")));
    DN2CPP_LOCAL_STATIC(auto, change, reinterpret_cast<Operation>(::GetProcAddress(ntdll, "NtSetInformationFile")));
    DN2CPP_LOCAL_STATIC(auto, translate, reinterpret_cast<Translate>(::GetProcAddress(ntdll, "RtlNtStatusToDosError")));
    Operation operation = set ? change : query;
    if (!operation || !translate) return file_unavailable();
    ULONG info = 0;
    switch (kind)
    {
        case 0: info = 4; break;                       // FileBasicInformation
        case 1: if (!set) info = 5; break;             // FileStandardInformation
        case 2: if (!set) info = 9; break;             // FileNameInformation
        case 4: if (set) info = 13; break;             // FileDispositionInformation
        case 5: if (set) info = 19; break;             // FileAllocationInformation
        case 6: if (set) info = 20; break;             // FileEndOfFileInformation
        case 7: if (!set) info = 22; break;            // FileStreamInformation
        case 8: if (!set) info = 28; break;            // FileCompressionInformation
        case 9: if (!set) info = 35; break;            // FileAttributeTagInformation
    }
    if (!info) return file_unavailable();
    if (!buffer || !size) { ::SetLastError(ERROR_INVALID_PARAMETER); return FALSE; }
    constexpr NTSTATUS pending = 0x103;
    IO_STATUS_BLOCK ios{};
    ios.Status = pending;
    HANDLE handle = reinterpret_cast<HANDLE>(file);
    NTSTATUS status = operation(handle, &ios, buffer, size, info);
    if (status == pending)
    {
        // Other I/O on this handle can also signal it. Keep the status
        // block and buffer alive until this particular request completes.
        volatile IO_STATUS_BLOCK* completion = &ios;
        do
        {
            DWORD wait = ::WaitForSingleObject(handle, 10);
            status = completion->Status;
            if (status == pending && wait != WAIT_TIMEOUT) ::Sleep(1);
        } while (status == pending);
    }
    if (status == 0) return TRUE;
    ::SetLastError(translate(status));
    return FALSE;
}

// CoreLib resolves junctions by opening the target, then requesting its
// normalized DOS path. FileNameInformation is volume-relative. A serial
// number is only a hint: confirm the identity of the reopened name too.
inline DWORD final_dos_path(HANDLE file, wchar_t* output, DWORD capacity, DWORD& result)
{
    BY_HANDLE_FILE_INFORMATION source;
    if (!::GetFileInformationByHandle(file, &source)) return ::GetLastError();
    if (!source.nFileIndexHigh && !source.nFileIndexLow) return ERROR_NOT_SUPPORTED;

    // Keep both extended-length buffers off the stack of the caller.
    struct Paths
    {
        struct { DWORD bytes; wchar_t name[32768]; } info;
        wchar_t dos[32768];
    };
    std::unique_ptr<Paths> paths(new (std::nothrow) Paths);
    if (!paths) return ERROR_NOT_ENOUGH_MEMORY;
    if (!file_information(reinterpret_cast<intptr_t>(file), 2, &paths->info, sizeof(paths->info), false))
        return ::GetLastError();
    const DWORD bytes = paths->info.bytes;
    const DWORD chars = bytes / sizeof(wchar_t);
    if (!chars || bytes % sizeof(wchar_t) || paths->info.name[0] != L'\\') return ERROR_NOT_SUPPORTED;
    constexpr wchar_t prefix[] = L"\\\\?\\A:";
    constexpr DWORD start = sizeof(prefix) / sizeof(wchar_t) - 1;
    if (chars >= 32768 - start) return ERROR_FILENAME_EXCED_RANGE;
    std::wmemcpy(paths->dos, prefix, start);
    std::wmemcpy(paths->dos + start, paths->info.name, chars);
    paths->dos[start + chars] = 0;

    DWORD drives = ::GetLogicalDrives();
    if (!drives) return ::GetLastError();
    DWORD error = ERROR_NOT_SUPPORTED;
    for (wchar_t root[] = L"A:\\"; drives; drives >>= 1, ++root[0])
    {
        if (!(drives & 1)) continue;
        // Do not contact network drives or prompt for removable media.
        UINT type = ::GetDriveTypeW(root);
        if (type != DRIVE_FIXED && type != DRIVE_RAMDISK) continue;
        DWORD serial;
        if (!::GetVolumeInformationW(root, nullptr, 0, &serial, nullptr, nullptr, nullptr, 0) ||
            serial != source.dwVolumeSerialNumber) continue;
        paths->dos[4] = root[0];
        wchar_t* path = paths->info.name;
        DWORD length = ::GetLongPathNameW(paths->dos, path, 32768);
        if (!length) { error = ::GetLastError(); continue; }
        if (length >= 32768) return ERROR_FILENAME_EXCED_RANGE;
        HANDLE check = ::CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, nullptr);
        if (check == INVALID_HANDLE_VALUE) { error = ::GetLastError(); continue; }
        BY_HANDLE_FILE_INFORMATION target;
        BOOL ok = ::GetFileInformationByHandle(check, &target);
        error = ok ? ERROR_NOT_SUPPORTED : ::GetLastError();
        ::CloseHandle(check);
        if (!ok || target.dwVolumeSerialNumber != source.dwVolumeSerialNumber ||
            target.nFileIndexHigh != source.nFileIndexHigh || target.nFileIndexLow != source.nFileIndexLow)
            continue;
        if (capacity <= length) result = length + 1;
        else
        {
            std::wmemcpy(output, path, length + 1);
            result = length;
        }
        return ERROR_SUCCESS;
    }
    return error;
}

inline DWORD final_path(HANDLE handle, wchar_t* buffer, DWORD capacity, DWORD flags)
{
    if (flags) { ::SetLastError(ERROR_NOT_SUPPORTED); return 0; }
    if (!buffer && capacity) { ::SetLastError(ERROR_INVALID_PARAMETER); return 0; }
    DWORD result = 0;
    DWORD error = final_dos_path(handle, buffer, capacity, result);
    if (error) ::SetLastError(error);
    return result;
}
}
#endif
