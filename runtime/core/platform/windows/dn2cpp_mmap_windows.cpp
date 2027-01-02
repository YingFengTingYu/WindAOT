// dn2cpp_mmap_windows.cpp — file-backed System.IO.MemoryMappedFiles subset.
//
// Mirrors platform/posix/dn2cpp_mmap_posix.cpp's contract (see the struct comments in
// dn2cpp_core.h), except where Windows .NET itself differs from Unix .NET, and uses
// Win32 + Microsoft CRT calls instead of POSIX mmap:
// CreateFromFile keeps a CRT descriptor (from `_wsopen_s` or a Store CreateFile2
// handle owned by `_open_osfhandle`) and sizes it via `_filelengthi64`/
// `_chsize_s`; CreateViewAccessor maps a (allocation-granularity-aligned) range via
// CreateFileMapping + MapViewOfFile; Flush maps to FlushViewOfFile; Dispose maps to
// UnmapViewOfFile / `_close`.
//
// No extra handle registry is needed despite Dn2CppMappedFile/Dn2CppMappedView
// having no spare field for the CreateFileMapping HANDLE: per Win32 docs, once
// MapViewOfFile has succeeded the mapping-object handle may be closed immediately
// (the OS keeps the underlying section alive as long as a view of it remains
// mapped) — so it is opened and closed within dn2cpp_mmap_create_view itself, and
// UnmapViewOfFile/FlushViewOfFile only ever need the view's base address, never
// that handle. The CRT fd (and the file HANDLE obtained from it via
// `_get_osfhandle`, looked up only at mapping time) is the only handle that
// outlives a single call, and it already has a home: Dn2CppMappedFile.fd.
//
// Named maps / cross-process / MemoryMappedFile.CreateNew / CreateViewStream
// are carve-outs (loud NotSupportedException), same as the POSIX file.
// Semantics probed against real .NET on this target — see
// gates/build-and-run-mmap-file.sh.

#include "dn2cpp_core.h"

#include <windows.h>

#include <string>
#include <cerrno>
#include <fcntl.h>  // _O_RDONLY / _O_RDWR / _O_CREAT / _O_BINARY
#include <io.h>     // _wsopen_s / _close / _chsize_s / _filelengthi64 / _get_osfhandle
#include <share.h>  // _SH_DENYNO
#include <sys/stat.h> // _S_IREAD / _S_IWRITE

// Win32's MapViewOfFile requires the mapping offset to be a multiple of the
// system's allocation granularity (typically 64 KiB — coarser than its 4 KiB page
// size), not merely page-aligned like POSIX mmap. Queried once and cached, like
// the POSIX file caches sysconf(_SC_PAGESIZE) per call (this is cheaper still).
static int64_t dn2cpp_mmap_allocation_granularity()
{
    auto initialize = [] {
        SYSTEM_INFO si;
#ifdef DN2CPP_WINDOWS_APP
        ::GetNativeSystemInfo(&si);
#else
        ::GetSystemInfo(&si);
#endif
        return si.dwAllocationGranularity > 0
            ? static_cast<int64_t>(si.dwAllocationGranularity)
            : static_cast<int64_t>(65536);
    };
    DN2CPP_LOCAL_STATIC(const int64_t, granularity, initialize());
    return granularity;
}

static int dn2cpp_mmap_open_path(Dn2CppString* path, const wchar_t* name, int32_t fileMode,
                                 int32_t access, bool& created)
{
    const int oflag = _O_BINARY | ((access == 1) ? _O_RDONLY : _O_RDWR);
    int fd = -1;
#if defined(DN2CPP_WINDOWS_APP) && defined(DN2CPP_LEGACY_WINDOWS) && !defined(DN2CPP_WINDOWS_PHONE)
    if (fileMode == 1 || fileMode == 2) // CreateNew, Create
    {
        if (access == 1)
        {
            Dn2CppString* args[] = {
                fileMode == 1 ? dn2cpp_string_from_utf8("CreateNew", 9) : dn2cpp_string_from_utf8("Create", 6),
                dn2cpp_string_from_utf8("Read", 4)
            };
            dn2cpp_throw_argument_message(dn2cpp_sr_message("Argument_InvalidFileModeAndAccessCombo", args, 2), "access");
        }
        // Match File.OpenHandle's FileShare.Read. CREATE_ALWAYS reports whether
        // it truncated an existing file, without a separate existence check.
        HANDLE handle = ::CreateFile2(name, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ,
            fileMode == 1 ? CREATE_NEW : CREATE_ALWAYS, nullptr);
        DWORD error = ::GetLastError();
        if (handle == INVALID_HANDLE_VALUE)
        {
            if (error == ERROR_ACCESS_DENIED) dn2cpp_file_throw_open_failure(EACCES, path);
            if (error == ERROR_PATH_NOT_FOUND || error == ERROR_FILE_NOT_FOUND)
                dn2cpp_file_throw_open_failure(ENOENT, path);
            dn2cpp_throw_of(&dn2cpp_io_exception_type);
        }
        created = fileMode == 1 || error == ERROR_SUCCESS;
        fd = ::_open_osfhandle(reinterpret_cast<intptr_t>(handle), oflag);
        if (fd < 0) ::CloseHandle(handle);
        return fd;
    }
#endif
    auto openFile = [&](int flags) {
        return ::_wsopen_s(&fd, name, oflag | flags, _SH_DENYNO, _S_IREAD | _S_IWRITE);
    };
    errno_t opened = openFile(0);
    if (fileMode == 4 && opened == ENOENT)
    {
        // Only undo a file created by this call if capacity validation fails.
        opened = openFile(_O_CREAT | _O_EXCL);
        created = opened == 0;
        if (opened == EEXIST) opened = openFile(0);
    }
    if (fd < 0) dn2cpp_file_throw_open_failure(static_cast<int>(opened), path);
    return fd;
}

Dn2CppMappedFile* dn2cpp_mmap_create_from_file(Dn2CppString* path, Dn2CppString* mapName,
                                              int32_t fileMode, int32_t access, int64_t capacity)
{
    dn2cpp_mmap_validate_path_create(path, fileMode, mapName, capacity, access);
#ifdef DN2CPP_WINDOWS_PHONE
    dn2cpp_throw_platform_not_supported("The Phone API partition does not provide file mapping.");
#endif
    // Named sections are outside the file-backed subset on Windows.
    if (mapName != nullptr || (access != 0 && access != 1))
        dn2cpp_throw_of(&dn2cpp_not_supported_exception_type);
#if !defined(DN2CPP_WINDOWS_APP) || !defined(DN2CPP_LEGACY_WINDOWS)
    if (fileMode != 3 && fileMode != 4) // Open=3, OpenOrCreate=4
        dn2cpp_throw_of(&dn2cpp_not_supported_exception_type);
#endif
    path = dn2cpp_path_get_full_path(path);
    // Preserve UTF-16 code units even when the CRT uses a legacy code page.
    const std::wstring p(path->chars, path->chars + path->length);
    auto* f = dn2cpp_mmap_file_new();
    bool created = false;
    int fd = dn2cpp_mmap_open_path(path, p.c_str(), fileMode, access, created);
    int64_t len;
    try
    {
        if (fd < 0) dn2cpp_throw_of(&dn2cpp_io_exception_type);
        len = ::_filelengthi64(fd);
        if (len < 0) dn2cpp_throw_of(&dn2cpp_io_exception_type);
        dn2cpp_mmap_validate_capacity(len, capacity, access, 0);
        if (access == 0 && capacity > len)
        {
            if (::_chsize_s(fd, capacity) != 0)
                dn2cpp_throw_of(&dn2cpp_io_exception_type);
            len = capacity;
        }
    }
    catch (...)
    {
        if (fd >= 0) ::_close(fd);
        if (created) ::_wunlink(p.c_str());
        throw;
    }

    f->fd = fd;
    f->access = access;
    f->length = len;
    return f;
}

void dn2cpp_mmap_file_dispose(Dn2CppMappedFile* f)
{
    dn2cpp_null_check(f);
    if (f->sync == nullptr) dn2cpp_throw_null_reference();
    Dn2CppMonitorGuard guard(f->sync);
    int32_t fd = f->fd;
    f->fd = -1;
    if (fd >= 0) ::_close(fd);
    dn2cpp_mmap_dispose_source(f);
    dn2cpp_gc_suppress_finalize(f);
}

Dn2CppMappedFile* dn2cpp_mmap_create_from_handle(intptr_t handle, Dn2CppString* mapName, int32_t access,
                                                int64_t capacity, int32_t inheritability,
                                                int64_t validationLength, int32_t hasValidationLength)
{
    HANDLE source = reinterpret_cast<HANDLE>(handle);
#if defined(DN2CPP_WINDOWS_PHONE)
    dn2cpp_throw_platform_not_supported("The Phone API partition does not provide file mapping.");
#elif defined(DN2CPP_WINDOWS_APP)
    FILE_STANDARD_INFO info;
    if (!::GetFileInformationByHandleEx(source, FileStandardInfo, &info, sizeof(info)))
        dn2cpp_throw_of(&dn2cpp_io_exception_type);
    int64_t length = info.EndOfFile.QuadPart;
#else
    LARGE_INTEGER size;
    if (!::GetFileSizeEx(source, &size)) dn2cpp_throw_of(&dn2cpp_io_exception_type);
    int64_t length = size.QuadPart;
#endif
#ifndef DN2CPP_WINDOWS_PHONE
    int64_t checkedLength = hasValidationLength ? validationLength : length;
    dn2cpp_mmap_validate_capacity(checkedLength,
        capacity, access, inheritability);
    if (mapName != nullptr)
        dn2cpp_throw_of(&dn2cpp_not_supported_exception_type);
    int64_t mapLength = hasValidationLength
        ? (capacity == 0 ? validationLength : capacity)
        : (capacity > length ? capacity : length);
    auto* f = dn2cpp_mmap_file_new();
    HANDLE copy;
    if (!::DuplicateHandle(::GetCurrentProcess(), source, ::GetCurrentProcess(),
        &copy, 0, inheritability != 0, DUPLICATE_SAME_ACCESS))
        dn2cpp_throw_of(&dn2cpp_io_exception_type);
    int fd = ::_open_osfhandle(reinterpret_cast<intptr_t>(copy),
        _O_BINARY | (access == 1 ? _O_RDONLY : _O_RDWR));
    if (fd < 0)
    {
        ::CloseHandle(copy);
        dn2cpp_throw_of(&dn2cpp_io_exception_type);
    }
    f->fd = fd;
    // Duplicated handles share the stream's file position; resize without seeking.
    if (mapLength > length)
    {
        LARGE_INTEGER end;
        end.QuadPart = mapLength;
#if _WIN32_WINNT < 0x0600 && !defined(DN2CPP_WINDOWS_APP)
        // Creating a writable section extends the file even before the
        // first view. Pass both halves, including on 32-bit XP.
        HANDLE section = ::CreateFileMappingW(copy, nullptr, PAGE_READWRITE,
            static_cast<DWORD>(end.HighPart), end.LowPart, nullptr);
        if (section) ::CloseHandle(section);
        else
#else
        FILE_END_OF_FILE_INFO info;
        info.EndOfFile = end;
        if (!::SetFileInformationByHandle(copy, FileEndOfFileInfo, &info, sizeof(info)))
#endif
        {
            dn2cpp_mmap_file_dispose(f);
            dn2cpp_throw_of(&dn2cpp_io_exception_type);
        }
    }
    f->access = access;
    f->length = mapLength;
    return f;
#endif
}

// A mapping the OS refused, raised as .NET's Win32Marshal raises it: Windows refuses
// a view past the section, or a write view of a read-only one, with
// ERROR_ACCESS_DENIED, which is UnauthorizedAccessException; the other errors these
// calls return are IOException.
[[noreturn]] static void dn2cpp_mmap_throw_win32(DWORD err)
{
    if (err == ERROR_ACCESS_DENIED)
        dn2cpp_throw_sr0(&dn2cpp_unauthorized_access_exception_type, DN2CPP_SR_MMF_IO_DENIED);
    dn2cpp_throw_of(&dn2cpp_io_exception_type);
}

Dn2CppMappedView dn2cpp_mmap_create_view(Dn2CppMappedFile* f, int64_t offset, int64_t size, int32_t access)
{
    dn2cpp_null_check(f);
    if (f->sync == nullptr) dn2cpp_throw_null_reference();
    // .NET checks the arguments before it touches the map's handle.
    if (offset < 0)
        dn2cpp_throw_argument_out_of_range_bound(DN2CPP_SR_MUST_BE_NON_NEGATIVE, "offset", offset, 0, 8);
    if (size < 0)
        dn2cpp_throw_argument_out_of_range_param(DN2CPP_SR_MMF_SIZE_NEGATIVE, "size");
    if (access < 0 || access > 5)
        dn2cpp_throw_argument_out_of_range_param(DN2CPP_SR_ARGUMENT_OUT_OF_RANGE, "access");
    if (sizeof(void*) == 4 && static_cast<uint64_t>(size) > 0xFFFFFFFFull)
        dn2cpp_throw_argument_out_of_range_param(DN2CPP_SR_MMF_SIZE_PAST_ADDRESS_SPACE, "size");

    // Windows .NET checks no range itself: it widens the view down to the allocation
    // granularity MapViewOfFile requires and lets that call refuse a range past the
    // section. A size of 0 maps to the section's end.
    int64_t extra = offset % dn2cpp_mmap_allocation_granularity();
    int64_t alignedOffset = offset - extra;
    uint64_t mapSize = size != 0 ? static_cast<uint64_t>(size) + static_cast<uint64_t>(extra) : 0;
    if (sizeof(void*) == 4 && mapSize > 0xFFFFFFFFull)
        dn2cpp_throw_argument_out_of_range_param(DN2CPP_SR_MMF_SIZE_PAST_ADDRESS_SPACE, "size");
#ifndef DN2CPP_LEGACY_WINDOWS
    MEMORYSTATUSEX memory;
    memory.dwLength = static_cast<DWORD>(sizeof(memory));
    if (::GlobalMemoryStatusEx(&memory) && mapSize >= memory.ullTotalVirtual)
        dn2cpp_throw_sr0(&dn2cpp_io_exception_type, DN2CPP_SR_MMF_NOT_ENOUGH_MEMORY);
#endif
#ifdef DN2CPP_WINDOWS_PHONE
    dn2cpp_throw_platform_not_supported("The Phone API partition does not provide file mapping.");
#else

    Dn2CppMonitorGuard guard(f->sync);
    if (f->fd < 0) dn2cpp_throw_object_disposed();
    if (access != 0 && access != 1)
        dn2cpp_throw_of(&dn2cpp_not_supported_exception_type);
    if (f->access == 1 && access == 0)
        dn2cpp_mmap_throw_win32(ERROR_ACCESS_DENIED);

    HANDLE hFile = reinterpret_cast<HANDLE>(::_get_osfhandle(f->fd));
    if (hFile == INVALID_HANDLE_VALUE)
        dn2cpp_throw_of(&dn2cpp_io_exception_type);

    DWORD protect = (access == 1) ? PAGE_READONLY : PAGE_READWRITE;
    // The section is the map's length, as .NET's section is the map's capacity (a
    // ReadWrite map grew the file to it), so MapViewOfFile refuses the same ranges.
#ifdef DN2CPP_WINDOWS_APP
    HANDLE hMap = ::CreateFileMappingFromApp(hFile, nullptr, protect,
        static_cast<ULONG64>(f->length), nullptr);
#else
    HANDLE hMap = ::CreateFileMappingA(hFile, nullptr, protect,
        static_cast<DWORD>(static_cast<uint64_t>(f->length) >> 32),
        static_cast<DWORD>(static_cast<uint64_t>(f->length) & 0xFFFFFFFFu), nullptr);
#endif
    if (hMap == nullptr)
        dn2cpp_mmap_throw_win32(::GetLastError());

    DWORD desiredAccess = (access == 1) ? FILE_MAP_READ : FILE_MAP_WRITE; // WRITE implies READ
#ifdef DN2CPP_WINDOWS_APP
    void* m = ::MapViewOfFileFromApp(hMap, desiredAccess, static_cast<ULONG64>(alignedOffset),
                                     static_cast<SIZE_T>(mapSize));
#else
    void* m = ::MapViewOfFile(hMap, desiredAccess,
        static_cast<DWORD>(static_cast<uint64_t>(alignedOffset) >> 32),
        static_cast<DWORD>(static_cast<uint64_t>(alignedOffset) & 0xFFFFFFFFu),
        static_cast<SIZE_T>(mapSize));
#endif
    DWORD mapError = ::GetLastError();
    // Safe to close the mapping-object handle now regardless of outcome: once a
    // view is mapped, Windows keeps the underlying section alive on its own until
    // the last view of it is unmapped (see the file header comment).
    ::CloseHandle(hMap);
    if (m == nullptr)
        dn2cpp_mmap_throw_win32(mapError);

    // A view of the section's rest reports what VirtualQuery finds, as .NET's does: a
    // mapped view occupies whole pages, so a short file's last page reads back as
    // zero-filled capacity, and an offset past that page leaves a negative capacity,
    // which the accessor .NET builds on the view refuses.
    int64_t capacity = size;
    int64_t mapLen = static_cast<int64_t>(mapSize);
    if (size == 0)
    {
        MEMORY_BASIC_INFORMATION mbi;
        if (::VirtualQuery(m, &mbi, sizeof(mbi)) == 0)
        {
            ::UnmapViewOfFile(m);
            dn2cpp_throw_of(&dn2cpp_io_exception_type);
        }
        mapLen = static_cast<int64_t>(mbi.RegionSize);
        capacity = mapLen - extra;
        if (capacity < 0)
        {
            ::UnmapViewOfFile(m);
            dn2cpp_throw_argument_out_of_range_bound(DN2CPP_SR_MUST_BE_NON_NEGATIVE, "capacity",
                capacity, 0, 8);
        }
    }

    Dn2CppMappedView v;
    v.mapBase = static_cast<uint8_t*>(m);
    v.mapLen = mapLen;
    v.addr = v.mapBase + extra;
    v.capacity = capacity;
    v.access = access;
    return v;
#endif
}

void dn2cpp_mmap_view_flush(Dn2CppMappedView v)
{
    if (v.mapBase == nullptr || v.mapLen <= 0) return;
#ifdef DN2CPP_WINDOWS_PHONE
    dn2cpp_throw_platform_not_supported("The Phone API partition does not provide file mapping.");
#else
    // Match MemoryMappedView.Windows.cs: a transient NTFS lock violation
    // gets bounded retries. Surface other failures immediately.
    const SIZE_T bytes = static_cast<SIZE_T>(v.mapLen);
    if (::FlushViewOfFile(v.mapBase, bytes)) return;
    DWORD error = ::GetLastError();
    for (int wait = 0; wait < 15 && error == ERROR_LOCK_VIOLATION; ++wait)
    {
        dn2cpp_thread_sleep(1 << wait);
        for (int retry = 0; retry < 20; ++retry)
        {
            if (::FlushViewOfFile(v.mapBase, bytes)) return;
            error = ::GetLastError();
            if (error != ERROR_LOCK_VIOLATION) break;
            dn2cpp_thread_yield();
        }
    }
    dn2cpp_mmap_throw_win32(error);
#endif
}

void dn2cpp_mmap_view_dispose(Dn2CppMappedView v)
{
    if (v.mapBase != nullptr && v.mapLen > 0)
#ifdef DN2CPP_WINDOWS_PHONE
        dn2cpp_throw_platform_not_supported("The Phone API partition does not provide file mapping.");
#else
        ::UnmapViewOfFile(v.mapBase);
#endif
}
