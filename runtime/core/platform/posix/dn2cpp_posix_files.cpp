// Additional Unix PAL entry points for the .NET 11.0.1 implementation assemblies.
// ABI and error contracts follow dotnet/dotnet d203efbcc95e6e682202de9bfe890a1bfd20a3f9,
// src/runtime/src/native/libs/System.Native/{pal_io,pal_uid,pal_mount,pal_time,pal_runtimeinformation}.
// Copyright (c) .NET Foundation and Contributors. MIT (DOTNET-FOUNDATION-LICENSE.txt).

#include "platform/dn2cpp_unix_abi.h"

#include <cerrno>
#include <climits>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cstdlib>
#include <fcntl.h>
#include <grp.h>
#include <memory>
#include <pthread.h>
#include <sys/mman.h>
#include <sys/resource.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/utsname.h>
#include <unistd.h>

#if defined(__linux__)
#include <mntent.h>
#include <sys/inotify.h>
#include <sys/syscall.h>
#include <sys/statfs.h>
#elif defined(__APPLE__) || defined(__FreeBSD__) || defined(__OpenBSD__) || defined(__DragonFly__)
#include <sys/param.h>
#include <sys/mount.h>
#else
#include <sys/statvfs.h>
#endif

namespace
{
// These are managed UInt64 fields on ILP32 as well as LP64.
struct MountSpace
{
    uint64_t available;
    uint64_t free;
    uint64_t total;
};

struct ProcessCpuTimes
{
    uint64_t elapsed;
    uint64_t kernel;
    uint64_t user;
};

static_assert(sizeof(MountSpace) == 24 && offsetof(MountSpace, free) == 8 && offsetof(MountSpace, total) == 16,
              "Interop.Sys.MountPointInformation");
static_assert(sizeof(ProcessCpuTimes) == 24 && offsetof(ProcessCpuTimes, kernel) == 8 && offsetof(ProcessCpuTimes, user) == 16,
              "Interop.Sys.ProcessCpuInformation");
static_assert(sizeof(off_t) == 8, "The file PAL requires 64-bit offsets");

// Access modes occupy the low nibble. The two nonblocking pipe flags
// (0x400 and 0x800) are invalid for Open and OpenAt.
int open_flags(int32_t flags)
{
    int result = O_NOCTTY;
#if defined(__ANDROID__) && !defined(__LP64__)
    // Pre-Lollipop x86 Bionic forwards openat flags unchanged even with 64-bit off_t.
    result |= O_LARGEFILE;
#endif
    switch (flags & 0xf)
    {
        case 0: result |= O_RDONLY; break;
        case 1: result |= O_WRONLY; break;
        case 2: result |= O_RDWR; break;
        default: return -1;
    }
    if (flags & ~0x13ff) return -1;
    if (flags & 0x0010) result |= O_CLOEXEC;
    if (flags & 0x0020) result |= O_CREAT;
    if (flags & 0x0040) result |= O_EXCL;
    if (flags & 0x0080) result |= O_TRUNC;
    if (flags & 0x0100) result |= O_SYNC;
    if (flags & 0x0200) result |= O_NOFOLLOW;
    if (flags & 0x1000) result |= O_DIRECTORY;
    return result;
}

uint64_t nanos(const struct timeval& t)
{
    return static_cast<uint64_t>(t.tv_sec) * 1000000000ULL + static_cast<uint64_t>(t.tv_usec) * 1000ULL;
}
} // namespace

extern "C" {

// The existing timestamp PAL uses nanosecond ticks on the monotonic clock.
uint64_t SystemNative_GetTimestamp(void);

#if defined(__linux__)
// FileSystemWatcher reads the native records directly. Keep the descriptor
// blocking and close-on-exec as in System.Native, and leave errno intact.
static_assert(offsetof(inotify_event, wd) == 0 && offsetof(inotify_event, mask) == 4 &&
              offsetof(inotify_event, cookie) == 8 && offsetof(inotify_event, len) == 12 &&
              offsetof(inotify_event, name) == 16, "Interop.Sys inotify record layout");

intptr_t SystemNative_INotifyInit(void)
{
#if defined(__ANDROID__) && __ANDROID_API__ < 21
    return ::syscall(SYS_inotify_init1, IN_CLOEXEC);
#else
    return ::inotify_init1(IN_CLOEXEC);
#endif
}

int32_t SystemNative_INotifyAddWatch(intptr_t fd, const char* path, uint32_t mask)
{
#ifndef IN_EXCL_UNLINK
    // The managed PAL mask includes this flag even on older Linux headers.
    mask &= ~uint32_t(0x04000000);
#endif
    return ::inotify_add_watch(static_cast<int>(fd), path, mask);
}

int32_t SystemNative_INotifyRemoveWatch(intptr_t fd, int32_t wd)
{
    return ::inotify_rm_watch(static_cast<int>(fd), wd);
}
#endif

intptr_t SystemNative_OpenAt(intptr_t dir, const char* name, int32_t flags, int32_t mode)
{
    const int native = open_flags(flags);
    if (native < 0)
    {
        errno = EINVAL;
        return -1;
    }
    int fd;
    do { fd = ::openat(static_cast<int>(dir), name, native, static_cast<mode_t>(mode)); }
    while (fd < 0 && errno == EINTR);
    return fd;
}

int32_t SystemNative_MkDirAt(intptr_t dir, const char* name, int32_t mode)
{
    int rc;
    do { rc = ::mkdirat(static_cast<int>(dir), name, static_cast<mode_t>(mode)); }
    while (rc < 0 && errno == EINTR);
    return rc;
}

char* SystemNative_MkdTemp(char* pathTemplate)
{
    char* result;
    do { result = ::mkdtemp(pathTemplate); }
    while (result == nullptr && errno == EINTR);
    return result;
}

int32_t SystemNative_UnlinkAt(intptr_t dir, const char* name, int32_t flags)
{
    if (flags != 0 && flags != 1)
    {
        errno = EINVAL;
        return -1;
    }
    int rc;
    do { rc = ::unlinkat(static_cast<int>(dir), name, flags == 1 ? AT_REMOVEDIR : 0); }
    while (rc < 0 && errno == EINTR);
    return rc;
}

void* SystemNative_MMap(void* address, uint64_t length, int32_t protection, int32_t flags,
                        intptr_t fd, int64_t offset)
{
    if (length > SIZE_MAX)
    {
        errno = ERANGE;
        return nullptr;
    }
    if ((protection & ~7) || (flags & ~0x13))
    {
        errno = EINVAL;
        return nullptr;
    }
    int prot = PROT_NONE;
    if (protection & 1) prot |= PROT_READ;
    if (protection & 2) prot |= PROT_WRITE;
    if (protection & 4) prot |= PROT_EXEC;
    int map = 0;
    if (flags & 1) map |= MAP_SHARED;
    if (flags & 2) map |= MAP_PRIVATE;
    if (flags & 0x10) map |= MAP_ANON;
    void* result = ::mmap(address, static_cast<size_t>(length), prot, map, static_cast<int>(fd), static_cast<off_t>(offset));
    return result == MAP_FAILED ? nullptr : result;
}

// Apply the fixed managed PAL protection flags to an existing mapped range.
// Used by the official BCL bounded-memory tests as well as explicit native imports.
int32_t SystemNative_MProtect(void* address, uint64_t length, int32_t protection)
{
    if (length > SIZE_MAX)
    {
        errno = ERANGE;
        return -1;
    }
    if (protection & ~7)
    {
        errno = EINVAL;
        return -1;
    }
    int prot = PROT_NONE;
    if (protection & 1) prot |= PROT_READ;
    if (protection & 2) prot |= PROT_WRITE;
    if (protection & 4) prot |= PROT_EXEC;
    return ::mprotect(address, static_cast<size_t>(length), prot);
}

// MemoryMappedFiles uses the same native descriptors and shared-memory objects as
// the managed System.Native contract. Kernel support and the sysroot are separate.
int32_t SystemNative_MAdvise(void* address, uint64_t length, int32_t advice)
{
    if (length > SIZE_MAX) { errno = ERANGE; return -1; }
    if (advice != 1) { errno = EINVAL; return -1; }
#if defined(MADV_DONTFORK)
    return ::madvise(address, static_cast<size_t>(length), MADV_DONTFORK);
#else
    (void)address;
    errno = ENOTSUP;
    return -1;
#endif
}

#if defined(__linux__) && defined(SYS_memfd_create)
// Linux UAPI values: use syscalls so the feature does not require glibc 2.27.
static constexpr unsigned kMemfdFlags = 0x0001u | 0x0002u;
static constexpr int kAddSeals = 1024 + 9;
static constexpr int kSealWrite = 0x0008;
#endif

int32_t SystemNative_IsMemfdSupported(void)
{
#if defined(__linux__) && defined(SYS_memfd_create)
    struct utsname uts{};
    int major = 0, minor = 0;
    if (::uname(&uts) == 0 && std::sscanf(uts.release, "%d.%d", &major, &minor) == 2 &&
        (major < 3 || (major == 3 && minor < 17))) return 0;
    int fd = static_cast<int>(::syscall(SYS_memfd_create, "windaot-probe", kMemfdFlags));
    if (fd < 0) return 0;
    ::close(fd);
    return 1;
#else
    errno = ENOTSUP;
    return 0;
#endif
}

intptr_t SystemNative_MemfdCreate(const char* name, int32_t isReadonly)
{
#if defined(__linux__) && defined(SYS_memfd_create)
    int fd = static_cast<int>(::syscall(SYS_memfd_create, name, kMemfdFlags));
    if (fd < 0 || !isReadonly) return fd;
    int rc;
    do { rc = ::fcntl(fd, kAddSeals, kSealWrite); } while (rc < 0 && errno == EINTR);
    if (rc < 0)
    {
        const int error = errno;
        ::close(fd);
        errno = error;
        return -1;
    }
    return fd;
#else
    (void)name; (void)isReadonly;
    errno = ENOTSUP;
    return -1;
#endif
}

intptr_t SystemNative_ShmOpen(const char* name, int32_t flags, int32_t mode)
{
#if defined(__linux__) && !defined(__ANDROID__) && !defined(__BIONIC__)
    const int native = open_flags(flags);
    if (native < 0) { errno = EINVAL; return -1; }
    return ::shm_open(name, native, static_cast<mode_t>(mode));
#else
    (void)name; (void)flags; (void)mode;
    errno = ENOTSUP;
    return -1;
#endif
}

int32_t SystemNative_ShmUnlink(const char* name)
{
#if defined(__linux__) && !defined(__ANDROID__) && !defined(__BIONIC__)
    int rc;
    do { rc = ::shm_unlink(name); } while (rc < 0 && errno == EINTR);
    return rc;
#else
    (void)name;
    errno = ENOTSUP;
    return -1;
#endif
}

int32_t SystemNative_LockFileRegion(intptr_t fd, int64_t offset, int64_t length, int16_t kind)
{
    if (offset < 0 || length < 0)
    {
        errno = EINVAL;
        return -1;
    }
#if defined(__ANDROID__) && !defined(__LP64__)
    // NDK r16b leaves flock and F_SETLK at 32 bits with _FILE_OFFSET_BITS=64.
    // Pair the explicit layout with the command from the target's headers.
    struct flock64 region{};
    constexpr int command = F_SETLK64;
    static_assert(sizeof(region.l_start) == 8 && sizeof(region.l_len) == 8, "Android file lock range");
#else
    struct flock region{};
    constexpr int command = F_SETLK;
#endif
    region.l_whence = SEEK_SET;
    region.l_start = static_cast<off_t>(offset);
    region.l_len = static_cast<off_t>(length);
    // Managed Interop.Sys.LockType is fixed across targets. Native F_* values vary.
    region.l_type = kind == 0 ? F_RDLCK : kind == 1 ? F_WRLCK : F_UNLCK;
    int rc;
    do { rc = ::fcntl(static_cast<int>(fd), command, &region); }
    while (rc < 0 && errno == EINTR);
    return rc;
}

int32_t SystemNative_GetPwNamR(const char* name, Dn2CppPalPasswd* pwd, char* buffer, int32_t size)
{
    if (!name || !pwd || !buffer || size < 0) return EINVAL;
    struct passwd entry{};
    struct passwd* found = nullptr;
    int error;
    do { error = ::getpwnam_r(name, &entry, buffer, static_cast<size_t>(size), &found); }
    while (error == EINTR);
    return dn2cpp_pal_convert_passwd(error, &entry, found, pwd);
}

int32_t SystemNative_GetGroupList(const char* name, uint32_t group, uint32_t* groups, int32_t* count)
{
    if (!name || !count || *count < 0 || (!groups && *count != 0))
    {
        errno = EINVAL;
        return -1;
    }
    const int capacity = *count;
    for (;;)
    {
        int available = capacity;
#if !defined(__linux__)
        // On macOS getgrouplist uses process-wide group enumeration state.
        static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
        int error = ::pthread_mutex_lock(&lock);
        if (error)
        {
            *count = -1;
            errno = error;
            return -1;
        }
#endif
        errno = 0;
#if defined(__APPLE__)
        int rc = ::getgrouplist(name, static_cast<int>(group), reinterpret_cast<int*>(groups), &available);
#else
        static_assert(sizeof(gid_t) == sizeof(uint32_t), "Interop.Sys.GetGroupList requires 32-bit gids");
        int rc = ::getgrouplist(name, static_cast<gid_t>(group), reinterpret_cast<gid_t*>(groups), &available);
#endif
#if !defined(__linux__)
        ::pthread_mutex_unlock(&lock);
#endif
        if (rc >= 0 || available > capacity)
            *count = available;
        else if (available == capacity && errno == 0)
            *count = capacity > INT_MAX / 2 ? INT_MAX : capacity * 2;
        else if (errno == EINTR)
            continue;
        else
            *count = -1;
        return rc;
    }
}

int32_t SystemNative_GetPeerID(intptr_t descriptor, uint32_t* uid)
{
    if (!uid)
    {
        errno = EFAULT;
        return -1;
    }
    const int fd = static_cast<int>(descriptor);
#if defined(__linux__) && defined(SO_PEERCRED)
    struct ucred peer{};
    socklen_t size = sizeof(peer);
    if (::getsockopt(fd, SOL_SOCKET, SO_PEERCRED, &peer, &size) < 0) return -1;
    *uid = static_cast<uint32_t>(peer.uid);
#elif defined(__APPLE__) || defined(__FreeBSD__) || defined(__OpenBSD__) || defined(__NetBSD__) || defined(__DragonFly__)
    uid_t peer;
    gid_t group;
    if (::getpeereid(fd, &peer, &group) < 0) return -1;
    *uid = static_cast<uint32_t>(peer);
#else
    (void)fd;
    errno = ENOTSUP;
    return -1;
#endif
    return 0;
}

int32_t SystemNative_GetUnixVersion(char* version, int32_t* capacity)
{
    if (!capacity || *capacity < 0 || (!version && *capacity != 0))
    {
        errno = EINVAL;
        return -1;
    }
    struct utsname system{};
    if (::uname(&system) != 0) return -1;
    const int written = std::snprintf(version, static_cast<size_t>(*capacity), "%s %s %s",
                                      system.sysname, system.release, system.version);
    if (written < 0) return -1;
    // The .NET 11 PAL retries only when the payload exceeds the capacity.
    if (written <= *capacity) return 0;
    *capacity = written + 1;
    return -1;
}

int32_t SystemNative_GetAllMountPoints(void (*onFound)(void*, const char*), void* context)
{
    if (!onFound)
    {
        errno = EINVAL;
        return -1;
    }
#if defined(__linux__)
#if defined(__ANDROID__) && __ANDROID_API__ < 23
    std::unique_ptr<FILE, decltype(&std::fclose)> file(std::fopen("/proc/mounts", "r"), std::fclose);
#else
    std::unique_ptr<FILE, decltype(&::endmntent)> file(::setmntent("/proc/mounts", "r"), ::endmntent);
#endif
    if (!file) return -1;
    // This PAL also runs on small worker stacks.
    constexpr int capacity = 8192;
    std::unique_ptr<char, decltype(&std::free)> scratch(static_cast<char*>(std::malloc(capacity)), std::free);
    if (!scratch) return -1;
#if defined(__ANDROID__) && __ANDROID_API__ < 23
    // Bionic's getmntent and then getmntent_r were stubs through API 22.
    // Parse all six fields and preserve the escaped directory as Bionic does.
    while (std::fgets(scratch.get(), capacity, file.get()))
    {
        if (!std::strchr(scratch.get(), '\n') && !std::feof(file.get()))
        {
            errno = ERANGE;
            return -1;
        }
        int start = 0, end = 0, frequency, pass;
        if (std::sscanf(scratch.get(), "%*s %n%*s%n %*s %*s %d %d", &start, &end, &frequency, &pass) == 2)
        {
            scratch.get()[end] = '\0';
            onFound(context, scratch.get() + start);
        }
    }
#else
    struct mntent entry{};
    while (::getmntent_r(file.get(), &entry, scratch.get(), capacity))
        onFound(context, entry.mnt_dir);
#endif
    if (::ferror(file.get())) return -1;
    return 0;
#elif defined(__APPLE__) || defined(__FreeBSD__) || defined(__OpenBSD__) || defined(__DragonFly__) || defined(__NetBSD__)
    for (;;)
    {
#if defined(__NetBSD__)
        typedef struct statvfs Mount;
        int count = ::getvfsstat(nullptr, 0, MNT_NOWAIT);
#else
        typedef struct statfs Mount;
        int count = ::getfsstat(nullptr, 0, MNT_NOWAIT);
#endif
        if (count < 0) return -1;
        // The extra entry distinguishes a complete snapshot from a table that grew.
        if (static_cast<size_t>(count) >= INT_MAX / sizeof(Mount))
        {
            errno = ENOMEM;
            return -1;
        }
        const int capacity = count + 1;
        const size_t bytes = static_cast<size_t>(capacity) * sizeof(Mount);
        std::unique_ptr<Mount, decltype(&std::free)> records(static_cast<Mount*>(std::malloc(bytes)), std::free);
        if (!records) return -1;
#if defined(__NetBSD__)
        count = ::getvfsstat(records.get(), bytes, MNT_NOWAIT);
#else
        count = ::getfsstat(records.get(), static_cast<int>(bytes), MNT_NOWAIT);
#endif
        if (count < 0) return -1;
        if (count >= capacity) continue;
        for (int i = 0; i < count; ++i) onFound(context, records.get()[i].f_mntonname);
        return 0;
    }
#else
    (void)context;
    errno = ENOTSUP;
    return -1;
#endif
}

int32_t SystemNative_GetSpaceInfoForMountPoint(const char* name, MountSpace* info)
{
    if (!info || !name)
    {
        errno = EFAULT;
        return -1;
    }
#if defined(__linux__) || defined(__APPLE__) || defined(__FreeBSD__) || defined(__OpenBSD__) || defined(__DragonFly__)
    struct statfs stats{};
    int result = ::statfs(name, &stats);
#else
    struct statvfs stats{};
    int result = ::statvfs(name, &stats);
#endif
    if (result != 0)
    {
        *info = MountSpace{};
        return -1;
    }
    const uint64_t bytes = static_cast<uint64_t>(stats.f_bsize);
    info->available = bytes * static_cast<uint64_t>(stats.f_bavail);
    info->free = bytes * static_cast<uint64_t>(stats.f_bfree);
    info->total = bytes * static_cast<uint64_t>(stats.f_blocks);
    return 0;
}

char* SystemNative_RealPath(const char* path)
{
    if (!path)
    {
        errno = EFAULT;
        return nullptr;
    }
    return ::realpath(path, nullptr);
}

int32_t SystemNative_GetFileSystemTypeNameForMountPoint(const char* name, char* formatNameBuffer,
                                                       int32_t bufferLength, int64_t* formatType)
{
    if (!name || !formatNameBuffer || !formatType || bufferLength <= 0)
    {
        errno = EINVAL;
        return -1;
    }
    formatNameBuffer[0] = '\0';
    *formatType = -1;
#if defined(__linux__)
    struct statfs stats{};
    if (::statfs(name, &stats) != 0) return -1;
    *formatType = static_cast<int64_t>(stats.f_type);
    return 0;
#elif defined(__APPLE__) || defined(__FreeBSD__) || defined(__OpenBSD__) || defined(__DragonFly__) || defined(__NetBSD__)
#if defined(__NetBSD__)
    struct statvfs stats{};
    if (::statvfs(name, &stats) != 0) return -1;
#else
    struct statfs stats{};
    if (::statfs(name, &stats) != 0) return -1;
#endif
    const size_t len = std::strlen(stats.f_fstypename);
    if (len >= static_cast<size_t>(bufferLength))
    {
        const size_t cap = static_cast<size_t>(bufferLength) - 1;
        std::memcpy(formatNameBuffer, stats.f_fstypename, cap);
        formatNameBuffer[cap] = '\0';
        errno = ERANGE;
        return -1;
    }
    std::memcpy(formatNameBuffer, stats.f_fstypename, len + 1);
    return 0;
#else
    errno = ENOTSUP;
    return -1;
#endif
}

double SystemNative_GetCpuUtilization(ProcessCpuTimes* previous)
{
    struct rusage usage{};
    if (::getrusage(RUSAGE_SELF, &usage) < 0) return 0;
    ProcessCpuTimes now{SystemNative_GetTimestamp(), nanos(usage.ru_stime), nanos(usage.ru_utime)};
    double percent = 0;
    if (now.elapsed > previous->elapsed && now.kernel >= previous->kernel && now.user >= previous->user)
    {
        const uint64_t busy = now.kernel - previous->kernel + (now.user - previous->user);
        // Total process CPU can exceed 100% when multiple cores are busy.
        percent = static_cast<double>(busy) * 100.0 / static_cast<double>(now.elapsed - previous->elapsed);
    }
    *previous = now;
    return percent;
}

} // extern "C"
