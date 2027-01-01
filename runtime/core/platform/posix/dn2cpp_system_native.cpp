// dn2cpp_system_native.cpp — self-contained implementation of the .NET PAL
// (libSystem.Native) surface the transpiled real-BCL file-I/O code calls.
//
// The real CoreLib's System.IO stack (File/FileStream/RandomAccess/SafeFileHandle)
// bottoms out in `[DllImport("libSystem.Native")]` P/Invokes — thin POSIX wrappers
// that .NET ships as a native library next to the runtime. dn2cpp lowers those
// P/Invokes to direct native calls (Compilation.IsRuntimeProvidedPInvokeModule)
// and provides the SystemNative_* symbols here, so a transpiled binary stays
// self-contained instead of linking the dotnet install's libSystem.Native.
//
// The ABI (names, signatures, struct layouts, PAL constant values) mirrors the
// managed declarations in System.Private.CoreLib's Interop.Sys — the caller is
// the transpiled managed marshalling stub, so the managed side of the contract
// is authoritative. Values transcribed from the shipped .NET 11.0.0 metadata:
//   - FileStatus: sequential {i32,i32,u32,u32, i64…, u32,i32}
//   - OpenFlags: PAL-stable bits (O_CREAT=0x20, …) converted to host O_* here
//   - Error: PAL codes 0x1XXXX (E2BIG=0x10001, …); unknown → ENONSTANDARD
//   - Passwd: sequential {ptr,ptr,u32,u32,ptr,ptr,ptr} (48 bytes on LP64)
//   - Kill's signal: a host signal number, passed through untranslated
//   - SysConfName: PAL values (_SC_CLK_TCK=1, _SC_PAGESIZE=2) converted to host
//   - AccessMode: PAL values (F_OK=0, X_OK=1, W_OK=2, R_OK=4) equal the host's
//     on every platform built here — asserted at the site, passed through raw
// Only the members a reachable closure needs are implemented; a new gap shows
// up as a link error naming the missing SystemNative_* symbol (loud, not silent).
//
// The native authority for the pal_*.c / pal_*.m bodies the sections below
// reproduce is the source .NET 11.0.0 shipped from — dotnet/dotnet commit
// 297acf930fb0f5c07fd4e51d78e521b4ad2e5d1f, under
// src/runtime/src/native/libs/System.Native/ — not the dotnet/runtime tag of
// that version, whose pal_io.c and pal_process.c differ from what shipped.
//
// macOS / Linux / BSD. Not part of the wasm build — because the file-I/O surface this
// file implements has no meaning against MEMFS, NOT because that target makes no
// P/Invoke. Lowering one is target-neutral, so excluding this file excludes the
// definitions and leaves every caller: on a side module the result is a wasm IMPORT
// that throws only when first called. The symbols wasm still reaches are hand-added to
// platform/wasm/dn2cpp_system_native_wasm.cpp — adding one here adds it nowhere else.

#include "dn2cpp_core.h" // dn2cpp_gc_kernel_write_unsafe (the incremental-GC bounce)
#include "platform/dn2cpp_pal.h"
#include "platform/dn2cpp_unix_abi.h"
#include "platform/dn2cpp_unix_errno.h"
#include "dn2cpp_file_write_posix.h"
#if defined(__ANDROID__) && __ANDROID_API__ < 17
#include "dn2cpp_android_aligned.h"
#endif

#include <cerrno>
#include <climits> // IOV_MAX, INT_MAX
#include <csignal>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <dirent.h>
#include <fcntl.h>
#include <net/if.h>
#include <poll.h>
#include <pthread.h> // the LowLevelMonitor section (CoreLib's own mutex+condvar)
#include <sys/file.h>
#include "dn2cpp_posix_stat.h"
#include <sys/time.h>
#include <sys/types.h>
#include <sys/uio.h> // readv / writev
#include <sys/utsname.h>
#include <syslog.h>
#include <unistd.h>

#if defined(__ANDROID__)
#include <sys/system_properties.h>
#endif

// Native Linux/Bionic ILP32 retains a time32 libc ABI. Newer kernels expose
// time64 independently of libc; preserve old kernel fallbacks for ordinary
// timestamps without changing the Android application model.
#if defined(__BIONIC__) && !defined(__ANDROID__) && !defined(__LP64__)
#include <sys/syscall.h>
#include <sys/sysmacros.h>
#include <linux/stat.h>
#define DN2CPP_LINUX_BIONIC_TIME32 1
#endif

#if defined(__APPLE__)
#include <copyfile.h>
#include <crt_externs.h>
#include <objc/message.h> // objc_msgSend — the SearchPath section's Foundation sends
#include <objc/runtime.h> // objc_getClass / sel_registerName
#include <sys/attr.h>
#include <sys/mount.h>
#include <sys/param.h>
#include <sys/sysctl.h> // KERN_BOOTTIME — Darwin has no CLOCK_BOOTTIME

// The autorelease-pool ABI clang emits for @autoreleasepool. Stable exported
// libobjc surface since 10.7, but not declared in the public objc/ headers, so
// declared here (see the SearchPath section for why a pool is needed at all).
extern "C" void* objc_autoreleasePoolPush(void);
extern "C" void objc_autoreleasePoolPop(void* pool);
#else
#include <sys/sendfile.h>
#include <sys/statfs.h>
#include <sys/time.h>
#endif

#if defined(__linux__)
#include "dn2cpp_futex_linux.h"
#endif

// ================ kernel writes into a managed buffer ======================
//
// (C++ linkage: this block sits OUTSIDE the extern "C" wrapper below.)
//
// Boehm's incremental collector keeps the heap write-protected: it recovers its
// dirty bits from a fault handler. A USER-SPACE store into a protected page
// faults, the handler unprotects, the store retries — invisible. A *kernel* store
// does not reach that handler: read(2)/pread(2) whose destination is a managed
// byte[] returns EFAULT ("Bad address") instead of filling it.
//
// The Godot lane runs incremental by DEFAULT (dn2cpp_gc_set_incremental_default),
// so every FileStream.Read in a game hits this; the console lane is
// stop-the-world. Allocating the buffer atomically does not help either — bdwgc
// skips pointer-free blocks only when a page is exactly one heap block, and on
// 16 KB-page arm64 it protects the whole heap.
//
// So land the transfer in memory the collector never touches, then copy into the
// managed buffer with an ordinary store — which faults, is handled, and retries.
// dn2cpp_gc_kernel_write_unsafe answers 0 whenever protection is impossible
// (stop-the-world, a dirty-bit strategy that needs no mprotect, or a pointer off
// the GC heap), so nothing here costs anything outside the one configuration that
// needs it.
//
// ONLY syscalls the kernel writes THROUGH are wrapped. A kernel *read* out of a
// managed buffer — write, pwrite, pwritev, copyfile, utimens — is unaffected: the
// protected pages keep PROT_READ. Anything added later that fills a caller buffer
// (a socket recv, an ioctl) belongs on this list.
namespace
{
thread_local uint8_t* g_bounce = nullptr;
thread_local size_t g_bounce_cap = 0;

// Per-thread, grow-only, never freed (process-lifetime, like the runtime's other
// pools — and raw realloc rather than a container, so no thread_local destructor
// has to survive the runtime's _Exit-without-unwinding shutdown).
uint8_t* bounce_scratch(size_t n)
{
    if (g_bounce_cap < n)
    {
        auto* p = static_cast<uint8_t*>(std::realloc(g_bounce, n));
        if (p == nullptr)
            return nullptr;
        g_bounce = p;
        g_bounce_cap = n;
    }
    return g_bounce;
}

// Run one read-like syscall filling `buffer`, bouncing when the collector may
// have protected it. `io(dst, count)` performs a SINGLE syscall (including its own
// EINTR retry) and returns its result; the scratch is sized to the whole request
// rather than chunked, because read(2) is allowed to return short and FileStream
// and Console are written for that — a second syscall to top up a fixed-size
// scratch could block where .NET returns.
template <typename Io>
ssize_t bounced_read(void* buffer, size_t count, Io io)
{
    if (count == 0 || dn2cpp_gc_kernel_write_unsafe(buffer) == 0)
        return io(buffer, count);
    uint8_t* scratch = bounce_scratch(count);
    if (scratch == nullptr)
    {
        errno = ENOMEM; // loud: better than a silent short read
        return -1;
    }
    ssize_t n = io(scratch, count);
    if (n > 0)
        std::memcpy(buffer, scratch, (size_t)n);
    return n; // errno preserved on the n < 0 path
}
} // namespace

extern "C" {

// ============================ PAL error codes ==============================

int32_t SystemNative_ConvertErrorPlatformToPal(int32_t platformErrno)
{
    return dn2cpp_pal_error_from_platform(platformErrno);
}

int32_t SystemNative_ConvertErrorPalToPlatform(int32_t palError)
{
    return dn2cpp_pal_error_to_platform(palError);
}

int32_t SystemNative_GetErrNo(void)
{
    return errno;
}

void SystemNative_SetErrNo(int32_t error)
{
    errno = error;
}

// GetHostName(buffer, size) → 0 and fills the buffer with the machine's host
// name, or -1 on error. A thin gethostname(2) wrapper — the syscall the real
// System.Net.Dns.GetHostName's Interop.Sys.GetHostName bottoms out in; no
// network, just the local uname/hostname the kernel already holds. The managed
// caller supplies a 256-byte buffer and null-terminates the last byte itself.
int32_t SystemNative_GetHostName(uint8_t* name, int32_t nameLength)
{
    return gethostname(reinterpret_cast<char*>(name), static_cast<size_t>(nameLength));
}

// pal_networking.c SystemNative_InterfaceNameToIndex: IPAddress's named IPv6
// scope parser reaches this directly through InterfaceInfoPal. The native PAL
// accepts the '%' delimiter as part of the input too, although the managed
// caller normally strips it before transcoding the interface name to UTF-8.
uint32_t SystemNative_InterfaceNameToIndex(char* interfaceName)
{
    if (interfaceName == nullptr)
    {
        errno = EINVAL;
        return 0;
    }
    if (interfaceName[0] == '%')
        interfaceName++;
    return ::if_nametoindex(interfaceName);
}

// StrErrorR(platform errno, buffer, size) → the message (buffer, or a static
// string strerror_r chose not to copy). The managed caller treats a null return
// as "buffer too small" and retries with a larger one.
const char* SystemNative_StrErrorR(int32_t platformErrno, char* buffer, int32_t bufferSize)
{
    // Use the declaration in the target headers. Bionic exposes the XSI
    // signature before API 23 and the GNU variant only in GNU mode.
    struct Message
    {
        static const char* get(int status, char* text)
        {
            return status == 0 || status == ERANGE ? text : nullptr;
        }
        static const char* get(const char* text, char*) { return text; }
    };
    if (const char* message = Message::get(::strerror_r(platformErrno, buffer, (size_t)bufferSize), buffer))
        return message;
    std::snprintf(buffer, (size_t)bufferSize, "Unknown error %d", platformErrno);
    return buffer;
}

// ============================ memory =======================================

void* SystemNative_Malloc(uintptr_t size)
{
    return std::malloc(size == 0 ? 1 : size); // malloc(0) may return NULL; .NET expects a pointer
}

// Keep failures visible to the managed NativeMemory body. It normalizes
// zero-byte requests and translates null to OutOfMemoryException.
void* SystemNative_Calloc(uintptr_t count, uintptr_t size)
{
    return std::calloc(count, size);
}

void* SystemNative_Realloc(void* ptr, uintptr_t newSize)
{
    return std::realloc(ptr, newSize);
}

void SystemNative_Free(void* ptr)
{
    std::free(ptr);
}

// The aligned heap NativeMemory.AlignedAlloc's real body reaches from in-CoreLib
// callers (LowLevelThreadBlocker's cache-line-aligned state). The intercepted
// cross-assembly calls take dn2cpp_native_aligned_alloc instead, so both must stay
// on one heap with one release path: a block from either entry may be handed to the
// other's free. The managed caller has already made `alignment` a power of two no
// smaller than a pointer and `size` a multiple of it, and turns null into
// OutOfMemoryException.
void* SystemNative_AlignedAlloc(uintptr_t alignment, uintptr_t size)
{
#if defined(__ANDROID__) && __ANDROID_API__ < 17
    return dn2cpp_android_aligned_alloc(alignment, size);
#elif defined(__ANDROID__) || __cplusplus < 201703L
    void* result = nullptr; // aligned_alloc needs API 28
    return ::posix_memalign(&result, alignment, size) == 0 ? result : nullptr;
#else
    return std::aligned_alloc(alignment, size);
#endif
}

void SystemNative_AlignedFree(void* ptr)
{
    dn2cpp_native_aligned_free(ptr);
}

void* SystemNative_AlignedRealloc(void* ptr, uintptr_t alignment, uintptr_t newSize)
{
    void* fresh = SystemNative_AlignedAlloc(alignment, newSize);
    if (fresh != nullptr && ptr != nullptr)
    {
        const size_t oldSize = dn2cpp_pal_malloc_usable_size(ptr);
        std::memcpy(fresh, ptr, newSize < oldSize ? newSize : oldSize);
        SystemNative_AlignedFree(ptr);
    }
    return fresh;
}

// ============================ file descriptors =============================

intptr_t SystemNative_MksTemps(char* pathTemplate, int32_t suffixLength)
{
    int descriptor;
    do { descriptor = ::mkstemps(pathTemplate, suffixLength); } while (descriptor < 0 && errno == EINTR);
    return descriptor;
}

// Use the same PAL flags and controlling-terminal policy as directory-relative opens.
intptr_t SystemNative_OpenAt(intptr_t dir, const char* name, int32_t flags, int32_t mode);

intptr_t SystemNative_Open(const char* path, int32_t flags, int32_t mode)
{
    return SystemNative_OpenAt(AT_FDCWD, path, flags, mode);
}

int32_t SystemNative_Close(intptr_t fd)
{
    // No EINTR retry: POSIX leaves the fd state unspecified after EINTR and
    // retrying can close a recycled descriptor (the real PAL doesn't retry either).
    return ::close((int)fd);
}

// pal_io.c SystemNative_FcntlGetIsNonBlocking: how SafeFileHandle.IsAsync learns the
// mode of a descriptor it did not open itself. A null out-pointer answers the PAL's
// EFAULT code directly, like the real PAL.
int32_t SystemNative_FcntlGetIsNonBlocking(intptr_t fd, int32_t* isNonBlocking)
{
    if (isNonBlocking == nullptr)
        return SystemNative_ConvertErrorPlatformToPal(EFAULT);
    int flags = ::fcntl((int)fd, F_GETFL);
    if (flags == -1)
    {
        *isNonBlocking = 0;
        return -1;
    }
    *isNonBlocking = (flags & O_NONBLOCK) != 0 ? 1 : 0;
    return 0;
}

int32_t SystemNative_Read(intptr_t fd, void* buffer, int32_t bufferSize)
{
    if (bufferSize < 0)
        bufferSize = 0;
    return (int32_t)bounced_read(buffer, (size_t)bufferSize, [fd](void* dst, size_t cnt) {
        ssize_t n;
        while ((n = ::read((int)fd, dst, cnt)) < 0 && errno == EINTR)
        {
        }
        return n;
    });
}

int32_t SystemNative_Write(intptr_t fd, const void* buffer, int32_t bufferSize)
{
    ssize_t n;
#if defined(__linux__)
    // Redirected streams can outlive the child. Keep SIGPIPE local to this
    // transfer so PipeStream receives EPIPE and can update its managed state.
    do { n = dn2cpp_write_no_sigpipe((int)fd, buffer, (size_t)bufferSize); }
    while (n < 0 && errno == EINTR);
#else
    while ((n = ::write((int)fd, buffer, (size_t)bufferSize)) < 0 && errno == EINTR)
    {
    }
#endif
    return (int32_t)n;
}

// A transfer on an O_NONBLOCK descriptor answered EAGAIN: wait until the descriptor
// is ready for `events`. Returns 1 to retry the transfer, 0 when the peer hung up or
// failed with `events` not pending, and -1 with errno set when the wait itself failed.
static int dn2cpp_pal_wait_ready(int fd, short events)
{
    struct pollfd p = {fd, events, 0};
    int r;
    while ((r = ::poll(&p, 1, -1)) < 0 && errno == EINTR)
    {
    }
    if (r < 0)
        return -1;
    return (p.revents & (POLLHUP | POLLERR)) != 0 && (p.revents & events) == 0 ? 0 : 1;
}

// pal_io.c SystemNative_ReadFromNonblocking / SystemNative_WriteToNonblocking:
// RandomAccess's transfers for a SafeFileHandle over a non-blocking pipe or socket.
// The managed caller is synchronous, so a descriptor that is not ready is waited on
// rather than reported. A hang-up with nothing left to read is end of stream; one
// with the write still pending is EPIPE.
int32_t SystemNative_ReadFromNonblocking(intptr_t fd, void* buffer, int32_t bufferSize)
{
    for (;;)
    {
        int32_t n = SystemNative_Read(fd, buffer, bufferSize);
        if (n != -1 || (errno != EAGAIN && errno != EWOULDBLOCK))
            return n;
        int ready = dn2cpp_pal_wait_ready((int)fd, POLLIN);
        if (ready <= 0)
            return ready;
    }
}

int32_t SystemNative_WriteToNonblocking(intptr_t fd, const void* buffer, int32_t bufferSize)
{
    for (;;)
    {
        int32_t n = SystemNative_Write(fd, buffer, bufferSize);
        if (n != -1 || (errno != EAGAIN && errno != EWOULDBLOCK))
            return n;
        int ready = dn2cpp_pal_wait_ready((int)fd, POLLOUT);
        if (ready == 0)
            errno = EPIPE;
        if (ready <= 0)
            return -1;
    }
}

// pal_io.c SystemNative_SysLog: the sink DebugProvider.WriteToDebugger falls to
// once Debugger.IsLogging const-folds false, i.e. where Trace/Debug output goes on
// this lane — syslog, not stdout, exactly as under NativeAOT. `message` is the
// format ("%s") and `arg1` its argument; the PAL passes both through unchanged, and
// the managed SysLogPriority values are the host's LOG_* already.
void SystemNative_SysLog(int32_t priority, const char* message, const char* arg1)
{
#if defined(__clang__)
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wformat-nonliteral"
#endif
    ::syslog(priority, message, arg1);
#if defined(__clang__)
#pragma clang diagnostic pop
#endif
}

int32_t SystemNative_PRead(intptr_t fd, void* buffer, int32_t bufferSize, int64_t fileOffset)
{
    if (bufferSize < 0)
        bufferSize = 0;
    return (int32_t)bounced_read(buffer, (size_t)bufferSize, [fd, fileOffset](void* dst, size_t cnt) {
        ssize_t n;
        while ((n = ::pread((int)fd, dst, cnt, (off_t)fileOffset)) < 0 && errno == EINTR)
        {
        }
        return n;
    });
}

int32_t SystemNative_PWrite(intptr_t fd, const void* buffer, int32_t bufferSize, int64_t fileOffset)
{
    ssize_t n;
    while ((n = ::pwrite((int)fd, buffer, (size_t)bufferSize, (off_t)fileOffset)) < 0
           && errno == EINTR)
    {
    }
    return (int32_t)n;
}

// Emulate preadv/pwritev with one transfer per segment. RandomAccess expects
// the loop to stop on the first short read or write.
int64_t SystemNative_PReadV(intptr_t fd, void* vectors, int32_t vectorCount, int64_t fileOffset)
{
    auto* vs = static_cast<Dn2CppIOVector*>(vectors);
    int64_t total = 0;
    for (int32_t i = 0; i < vectorCount; i++)
    {
        // Per SEGMENT: each iovec base is its own managed buffer (the scatter list
        // comes from RandomAccess.ReadScatterAtOffset), so each is asked separately.
        int64_t at = fileOffset + total;
        ssize_t n = bounced_read(vs[i].base, (size_t)vs[i].count, [fd, at](void* dst, size_t cnt) {
            ssize_t r;
            while ((r = ::pread((int)fd, dst, cnt, (off_t)at)) < 0 && errno == EINTR)
            {
            }
            return r;
        });
        if (n < 0)
            return total > 0 ? total : (int64_t)n;
        total += (int64_t)n;
        if ((uintptr_t)n != vs[i].count)
            break; // short read: EOF or partial transfer — stop here
    }
    return total;
}

int64_t SystemNative_PWriteV(intptr_t fd, void* vectors, int32_t vectorCount, int64_t fileOffset)
{
    auto* vs = static_cast<Dn2CppIOVector*>(vectors);
    int64_t total = 0;
    for (int32_t i = 0; i < vectorCount; i++)
    {
        ssize_t n;
        while ((n = ::pwrite((int)fd, vs[i].base, (size_t)vs[i].count,
                             (off_t)(fileOffset + total))) < 0
               && errno == EINTR)
        {
        }
        if (n < 0)
            return total > 0 ? total : (int64_t)n;
        total += (int64_t)n;
        if ((uintptr_t)n != vs[i].count)
            break; // short write: partial transfer — stop here
    }
    return total;
}

// readv/writev take at most IOV_MAX segments, and Darwin rejects a combined length
// above INT_MAX. Transferring only the leading segments is a short transfer, which
// the managed callers already handle.
static int dn2cpp_pal_allowed_vector_count(const Dn2CppIOVector* vs, int32_t vectorCount)
{
#if defined(IOV_MAX)
    const int iovMax = IOV_MAX;
#else
    const int iovMax = 16; // the POSIX minimum
#endif
    int allowed = vectorCount < iovMax ? (int)vectorCount : iovMax;
#if defined(__APPLE__)
    size_t total = 0;
    for (int i = 0; i < allowed; i++)
    {
        total += vs[i].count;
        if (total > INT_MAX)
            return i;
    }
#else
    (void)vs;
#endif
    return allowed;
}

// One readv over the leading `count` segments. When the collector may have
// write-protected any of them (see bounced_read), the transfer lands in scratch as a
// single read of the combined length — the same bytes in the same order — and is
// copied out.
static ssize_t dn2cpp_pal_readv(int fd, Dn2CppIOVector* vs, int count)
{
    size_t total = 0;
    bool bounce = false;
    for (int i = 0; i < count; i++)
    {
        total += vs[i].count;
        bounce = bounce || (vs[i].count != 0 && dn2cpp_gc_kernel_write_unsafe(vs[i].base) != 0);
    }
    ssize_t n;
    if (!bounce)
    {
        while ((n = ::readv(fd, reinterpret_cast<struct iovec*>(vs), count)) < 0 && errno == EINTR)
        {
        }
        return n;
    }
    uint8_t* scratch = bounce_scratch(total);
    if (scratch == nullptr)
    {
        errno = ENOMEM;
        return -1;
    }
    while ((n = ::read(fd, scratch, total)) < 0 && errno == EINTR)
    {
    }
    size_t copied = 0;
    for (int i = 0; n > 0 && copied < (size_t)n; i++)
    {
        size_t take = (size_t)n - copied < vs[i].count ? (size_t)n - copied : vs[i].count;
        std::memcpy(vs[i].base, scratch + copied, take);
        copied += take;
    }
    return n;
}

// pal_io.c SystemNative_ReadV / SystemNative_WriteV: the scatter/gather transfers at
// the descriptor's own position, which RandomAccess takes for a handle that cannot
// seek. Each is ONE syscall, so a pipe hands back what it has instead of waiting to
// fill every segment, and a non-blocking descriptor is waited on like the
// single-buffer transfers above.
int64_t SystemNative_ReadV(intptr_t fd, void* vectors, int32_t vectorCount)
{
    auto* vs = static_cast<Dn2CppIOVector*>(vectors);
    int allowed = dn2cpp_pal_allowed_vector_count(vs, vectorCount);
    for (;;)
    {
        ssize_t n = dn2cpp_pal_readv((int)fd, vs, allowed);
        if (n != -1 || (errno != EAGAIN && errno != EWOULDBLOCK))
            return (int64_t)n;
        int ready = dn2cpp_pal_wait_ready((int)fd, POLLIN);
        if (ready <= 0)
            return ready;
    }
}

int64_t SystemNative_WriteV(intptr_t fd, void* vectors, int32_t vectorCount)
{
    auto* vs = static_cast<Dn2CppIOVector*>(vectors);
    int allowed = dn2cpp_pal_allowed_vector_count(vs, vectorCount);
    for (;;)
    {
        ssize_t n;
        while ((n = ::writev((int)fd, reinterpret_cast<struct iovec*>(vs), allowed)) < 0
               && errno == EINTR)
        {
        }
        if (n != -1 || (errno != EAGAIN && errno != EWOULDBLOCK))
            return (int64_t)n;
        int ready = dn2cpp_pal_wait_ready((int)fd, POLLOUT);
        if (ready == 0)
            errno = EPIPE;
        if (ready <= 0)
            return -1;
    }
}

// PAL SeekWhence values equal the host SEEK_SET/SEEK_CUR/SEEK_END (0/1/2).
int64_t SystemNative_LSeek(intptr_t fd, int64_t offset, int32_t whence)
{
    return (int64_t)::lseek((int)fd, (off_t)offset, whence);
}

int32_t SystemNative_FSync(intptr_t fd)
{
    int r;
    while ((r = ::fsync((int)fd)) < 0 && errno == EINTR)
    {
    }
    return r;
}

int32_t SystemNative_FTruncate(intptr_t fd, int64_t length)
{
    int r;
    while ((r = ::ftruncate((int)fd, (off_t)length)) < 0 && errno == EINTR)
    {
    }
    return r;
}

// PAL LockOperations values equal the host LOCK_SH/EX/NB/UN (1/2/4/8).
int32_t SystemNative_FLock(intptr_t fd, int32_t operation)
{
    int r;
    while ((r = ::flock((int)fd, operation)) < 0 && errno == EINTR)
    {
    }
    return r;
}

static int dn2cpp_fstatfs_retry(intptr_t fd, struct statfs* fs)
{
    int r;
    while ((r = ::fstatfs((int)fd, fs)) < 0 && errno == EINTR)
    {
    }
    return r;
}

#if defined(__linux__)
// .NET 10 makes the locking decision in managed code. TryGetFileSystemType
// expects the Linux filesystem magic on success and zero on failure.
uint32_t SystemNative_GetFileSystemType(intptr_t fd)
{
    struct statfs fs;
    return dn2cpp_fstatfs_retry(fd, &fs) == 0 ? (uint32_t)fs.f_type : 0;
}
#endif

// pal_io.c SystemNative_FileSystemSupportsLocking, for SafeFileHandle.CanLockTheFile.
// A shared lock under write access can silently drop writes on network file systems,
// so the BCL skips flock on the ones it names: NFS, CIFS, SMB and SMB2 (on macOS the
// type names "nfs", "cifs", "smb" and "smb2"; an "smbfs" mount still locks). An
// exclusive lock or a read-only open is always taken. A failed query answers
// "unsupported", like the real PAL.
uint32_t SystemNative_FileSystemSupportsLocking(intptr_t fd, int32_t lockOperation, int32_t accessWrite)
{
    if (lockOperation == LOCK_EX || accessWrite == 0)
        return 1;
    struct statfs fs;
    if (dn2cpp_fstatfs_retry(fd, &fs) != 0)
        return 0;
#if defined(__APPLE__)
    const char* type = fs.f_fstypename;
    return std::strcmp(type, "nfs") != 0 && std::strcmp(type, "cifs") != 0
        && std::strcmp(type, "smb") != 0 && std::strcmp(type, "smb2") != 0;
#else
    switch ((uint32_t)fs.f_type)
    {
        case 0x6969:     // NFS_SUPER_MAGIC
        case 0xFF534D42: // CIFS_SUPER_MAGIC
        case 0x517B:     // SMB_SUPER_MAGIC
        case 0xFE534D42: // SMB2_SUPER_MAGIC
            return 0;
        default:
            return 1;
    }
#endif
}

#if defined(__ANDROID__) && __ANDROID_API__ < 21
// Android ILP32 uses little-endian pairs. Explicit words avoid the extra
// alignment hole a variadic 64-bit argument can introduce after the syscall id.
struct Dn2CppOffsetWords
{
    uint32_t low, high;
    explicit Dn2CppOffsetWords(int64_t value)
        : low(static_cast<uint32_t>(value)), high(static_cast<uint32_t>(static_cast<uint64_t>(value) >> 32)) {}
};
#endif

// Advisory readahead hint; macOS has no posix_fadvise, and the managed caller
// only debug-asserts success, so "unsupported" reports clean success like the
// real PAL. Returns the error number directly (posix_fadvise convention).
int32_t SystemNative_PosixFAdvise(intptr_t fd, int64_t offset, int64_t length, int32_t advice)
{
#if defined(__APPLE__)
    (void)fd; (void)offset; (void)length; (void)advice;
    return 0;
#elif defined(__ANDROID__) && __ANDROID_API__ < 21
    // posix_fadvise returns errno directly without changing the caller's errno.
#if defined(SYS_arm_fadvise64_64) || defined(SYS_fadvise64_64)
    const Dn2CppOffsetWords off(offset), len(length);
    const int saved = errno;
    long r;
    do
    {
#if defined(SYS_arm_fadvise64_64)
        r = ::syscall(SYS_arm_fadvise64_64, static_cast<int>(fd), advice, off.low, off.high, len.low, len.high);
#else
        r = ::syscall(SYS_fadvise64_64, static_cast<int>(fd), off.low, off.high, len.low, len.high, advice);
#endif
    } while (r == -1 && errno == EINTR);
    const int result = r == 0 ? 0 : errno;
    errno = saved;
    return result;
#else
    // MIPS O32 needs seven argument words, but Bionic's syscall forwards six.
    (void)fd; (void)offset; (void)length; (void)advice;
    return ENOTSUP;
#endif
#else
    int r;
    while ((r = ::posix_fadvise((int)fd, (off_t)offset, (off_t)length, advice)) == EINTR)
    {
    }
    return r;
#endif
}

// Preallocation for FileStream(preallocationSize:) / FileStreamOptions.PreallocationSize.
// Best-effort: the managed caller only surfaces ENOSPC/EFBIG and ignores any other failure.
//
// **Preallocation reserves BLOCKS. It must not change the file's LENGTH.** A FileStream
// created with a 64 KB preallocation hint has Length 0 until something writes to it. An
// arm that extends the size instead makes the file read back as zeros nobody wrote, which
// every length-driven reader (a copy loop, a CopyTo, a ReadAllBytes) then sees.
//
//   - macOS: F_PREALLOCATE with F_PEOFPOSMODE allocates past the physical end of file and
//     leaves st_size alone. No ftruncate may follow it.
//   - Linux: posix_fallocate is specified to grow the file to offset+len, so it cannot
//     serve a size-preserving hint. fallocate() with FALLOC_FL_KEEP_SIZE reserves without
//     growing, and is what the real .NET PAL uses.
//   - Anywhere else: no size-preserving primitive, so do nothing and report success. A
//     hint that is not honored is a hint; a hint that corrupts the length is a bug.
int32_t SystemNative_FAllocate(intptr_t fd, int64_t offset, int64_t length)
{
#if defined(__APPLE__)
    fstore_t store = {};
    store.fst_flags = F_ALLOCATECONTIG;
    store.fst_posmode = F_PEOFPOSMODE;
    store.fst_offset = (off_t)offset;
    store.fst_length = (off_t)length;
    int r = ::fcntl((int)fd, F_PREALLOCATE, &store);
    if (r == -1)
    {
        // Contiguous space was not available: retry allowing a fragmented allocation.
        store.fst_flags = F_ALLOCATEALL;
        r = ::fcntl((int)fd, F_PREALLOCATE, &store);
    }
    return r;
#elif defined(__linux__) && defined(FALLOC_FL_KEEP_SIZE)
    int r;
#if defined(__ANDROID__) && __ANDROID_API__ < 21
    const Dn2CppOffsetWords off(offset), len(length);
    while ((r = static_cast<int>(::syscall(SYS_fallocate, static_cast<int>(fd), FALLOC_FL_KEEP_SIZE,
                                          off.low, off.high, len.low, len.high))) < 0
#else
    while ((r = ::fallocate((int)fd, FALLOC_FL_KEEP_SIZE, (off_t)offset, (off_t)length)) < 0
#endif
           && errno == EINTR)
    {
    }
    return r;
#else
    (void)fd;
    (void)offset;
    (void)length;
    return 0;
#endif
}

// ============================ stat =========================================

// Managed Interop.Sys.FileStatus, sequential layout.
// Mode is the RAW st_mode — the managed FileTypes constants
// (S_IFMT/S_IFREG/…) match the POSIX octal values.
struct Dn2CppPalFileStatus
{
    int32_t Flags; // 1 = HasBirthTime
    int32_t Mode;
    uint32_t Uid;
    uint32_t Gid;
    int64_t Size;
    int64_t ATime;
    int64_t ATimeNsec;
    int64_t MTime;
    int64_t MTimeNsec;
    int64_t CTime;
    int64_t CTimeNsec;
    int64_t BirthTime;
    int64_t BirthTimeNsec;
    int64_t Dev;
    int64_t RDev;
    int64_t Ino;
    uint32_t UserFlags; // 0x8000 = hidden (macOS UF_HIDDEN)
    int32_t HardLinkCount;
};
static_assert(offsetof(Dn2CppPalFileStatus, HardLinkCount) == 116, "HardLinkCount at 116");
static_assert(sizeof(Dn2CppPalFileStatus) == 120, "managed FileStatus is 120 bytes");

static void dn2cpp_pal_fill_status(const struct stat& st, Dn2CppPalFileStatus* out)
{
    out->Mode = (int32_t)st.st_mode;
    out->Uid = st.st_uid;
    out->Gid = st.st_gid;
    out->Size = (int64_t)st.st_size;
    out->Dev = (int64_t)st.st_dev;
    out->RDev = (int64_t)st.st_rdev;
    out->Ino = (int64_t)st.st_ino;
    out->HardLinkCount = (int32_t)st.st_nlink;
#if defined(__APPLE__)
    out->ATime = st.st_atimespec.tv_sec;
    out->ATimeNsec = st.st_atimespec.tv_nsec;
    out->MTime = st.st_mtimespec.tv_sec;
    out->MTimeNsec = st.st_mtimespec.tv_nsec;
    out->CTime = st.st_ctimespec.tv_sec;
    out->CTimeNsec = st.st_ctimespec.tv_nsec;
    out->BirthTime = st.st_birthtimespec.tv_sec;
    out->BirthTimeNsec = st.st_birthtimespec.tv_nsec;
    out->Flags = 1; // HasBirthTime
    out->UserFlags = ((st.st_flags & UF_HIDDEN) == UF_HIDDEN) ? 0x8000u : 0u;
#else
    out->ATime = st.st_atim.tv_sec;
    out->ATimeNsec = st.st_atim.tv_nsec;
    out->MTime = st.st_mtim.tv_sec;
    out->MTimeNsec = st.st_mtim.tv_nsec;
    out->CTime = st.st_ctim.tv_sec;
    out->CTimeNsec = st.st_ctim.tv_nsec;
    out->BirthTime = 0;
    out->BirthTimeNsec = 0;
    out->Flags = 0;
    out->UserFlags = 0;
#endif
}

#if defined(DN2CPP_LINUX_BIONIC_TIME32) && defined(SYS_statx)
// Returns -2 exclusively when statx is unavailable, so the caller can use
// the original Bionic stat ABI. Never turn real filesystem errors into success.
static int dn2cpp_bionic_statx(int dirfd, const char* path, int flags, Dn2CppPalFileStatus* out)
{
    struct statx st = {};
    int r;
    do { r = static_cast<int>(::syscall(SYS_statx, dirfd, path, flags, STATX_BASIC_STATS, &st)); }
    while (r < 0 && errno == EINTR);
    if (r < 0) return errno == ENOSYS ? -2 : -1;
    if ((st.stx_mask & STATX_BASIC_STATS) != STATX_BASIC_STATS) return -2;
    out->Mode = st.stx_mode;
    out->Uid = st.stx_uid;
    out->Gid = st.stx_gid;
    out->Size = static_cast<int64_t>(st.stx_size);
    out->Dev = static_cast<int64_t>(makedev(st.stx_dev_major, st.stx_dev_minor));
    out->RDev = static_cast<int64_t>(makedev(st.stx_rdev_major, st.stx_rdev_minor));
    out->Ino = static_cast<int64_t>(st.stx_ino);
    out->HardLinkCount = static_cast<int32_t>(st.stx_nlink);
    out->ATime = st.stx_atime.tv_sec;
    out->ATimeNsec = st.stx_atime.tv_nsec;
    out->MTime = st.stx_mtime.tv_sec;
    out->MTimeNsec = st.stx_mtime.tv_nsec;
    out->CTime = st.stx_ctime.tv_sec;
    out->CTimeNsec = st.stx_ctime.tv_nsec;
    out->BirthTime = out->BirthTimeNsec = 0;
    out->Flags = out->UserFlags = 0;
    return 0;
}
#endif

int32_t SystemNative_Stat(const char* path, Dn2CppPalFileStatus* output)
{
#if defined(DN2CPP_LINUX_BIONIC_TIME32) && defined(SYS_statx)
    const int modern = dn2cpp_bionic_statx(AT_FDCWD, path, 0, output);
    if (modern != -2) return modern;
#endif
    struct stat st;
    int r;
    while ((r = dn2cpp_posix::stat(path, &st)) < 0 && errno == EINTR)
    {
    }
    if (r == 0)
        dn2cpp_pal_fill_status(st, output);
    return r;
}

int32_t SystemNative_LStat(const char* path, Dn2CppPalFileStatus* output)
{
#if defined(DN2CPP_LINUX_BIONIC_TIME32) && defined(SYS_statx)
    const int modern = dn2cpp_bionic_statx(AT_FDCWD, path, AT_SYMLINK_NOFOLLOW, output);
    if (modern != -2) return modern;
#endif
    struct stat st;
    int r;
    while ((r = dn2cpp_posix::lstat(path, &st)) < 0 && errno == EINTR)
    {
    }
    if (r == 0)
        dn2cpp_pal_fill_status(st, output);
    return r;
}

int32_t SystemNative_FStat(intptr_t fd, Dn2CppPalFileStatus* output)
{
#if defined(DN2CPP_LINUX_BIONIC_TIME32) && defined(SYS_statx)
    const int modern = dn2cpp_bionic_statx(static_cast<int>(fd), "", AT_EMPTY_PATH, output);
    if (modern != -2) return modern;
#endif
    struct stat st;
    int r;
    while ((r = dn2cpp_posix::fstat((int)fd, &st)) < 0 && errno == EINTR)
    {
    }
    if (r == 0)
        dn2cpp_pal_fill_status(st, output);
    return r;
}

// ============================ paths / links ================================

int32_t SystemNative_Unlink(const char* path)
{
    int r;
    while ((r = ::unlink(path)) < 0 && errno == EINTR)
    {
    }
    return r;
}

int32_t SystemNative_Rename(const char* oldPath, const char* newPath)
{
    return ::rename(oldPath, newPath);
}

int32_t SystemNative_Link(const char* source, const char* linkTarget)
{
    int r;
    while ((r = ::link(source, linkTarget)) < 0 && errno == EINTR)
    {
    }
    return r;
}

int32_t SystemNative_SymLink(const char* target, const char* linkPath)
{
    // A relative target is interpreted from the link's containing directory
    // when followed. It need not exist when the link is created.
    int result;
    do { result = ::symlink(target, linkPath); } while (result < 0 && errno == EINTR);
    return result;
}

// pal_io.c SystemNative_ReadLink: readlink(2) into `buffer`, returning the byte
// count written (readlink does NOT NUL-terminate — the managed side length-slices
// it) or -1 with errno set. `buffer` is a managed byte[] the collector may have
// protected, so it goes through bounced_read like the other read-like fills.
// Reached by TimeZoneInfo's local-zone discovery (resolving the /etc/localtime
// symlink) and by System.IO symlink APIs.
int32_t SystemNative_ReadLink(const char* path, char* buffer, int32_t bufferSize)
{
    ssize_t count = bounced_read(buffer, (size_t)bufferSize,
        [path](void* dst, size_t n) -> ssize_t { return ::readlink(path, static_cast<char*>(dst), n); });
    return (int32_t)count;
}

char* SystemNative_GetCwd(char* buffer, int32_t bufferSize)
{
    // The BCL's ≤255-char fast path passes a stackalloc buffer (safe); the fallback
    // rents a pooled managed byte[], which the collector may have protected.
    if (buffer != nullptr && bufferSize > 0 && dn2cpp_gc_kernel_write_unsafe(buffer) != 0)
    {
        uint8_t* scratch = bounce_scratch((size_t)bufferSize);
        if (scratch == nullptr)
        {
            errno = ENOMEM;
            return nullptr;
        }
        char* r = ::getcwd(reinterpret_cast<char*>(scratch), (size_t)bufferSize);
        if (r == nullptr)
            return nullptr; // errno set by getcwd (ERANGE: caller grows and retries)
        std::memcpy(buffer, scratch, std::strlen(r) + 1);
        return buffer; // the CALLER's buffer, never the scratch
    }
    return ::getcwd(buffer, (size_t)bufferSize);
}

// pal_io.c SystemNative_Access: access(2), 0 if the requested access is
// permitted, -1 with errno set otherwise. The managed AccessMode
// (Interop.Access.cs — in the shipped .NET 11.0.0 metadata: F_OK=0,
// X_OK=1, W_OK=2, R_OK=4) equals the POSIX values on every platform this file
// builds for, so the mode passes through raw; pal_io.c asserts that identity
// rather than translating, reproduced below. SetLastError=true on the managed
// declaration is the LibraryImport-generated managed bracket around a raw
// SetLastError=false extern (same mechanism as at SystemNative_Kill), so errno
// must simply still be live on return — access(2) leaves it so. Reach path:
// Environment.GetFolderPath / SystemDirectory — GetFolderPathCore verifies the
// provider's answer with Access(path, R_OK) unless the caller passed
// SpecialFolderOption.DoNotVerify.
int32_t SystemNative_Access(const char* path, int32_t mode)
{
    static_assert(F_OK == 0, "PAL F_OK must equal the host value");
    static_assert(X_OK == 1, "PAL X_OK must equal the host value");
    static_assert(W_OK == 2, "PAL W_OK must equal the host value");
    static_assert(R_OK == 4, "PAL R_OK must equal the host value");
    return ::access(path, mode);
}

// ============================ directories ==================================
// Function-for-function reproduction of pal_io.c / pal_time.c — the same
// style as dn2cpp_zlib_native.cpp reproducing pal_zlib.c.

// Managed NodeType values match BSD/Linux d_type. The managed enumerator
// copies the name out of the dirent before the next ReadDir.
static void dn2cpp_pal_convert_dirent(const struct dirent* entry, Dn2CppPalDirectoryEntry* outputEntry)
{
    outputEntry->Name = entry->d_name;
#if defined(DT_UNKNOWN)
    outputEntry->InodeType = (int32_t)entry->d_type;
#else
    // No d_type on this platform: report unknown, managed code stats the entry.
    outputEntry->InodeType = 0; // PAL_DT_UNKNOWN
#endif
#if defined(__APPLE__) || defined(__FreeBSD__) || defined(__NetBSD__) || defined(__OpenBSD__)
    // HAVE_DIRENT_NAME_LEN platforms expose the name length directly.
    outputEntry->NameLength = (int32_t)entry->d_namlen;
#else
    outputEntry->NameLength = -1; // sentinel: managed side walks to the first NUL
#endif
}

DIR* SystemNative_OpenDir(const char* path)
{
    DIR* result;
    // EINTR isn't documented, happens in practice on macOS (pal_io.c).
    while ((result = ::opendir(path)) == nullptr && errno == EINTR)
    {
    }
    return result;
}

// 0 = entry produced, -1 = end-of-stream, positive errno = failure. The caller
// must not call readdir/closedir on the same DIR until the entry is consumed;
// concurrent readdir on *different* DIRs is assumed safe (pal_io.c contract).
int32_t SystemNative_ReadDir(DIR* dir, Dn2CppPalDirectoryEntry* outputEntry)
{
    errno = 0;
    struct dirent* entry = ::readdir(dir);
    if (entry == nullptr)
    {
        std::memset(outputEntry, 0, sizeof(*outputEntry)); // managed out param must be initialized
        return errno != 0 ? errno : -1; // kernel-set errno -> failure; else end-of-stream
    }
    dn2cpp_pal_convert_dirent(entry, outputEntry);
    return 0;
}

int32_t SystemNative_CloseDir(DIR* dir)
{
    int32_t result = ::closedir(dir);
    // EINTR isn't documented, happens in practice on macOS (pal_io.c).
    if (result < 0 && errno == EINTR)
        result = 0;
    return result;
}

int32_t SystemNative_MkDir(const char* path, int32_t mode)
{
    int32_t result;
    while ((result = ::mkdir(path, (mode_t)mode)) < 0 && errno == EINTR)
    {
    }
    return result;
}

int32_t SystemNative_RmDir(const char* path)
{
    int32_t result;
    while ((result = ::rmdir(path)) < 0 && errno == EINTR)
    {
    }
    return result;
}

int32_t SystemNative_ChMod(const char* path, int32_t mode)
{
    int32_t result;
    while ((result = ::chmod(path, (mode_t)mode)) < 0 && errno == EINTR)
    {
    }
    return result;
}

int32_t SystemNative_FChMod(intptr_t fd, int32_t mode)
{
    int32_t result;
    while ((result = ::fchmod((int)fd, (mode_t)mode)) < 0 && errno == EINTR)
    {
    }
    return result;
}

static bool convert_file_times(const Dn2CppPalTimeSpec* times, struct timespec* native)
{
    for (int i = 0; i < 2; ++i)
    {
        int64_t seconds = times[i].tv_sec;
        const int64_t nanos = times[i].tv_nsec;
#if (defined(__ANDROID__) || defined(__BIONIC__)) && !defined(__LP64__)
        // Bionic's file APIs still take time32. Never wrap an out-of-range
        // timestamp into a different year. POSIX ignores seconds for these flags.
        if (nanos == UTIME_NOW || nanos == UTIME_OMIT)
            seconds = 0;
        else if (nanos < 0 || nanos >= 1000000000)
        {
            errno = EINVAL;
            return false;
        }
        else if (seconds < INT32_MIN || seconds > INT32_MAX)
        {
            errno = EOVERFLOW;
            return false;
        }
#endif
        native[i].tv_sec = static_cast<time_t>(seconds);
        native[i].tv_nsec = static_cast<long>(nanos);
    }
    return true;
}

#if defined(DN2CPP_LINUX_BIONIC_TIME32) && defined(SYS_utimensat_time64)
static int dn2cpp_bionic_utimens64(int dirfd, const char* path, const Dn2CppPalTimeSpec* times, int flags)
{
    // The kernel __kernel_timespec has two 64-bit fields, identical to the
    // managed PAL representation. Copy to the stack before calling the kernel.
    const Dn2CppPalTimeSpec native[2] = { times[0], times[1] };
    int r;
    do { r = static_cast<int>(::syscall(SYS_utimensat_time64, dirfd, path, native, flags)); }
    while (r < 0 && errno == EINTR);
    return r < 0 && errno == ENOSYS ? -2 : r;
}
#endif

// pal_time.c SystemNative_UTimensat (HAVE_UTIMENSAT arm — macOS >= 10.13 and
// Linux both have utimensat; the lutimes/utimes fallback is not needed here).
int32_t SystemNative_UTimensat(const char* path, Dn2CppPalTimeSpec* times)
{
#if defined(DN2CPP_LINUX_BIONIC_TIME32) && defined(SYS_utimensat_time64)
    const int modern = dn2cpp_bionic_utimens64(AT_FDCWD, path, times, AT_SYMLINK_NOFOLLOW);
    if (modern != -2) return modern;
#endif
    struct timespec updatedTimes[2];
    if (!convert_file_times(times, updatedTimes)) return -1;
    int32_t result;
#if defined(__ANDROID__) && defined(__arm__) && __ANDROID_API__ < 19
    // Legacy ARM Bionic advertises utimensat but lacks it in static libc.
    while ((result = static_cast<int>(::syscall(SYS_utimensat, AT_FDCWD, path, updatedTimes, AT_SYMLINK_NOFOLLOW))) < 0
#else
    while ((result = ::utimensat(AT_FDCWD, path, updatedTimes, AT_SYMLINK_NOFOLLOW)) < 0
#endif
           && errno == EINTR)
    {
    }
    return result;
}

// pal_io.c SystemNative_CanGetHiddenFlag / SystemNative_LChflagsCanSetHiddenFlag:
// whether the platform models a per-file hidden flag (macOS/BSD st_flags
// UF_HIDDEN; Linux has none). FileStatus caches LChflagsCanSetHiddenFlag in
// Interop.Sys's cctor and FileSystemEntry.get_IsHidden reads CanGetHiddenFlag.
int32_t SystemNative_CanGetHiddenFlag(void)
{
#if defined(__APPLE__) && defined(UF_HIDDEN)
    return 1;
#else
    return 0;
#endif
}

int32_t SystemNative_LChflagsCanSetHiddenFlag(void)
{
#if defined(__APPLE__) && defined(UF_HIDDEN)
    return SystemNative_CanGetHiddenFlag();
#else
    return 0;
#endif
}

// pal_io.c SystemNative_LChflags / SystemNative_FChflags: the SETTERS behind the flag the
// two predicates above advertise. FileSystem.SetAttributes on Unix routes
// FileAttributes.Hidden through them (and only them — no other attribute reaches BSD
// st_flags), by path for a name and by descriptor for an open handle.
//
// Both must exist whenever the predicates advertise the capability: a claim without an
// implementation fails at C++ LINK time on an undefined BCL P/Invoke symbol, and only for
// a program that actually SETS an attribute.
//
// A platform with no chflags (Linux) reports 0 from both predicates, so the BCL never calls
// these — but they must still LINK, because the P/Invoke declaration is reached whether or
// not the branch guarding it is taken. ENOTSUP is the honest answer there.
int32_t SystemNative_LChflags(const char* path, uint32_t flags)
{
#if defined(__APPLE__) && defined(UF_HIDDEN)
    int32_t result;
    while ((result = ::lchflags(path, flags)) < 0 && errno == EINTR)
    {
    }
    return result;
#else
    (void)path;
    (void)flags;
    errno = ENOTSUP;
    return -1;
#endif
}

int32_t SystemNative_FChflags(intptr_t fd, uint32_t flags)
{
#if defined(__APPLE__) && defined(UF_HIDDEN)
    int32_t result;
    while ((result = ::fchflags((int)fd, flags)) < 0 && errno == EINTR)
    {
    }
    return result;
#else
    (void)fd;
    (void)flags;
    errno = ENOTSUP;
    return -1;
#endif
}

// pal_uid.c SystemNative_GetEUid / GetEGid / GetGroups: effective uid/gid and
// the supplementary group list — FileStatus's read-only/access checks
// (HasReadOnlyFlag -> IsMemberOfGroup) reach them on the enumeration path.
uint32_t SystemNative_GetEUid(void)
{
    return ::geteuid();
}

uint32_t SystemNative_GetEGid(void)
{
    return ::getegid();
}

int32_t SystemNative_GetGroups(int32_t ngroups, uint32_t* groups)
{
    // ngroups == 0 is the count query (groups is ignored, and may be null).
    if (ngroups > 0 && dn2cpp_gc_kernel_write_unsafe(groups) != 0)
    {
        size_t bytes = (size_t)ngroups * sizeof(gid_t);
        uint8_t* scratch = bounce_scratch(bytes);
        if (scratch == nullptr)
        {
            errno = ENOMEM;
            return -1;
        }
        int32_t n = ::getgroups(ngroups, reinterpret_cast<gid_t*>(scratch));
        if (n > 0)
            std::memcpy(groups, scratch, (size_t)n * sizeof(gid_t));
        return n;
    }
    return ::getgroups(ngroups, (gid_t*)groups);
}

static int dn2cpp_futimens(int fd, const struct timespec* times)
{
#if defined(__ANDROID__) && __ANDROID_API__ < 19
    // The Linux futimens ABI is utimensat with a null pathname.
    return static_cast<int>(::syscall(SYS_utimensat, fd, nullptr, times, 0));
#else
    return ::futimens(fd, times);
#endif
}

// pal_time.c SystemNative_FUTimens (HAVE_FUTIMENS arm).
int32_t SystemNative_FUTimens(intptr_t fd, Dn2CppPalTimeSpec* times)
{
#if defined(DN2CPP_LINUX_BIONIC_TIME32) && defined(SYS_utimensat_time64)
    const int modern = dn2cpp_bionic_utimens64(static_cast<int>(fd), nullptr, times, 0);
    if (modern != -2) return modern;
#endif
    struct timespec updatedTimes[2];
    if (!convert_file_times(times, updatedTimes)) return -1;
    int32_t result;
    while ((result = dn2cpp_futimens((int)fd, updatedTimes)) < 0 && errno == EINTR)
    {
    }
    return result;
}

// ======================= Darwin setattrlist bridge =========================

// Direct libc binding would misalign the attribute bitmap. Repack the
// managed fields for FileStatus.SetCreationTimeCore on Darwin.
extern "C" int32_t dn2cpp_setattrlist(
    const char* path, Dn2CppLibcAttrList* attrList, void* attrBuf,
    intptr_t attrBufSize, unsigned long options)
{
#if defined(__APPLE__)
    struct attrlist al;
    std::memset(&al, 0, sizeof(al));
    al.bitmapcount = (u_short)attrList->bitmapCount;
    al.reserved = (u_int16_t)attrList->reserved;
    al.commonattr = attrList->commonAttr;
    al.volattr = attrList->volAttr;
    al.dirattr = attrList->dirAttr;
    al.fileattr = attrList->fileAttr;
    al.forkattr = attrList->forkAttr;
    return ::setattrlist(path, &al, attrBuf, (size_t)attrBufSize, (unsigned int)options);
#else
    // The managed callers are Darwin-only; keep the symbol linkable elsewhere.
    (void)path; (void)attrList; (void)attrBuf; (void)attrBufSize; (void)options;
    errno = ENOTSUP;
    return -1;
#endif
}

extern "C" int32_t dn2cpp_fsetattrlist(
    int32_t fd, Dn2CppLibcAttrList* attrList, void* attrBuf,
    intptr_t attrBufSize, unsigned long options)
{
#if defined(__APPLE__)
    struct attrlist al;
    std::memset(&al, 0, sizeof(al));
    al.bitmapcount = (u_short)attrList->bitmapCount;
    al.reserved = (u_int16_t)attrList->reserved;
    al.commonattr = attrList->commonAttr;
    al.volattr = attrList->volAttr;
    al.dirattr = attrList->dirAttr;
    al.fileattr = attrList->fileAttr;
    al.forkattr = attrList->forkAttr;
    return ::fsetattrlist(fd, &al, attrBuf, (size_t)attrBufSize, (unsigned int)options);
#else
    (void)fd; (void)attrList; (void)attrBuf; (void)attrBufSize; (void)options;
    errno = ENOTSUP;
    return -1;
#endif
}

// ============================ file copy ====================================

// Copies data + metadata (mode, times) from one open fd to another, like the
// real PAL: fcopyfile on macOS; a read/write loop + fchmod/futimens elsewhere.
int32_t SystemNative_CopyFile(intptr_t sourceFd, intptr_t destinationFd, int64_t sourceLength)
{
#if defined(__APPLE__)
    (void)sourceLength;
    int r;
    while ((r = ::fcopyfile((int)sourceFd, (int)destinationFd, nullptr, COPYFILE_ALL)) < 0
           && errno == EINTR)
    {
    }
    return r;
#else
    int inFd = (int)sourceFd, outFd = (int)destinationFd;
    struct stat st;
    if (dn2cpp_posix::fstat(inFd, &st) != 0)
        return -1;
    int64_t remaining = sourceLength;
    while (remaining > 0)
    {
        size_t chunk = remaining > (1 << 20) ? (size_t)(1 << 20) : (size_t)remaining;
#if defined(__ANDROID__) && __ANDROID_API__ < 21
        ssize_t sent = ::syscall(SYS_sendfile64, outFd, inFd, nullptr, chunk);
#else
        ssize_t sent = ::sendfile(outFd, inFd, nullptr, chunk);
#endif
        if (sent < 0)
        {
            if (errno == EINTR)
                continue;
            return -1;
        }
        if (sent == 0)
            break;
        remaining -= sent;
    }
    if (::fchmod(outFd, st.st_mode & 07777) != 0)
        return -1;
    struct timespec times[2] = { st.st_atim, st.st_mtim };
    (void)dn2cpp_futimens(outFd, times); // best-effort, like the PAL
    return 0;
#endif
}

// pal_time.c SystemNative_GetTimestamp / SystemNative_GetTimestampResolution:
// monotonic timestamp used by Stopwatch on Unix. Interop.Sys.GetTimestamp is
// called from Stopwatch.GetTimestamp; the wasm twin of that one lives in
// platform/wasm/dn2cpp_system_native_wasm.cpp. The nanosecond timestamp scale
// matches this CoreLib's constant Stopwatch.Frequency of 1_000_000_000.
//
// The resolution entry point has no emitted caller on the CoreLib flavours built
// here — Stopwatch.Frequency is a constant, and no transpile in this tree names
// the symbol. It stays because an older or differently-flavoured CoreLib may
// still call it and this file is the whole POSIX surface; the wasm file, which
// carries only what its target reaches, deliberately omits it.
uint64_t SystemNative_GetTimestamp(void)
{
    struct timespec ts;
    if (::clock_gettime(CLOCK_MONOTONIC, &ts) != 0)
        return 0;
    return (uint64_t)ts.tv_sec * 1000000000ULL + (uint64_t)ts.tv_nsec;
}

uint64_t SystemNative_GetTimestampResolution(void)
{
    return 1000000000ULL;
}

// pal_time.c SystemNative_GetLowResolutionTimestamp. A user assembly's
// Environment.TickCount64 MemberReference resolves to the real CoreLib getter
// and reaches this call. In-CoreLib MethodDefinition calls can take the
// dn2cpp_tickcount64 intrinsic instead.
int64_t SystemNative_GetLowResolutionTimestamp(void)
{
    struct timespec ts;
    if (::clock_gettime(CLOCK_MONOTONIC, &ts) != 0)
        return 0;
    return (int64_t)ts.tv_sec * 1000 + (int64_t)(ts.tv_nsec / 1000000);
}

// pal_random.c SystemNative_GetCryptographicallySecureRandomBytes: the entropy
// source behind Guid.NewGuid / RandomNumberGenerator on Unix. Returns 0 on
// success, -1 on failure — the managed forwarder
// (Interop.GetCryptographicallySecureRandomBytes) throws CryptographicException
// on nonzero. The non-cryptographic seed fill also reuses this provider.
int32_t SystemNative_GetCryptographicallySecureRandomBytes(uint8_t* buffer, int32_t bufferLength)
{
    if (buffer == nullptr || bufferLength < 0)
        return -1;
    // Kernel random providers may write through protected pages and need the
    // bounce; arc4random_buf is a user-space DRBG and does not. Guarding both is
    // free (the guard is what costs, and it answers 0 unless the collector really
    // could have protected this buffer) and it keeps the arms from diverging.
    // Guid.NewGuid passes a stack local — off the heap, so never bounced.
    // RandomNumberGenerator.Fill(byte[]) is the shape that is.
    uint8_t* dst = buffer;
    uint8_t* scratch = nullptr;
    if (bufferLength > 0 && dn2cpp_gc_kernel_write_unsafe(buffer) != 0)
    {
        scratch = bounce_scratch((size_t)bufferLength);
        if (scratch == nullptr)
            return -1;
        dst = scratch;
    }

#if defined(__APPLE__) || defined(__FreeBSD__) || defined(__OpenBSD__) || defined(__ANDROID__)
    // getentropy is bionic-only from API 28; arc4random_buf has been present
    // since API 21, well below this project's android-24 floor.
    ::arc4random_buf(dst, (size_t)bufferLength);
#elif defined(__linux__) && defined(__GLIBC__) && __GLIBC__ == 2 && __GLIBC_MINOR__ < 25
    // glibc before 2.25 exposes neither getentropy nor getrandom. Follow .NET 11
    // minipal/random.c (MIT): use the blocking kernel source, or /dev/urandom
    // when this kernel or the system call policy does not provide it.
    size_t remaining = static_cast<size_t>(bufferLength);
    uint8_t* cursor = dst;
#ifdef SYS_getrandom
    while (remaining != 0)
    {
        const long n = ::syscall(SYS_getrandom, cursor, remaining, 0UL);
        if (n < 0 && errno == EINTR)
            continue;
        if (n < 0 && (errno == ENOSYS || errno == EPERM))
            break;
        if (n <= 0)
        {
            if (n == 0)
                errno = EIO;
            return -1;
        }
        cursor += n;
        remaining -= static_cast<size_t>(n);
    }
#endif
    if (remaining != 0)
    {
        int fd;
        do { fd = ::open("/dev/urandom", O_RDONLY | O_CLOEXEC); } while (fd < 0 && errno == EINTR);
        if (fd < 0)
            return -1;
        while (remaining != 0)
        {
            const ssize_t n = ::read(fd, cursor, remaining);
            if (n < 0 && errno == EINTR)
                continue;
            if (n <= 0)
            {
                const int error = n == 0 ? EIO : errno;
                ::close(fd);
                errno = error;
                return -1;
            }
            cursor += n;
            remaining -= static_cast<size_t>(n);
        }
        ::close(fd);
    }
#else
    // getentropy caps each request at 256 bytes; loop for larger fills.
    size_t remaining = (size_t)bufferLength;
    uint8_t* cursor = dst;
    while (remaining > 0)
    {
        size_t chunk = remaining > 256 ? 256 : remaining;
        if (::getentropy(cursor, chunk) != 0)
            return -1;
        cursor += chunk;
        remaining -= chunk;
    }
#endif
    if (scratch != nullptr)
        std::memcpy(buffer, scratch, (size_t)bufferLength);
    return 0;
}

// ================= special-folder search paths (Darwin) ====================
// Function-for-function reproduction of pal_searchpath.m — Apple-only like its
// source: only
// the OSX flavor of CoreLib declares the import (Interop.SearchPath.cs), so a
// Linux/BSD closure never names the symbol and this section compiles away.
//
// Managed contract (the shipped .NET 11.0.0 metadata):
// `[LibraryImport] string? SearchPath(NSSearchPathDirectory folderId)`, whose
// raw extern is `byte* SystemNative_SearchPath(int32_t)` with
// SetLastError=false — no errno convention at all. The returned pointer must
// be malloc(3)-compatible or null: Utf8StringMarshaller.ConvertToManaged
// copies the bytes into a managed string and Utf8StringMarshaller.Free →
// Marshal.FreeCoTaskMem → NativeMemory.Free then frees it, so strdup is the
// allocation the caller expects (and is what pal_searchpath.m uses). A null
// return is a soft miss, not an error: Environment.GetSpecialFolder propagates
// it and GetFolderPathCore answers string.Empty.
//
// The one caller is Environment.GetSpecialFolder's macOS arm, passing
// NSDocumentDirectory=9, NSDesktopDirectory=12, NSCachesDirectory=13,
// NSApplicationSupportDirectory=14, NSMoviesDirectory=17, NSMusicDirectory=18
// and NSPicturesDirectory=19 — always valid ids, so like the upstream .m this
// does not validate the value. SystemNative_SearchPath_TempDirectory (same
// upstream file) is deliberately absent: nothing reaches it (Path.GetTempPath
// on macOS reads TMPDIR), and this file implements only what a reachable
// closure needs.
//
// pal_searchpath.m is Objective-C:
//     [[[NSFileManager defaultManager] URLsForDirectory:(NSSearchPathDirectory)folderId
//                                            inDomains:NSUserDomainMask] lastObject]
// then strdup([[url path] UTF8String]). This file is C++, so the same sends go
// through the objc runtime's C surface — objc_msgSend cast to each selector's
// signature, the ABI clang would lower those messages to anyway. Answering
// through real Foundation rather than a $HOME-concatenation table matters: a
// sandboxed process (an App-Store game) gets container paths from these APIs,
// and a reimplementation would silently hand it the unsandboxed ones.
//
// One deliberate divergence from the .m: the sends run inside an explicit
// autorelease pool where upstream has none, because a transpiled caller's thread
// has no enclosing pool and every call would otherwise leak the autoreleased
// NSArray/NSURL/NSString. Foundation and libobjc are linked by
// runtime/CMakeLists.txt's APPLE block, and that link is load-bearing beyond
// symbol resolution: objc_getClass("NSFileManager") answers nil — a silently
// empty GetFolderPath — unless dyld actually loaded Foundation.
#if defined(__APPLE__)
const char* SystemNative_SearchPath(int32_t folderId)
{
    void* pool = objc_autoreleasePoolPush();
    char* result = nullptr;
    id fileManager = ((id (*)(Class, SEL))objc_msgSend)(
        objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
    // A nil receiver answers nil at every step below (objc semantics), which
    // funnels into the null strdup guard — the .m relies on the same behavior.
    id urls = ((id (*)(id, SEL, unsigned long, unsigned long))objc_msgSend)(
        fileManager, sel_registerName("URLsForDirectory:inDomains:"),
        (unsigned long)(uint32_t)folderId, 1UL /* NSUserDomainMask */);
    id url = ((id (*)(id, SEL))objc_msgSend)(urls, sel_registerName("lastObject"));
    id path = ((id (*)(id, SEL))objc_msgSend)(url, sel_registerName("path"));
    const char* utf8 = ((const char* (*)(id, SEL))objc_msgSend)(path, sel_registerName("UTF8String"));
    if (utf8 != nullptr)
        result = ::strdup(utf8);
    objc_autoreleasePoolPop(pool);
    return result;
}
#endif

// ===================== process / user identity =============================
// Function-for-function reproduction of pal_process.c / pal_uid.c, same style
// as the directory section above.
//
// Three of these four are declared in System.Private.CoreLib (GetPid, GetPwUidR,
// GetSid); Kill lives only in System.Diagnostics.Process.dll, so a CoreLib-only
// reachability closure never names it. CoreLib reaches GetSid only when it sets
// up the shared memory behind named mutexes.
//
// This is not the file's only pal_uid.c surface: GetEUid / GetEGid / GetGroups
// sit up in the enumeration path above, where FileStatus's access checks reach
// them. Environment.UserName crosses both — GetEUid feeds the uid that
// GetPwUidR down here looks up.

// CoreLib enumerates the null-terminated native environment, decodes the
// entries itself and calls FreeEnviron in a finally block. The vector and
// its strings are borrowed from libc (as in System.Native/pal_environment.c).
char* SystemNative_GetEnv(const char* variable)
{
    return std::getenv(variable);
}

char** SystemNative_GetEnviron(void)
{
#if defined(__APPLE__)
    return *_NSGetEnviron();
#else
    extern char** environ;
    return environ;
#endif
}

void SystemNative_FreeEnviron(char**)
{
    // No ownership was transferred.
}

// pal_process.h: "Returns the Process ID of the current executing process. This
// call should never fail" — getpid(2) cannot. Reach path:
// Environment.ProcessId → Environment.GetProcessId → Interop.Sys.GetPid, and
// from there Environment.WorkingSet, the TPL/EventSource activity-id plumbing
// (TplEventSource.CreateGuidForTaskID) and System.Diagnostics.Process's own
// GetCurrentProcess.
int32_t SystemNative_GetPid(void)
{
    return (int32_t)::getpid();
}

// pal_process.h: "Returns the sessions ID of the specified process; if 0 is
// passed in, returns the session ID of the current process. Returns a session ID
// on success; otherwise, returns -1 and sets errno." Declared SetLastError=false,
// and neither caller (System.Diagnostics.Process's ProcessManager.OSX.cs
// CreateProcessInfo, CoreLib's SharedMemoryHelpers static constructor) reads
// errno after a -1 — so nothing observes the errno left behind, but getsid(2)
// sets it anyway.
int32_t SystemNative_GetSid(int32_t pid)
{
#if defined(__ANDROID__) && __ANDROID_API__ < 17
    return static_cast<int32_t>(::syscall(SYS_getsid, static_cast<pid_t>(pid)));
#else
    return (int32_t)::getsid((pid_t)pid);
#endif
}

// pal_process.c SystemNative_Kill: kill(2) as is — 0 on success, -1 with errno.
//
// `signal` is a HOST signal number. The managed side never passes a portable
// constant: it sends the literal 0 for a liveness probe and otherwise asks the
// PAL for the host's number first (SystemNative_GetPlatformSignalNumber for a
// PosixSignal, SystemNative_GetPlatformSIGSTOP for the stop signal). A
// translation table here would misfire — Darwin's SIGSTOP is 17 and its 19 is
// SIGCONT.
//
// SetLastError=true on the managed declaration is implemented in managed IL by
// the LibraryImport generator, not by the ImplMap: the wrapper brackets the call
// with Marshal.SetLastSystemError(0) / GetLastSystemError(), which bottom out in
// SystemNative_SetErrNo / SystemNative_GetErrNo above. So errno must still be
// live when the transpiled caller makes that second call — the same window real
// .NET runs in.
int32_t SystemNative_Kill(int32_t pid, int32_t signal)
{
    return ::kill((pid_t)pid, signal);
}

// pal_signal.c SystemNative_GetPlatformSignalNumber: the host number of a
// managed System.Runtime.InteropServices.PosixSignal. The named members are
// negative so that a positive value can carry a raw host signal number, which
// passes through when it is in range; 0 is "no such signal". Reach path:
// Process.Kill -> SafeProcessHandle.SignalCore(PosixSignal.SIGKILL), whose
// result is the `signal` SystemNative_Kill then receives.
int32_t SystemNative_GetPlatformSignalNumber(int32_t signal)
{
    switch (signal)
    {
        case -1: return SIGHUP;
        case -2: return SIGINT;
        case -3: return SIGQUIT;
        case -4: return SIGTERM;
        case -5: return SIGCHLD;
        case -6: return SIGCONT;
        case -7: return SIGWINCH;
        case -8: return SIGTTIN;
        case -9: return SIGTTOU;
        case -10: return SIGTSTP;
        case -11: return SIGKILL;
        default: break;
    }
#ifdef SIGRTMAX
    const int signalMax = SIGRTMAX;
#else
    const int signalMax = NSIG;
#endif
    return signal > 0 && signal <= signalMax ? signal : 0;
}

// pal_signal.c SystemNative_GetPlatformSIGSTOP: the host's SIGSTOP, which
// Process.Kill(entireProcessTree: true) sends through SystemNative_Kill.
int32_t SystemNative_GetPlatformSIGSTOP(void)
{
    return SIGSTOP;
}

int32_t SystemNative_GetPwUidR(uint32_t uid, Dn2CppPalPasswd* pwd, char* buf, int32_t buflen)
{
    return dn2cpp_pal_getpwuid_r(uid, pwd, buf, buflen);
}

// ================ sysconf / boot time / OS release =========================
// pal_io.c SystemNative_SysConf, pal_time.c SystemNative_GetBootTimeTicks and
// pal_runtimeinformation.c SystemNative_GetUnixRelease, same style as the
// sections above.
//
// All three are reached only by a transpile of the LINUX flavor of the BCL:
// Process.TicksToTimeSpan and Process.BootTime are Process.Linux.cs, and
// Environment.OSVersion reads GetUnixRelease in Environment.OSVersion.Unix.cs
// where the OSX flavor answers from libproc instead. So the reach path that
// names them is the one macOS never takes, and their regression mode on this
// host is a link error on a Linux CI run — this file's standard loud outcome.

// Managed Interop.Sys.SysConfName (Interop.SysConf.cs, mirrored by pal_io.h) —
// PAL-stable values that are NOT the host's _SC_* numbers: those are 2 and 30 on
// glibc, 3 and 29 on Darwin. Passing the managed value through would read some
// other limit and answer plausibly, not fail.
#define DN2CPP_PAL_SC_CLK_TCK 1
#define DN2CPP_PAL_SC_PAGESIZE 2

// pal_io.h SystemNative_SysConf: the limit on success, -1 with errno otherwise.
// An unmodeled name is EINVAL rather than a pass-through, mirroring the PAL's
// `default:` arm. Reach path: Process.TicksToTimeSpan converting /proc jiffies,
// which throws Win32Exception on a non-positive answer.
int64_t SystemNative_SysConf(int32_t name)
{
    switch (name)
    {
        case DN2CPP_PAL_SC_CLK_TCK: return (int64_t)::sysconf(_SC_CLK_TCK);
        case DN2CPP_PAL_SC_PAGESIZE: return (int64_t)::sysconf(_SC_PAGESIZE);
        default:
            errno = EINVAL;
            return -1;
    }
}

// pal_time.h SystemNative_GetBootTimeTicks: the boot INSTANT as .NET ticks
// (100 ns units since 0001-01-01 UTC) — not a duration and not a Unix timestamp,
// because Process.BootTime feeds it straight to `new DateTime(ticks)`. The
// declaration is SetLastError=false, so a failure has no channel but the value;
// -1 (what the real PAL returns on a platform without the clock) surfaces there
// as an ArgumentOutOfRangeException instead of a wrong StartTime.
int64_t SystemNative_GetBootTimeTicks(void)
{
    const int64_t unixEpochTicks = 621355968000000000LL;
#if defined(__APPLE__)
    // KERN_BOOTTIME is already the boot instant in wall-clock terms, so unlike
    // the Linux arm there is nothing to subtract.
    int mib[2] = { CTL_KERN, KERN_BOOTTIME };
    struct timeval boot;
    size_t len = sizeof(boot);
    if (::sysctl(mib, 2, &boot, &len, nullptr, 0) != 0 || len != sizeof(boot))
        return -1;
    return unixEpochTicks + (int64_t)boot.tv_sec * 10000000 + (int64_t)boot.tv_usec * 10;
#else
    // now-since-boot subtracted from now-since-epoch. CLOCK_BOOTTIME rather than
    // CLOCK_MONOTONIC because the elapsed side must include time spent suspended,
    // or a laptop's boot time drifts later every resume.
    struct timespec ts;
    if (::clock_gettime(CLOCK_BOOTTIME, &ts) != 0)
        return -1;
    int64_t sinceBootTicks = (int64_t)ts.tv_sec * 10000000 + (int64_t)(ts.tv_nsec / 100);
    if (::clock_gettime(CLOCK_REALTIME_COARSE, &ts) != 0)
        return -1;
    int64_t sinceEpochTicks = (int64_t)ts.tv_sec * 10000000 + (int64_t)(ts.tv_nsec / 100);
    return unixEpochTicks + sinceEpochTicks - sinceBootTicks;
#endif
}

// RuntimeInformation.OSArchitecture uses the kernel machine name, which
// can differ from the ISA of a 32-bit process. These values follow the
// System.Runtime.InteropServices.Architecture enum. CoreLib handles -1.
int32_t SystemNative_GetOSArchitecture(void)
{
    struct utsname host;
    if (::uname(&host) != 0) return -1;
    const char* m = host.machine;
    if (std::strcmp(m, "x86_64") == 0 || std::strcmp(m, "amd64") == 0) return DN2CPP_ARCH_X64;
    if (std::strlen(m) == 4 && m[0] == 'i' && m[2] == '8' && m[3] == '6') return DN2CPP_ARCH_X86;
    if (std::strcmp(m, "aarch64") == 0 || std::strcmp(m, "arm64") == 0) return DN2CPP_ARCH_ARM64;
#if defined(DN2CPP_EXPERIMENTAL_ANDROID_ARCH)
    if (std::strncmp(m, "armv5", 5) == 0) return DN2CPP_ARCH_ANDROID_ARMV5TE;
    if (std::strcmp(m, "mips64") == 0 || std::strcmp(m, "mips64el") == 0) return DN2CPP_ARCH_ANDROID_MIPS_N64;
    if (std::strcmp(m, "mips") == 0 || std::strcmp(m, "mipsel") == 0) return DN2CPP_ARCH_ANDROID_MIPS_O32;
#endif
    if (std::strncmp(m, "armv6", 5) == 0) return DN2CPP_ARCH_ARMV6;
    if (std::strncmp(m, "arm", 3) == 0) return DN2CPP_ARCH_ARM;
    if (std::strcmp(m, "s390x") == 0) return DN2CPP_ARCH_S390X;
    if (std::strcmp(m, "loongarch64") == 0) return DN2CPP_ARCH_LOONGARCH64;
    if (std::strcmp(m, "ppc64le") == 0) return DN2CPP_ARCH_PPC64LE;
    if (std::strcmp(m, "riscv64") == 0) return DN2CPP_ARCH_RISCV64;
    return -1;
}

// SystemNative_GetUnixRelease passes ownership to the caller. The managed
// declaration marshals it with Utf8StringMarshaller, whose Free reaches
// NativeMemory.Free, the same convention SystemNative_SearchPath above
// documents. So the allocation must be malloc-compatible: handing back
// utsname's own storage would have the caller free a stack address.
char* SystemNative_GetUnixRelease(void)
{
#if defined(__ANDROID__)
    // Match .NET's Android PAL. Preserve the full API level for CoreLib and
    // fall back to the original property on devices that predate sdk_full.
    char level[PROP_VALUE_MAX];
    if (::__system_property_get("ro.build.version.sdk_full", level) > 0 ||
        ::__system_property_get("ro.build.version.sdk", level) > 0)
        return ::strdup(level);
    return nullptr;
#else
    struct utsname name;
    if (::uname(&name) == -1)
        return nullptr;
    return ::strdup(name.release);
#endif
}

#if defined(__ANDROID__)
// .NET pal_datetime.c returns an owned time zone ID. Let CoreLib handle
// a missing property, including when running without Android system services.
char* SystemNative_GetDefaultTimeZone(void)
{
    char id[PROP_VALUE_MAX];
    if (::__system_property_get("persist.sys.timezone", id) <= 0)
        return nullptr;
    return ::strdup(id);
}
#endif

// ===================== low-level monitor ===================================
// Function-for-function reproduction of pal_threading.c, same style as the
// sections above.
//
// This is the primitive CoreLib's OWN LowLevelLock / LowLevelMonitor are built
// on — a mutex + condition variable pair whose lifetime the managed side
// controls explicitly. It is NOT dn2cpp's Monitor: `lock(obj)` lowers to
// dn2cpp_monitor_* and never comes here. What comes here is transpiled CoreLib
// IL that needs a lock BELOW the managed lock (the runtime's own bootstrap
// synchronization), which cannot use the managed one without recursing.
//
// Reach path: System.Threading.RegisteredWaitHandle's static s_callbackLock (a
// LowLevelLock) and PortableThreadPool.WaitThread, i.e. Process.Dispose ->
// Process.Close -> StopWatchingForExit -> RegisteredWaitHandle.Unregister.
//
// The managed WaitSubsystem uses one monitor per participating thread.
// Keep the deadline clock next to the condition, including when an older
// pthread implementation accepts only CLOCK_REALTIME.
struct Dn2CppPalLowLevelMonitor
{
    pthread_mutex_t Mutex;
    pthread_cond_t Condition;
#if !defined(__APPLE__)
    clockid_t Clock;
#endif
};

void* SystemNative_LowLevelMonitor_Create(void)
{
    auto* monitor = (Dn2CppPalLowLevelMonitor*)std::malloc(sizeof(Dn2CppPalLowLevelMonitor));
    if (monitor == nullptr)
        return nullptr; // the managed side treats null as a fatal OOM
    if (::pthread_mutex_init(&monitor->Mutex, nullptr) != 0)
    {
        std::free(monitor);
        return nullptr;
    }
    pthread_condattr_t attr;
    const bool initialized = ::pthread_condattr_init(&attr) == 0;
#if !defined(__APPLE__)
    monitor->Clock = CLOCK_REALTIME;
#if defined(CLOCK_MONOTONIC) && defined(_POSIX_CLOCK_SELECTION) && _POSIX_CLOCK_SELECTION >= 0
    if (initialized && ::pthread_condattr_setclock(&attr, CLOCK_MONOTONIC) == 0)
        monitor->Clock = CLOCK_MONOTONIC;
#endif
#endif
    int error = ::pthread_cond_init(&monitor->Condition, initialized ? &attr : nullptr);
    if (initialized) ::pthread_condattr_destroy(&attr);
    if (error != 0)
    {
        ::pthread_mutex_destroy(&monitor->Mutex);
        std::free(monitor);
        return nullptr;
    }
    return monitor;
}

void SystemNative_LowLevelMonitor_Destroy(void* monitor)
{
    auto* m = (Dn2CppPalLowLevelMonitor*)monitor;
    ::pthread_cond_destroy(&m->Condition);
    ::pthread_mutex_destroy(&m->Mutex);
    std::free(m);
}

void SystemNative_LowLevelMonitor_Acquire(void* monitor)
{
    int error = ::pthread_mutex_lock(&((Dn2CppPalLowLevelMonitor*)monitor)->Mutex);
    if (error != 0)
        std::abort(); // see the header: an unlocked "lock" is undetectable upstream
}

void SystemNative_LowLevelMonitor_Release(void* monitor)
{
    int error = ::pthread_mutex_unlock(&((Dn2CppPalLowLevelMonitor*)monitor)->Mutex);
    if (error != 0)
        std::abort();
}

void SystemNative_LowLevelMonitor_Wait(void* monitor)
{
    auto* m = (Dn2CppPalLowLevelMonitor*)monitor;
    int error = ::pthread_cond_wait(&m->Condition, &m->Mutex);
    if (error != 0)
        std::abort();
}

// The caller owns the mutex on entry and on both return paths.
int32_t SystemNative_LowLevelMonitor_TimedWait(void* monitor, int32_t milliseconds)
{
    auto* m = static_cast<Dn2CppPalLowLevelMonitor*>(monitor);
    if (milliseconds < 0)
    {
        SystemNative_LowLevelMonitor_Wait(m);
        return 1;
    }
    timespec deadline = {};
#if !defined(__APPLE__)
    if (::clock_gettime(m->Clock, &deadline) != 0) std::abort();
#endif
    deadline.tv_sec += milliseconds / 1000;
    deadline.tv_nsec += static_cast<long>(milliseconds % 1000) * 1000000L;
    if (deadline.tv_nsec >= 1000000000L)
    {
        ++deadline.tv_sec;
        deadline.tv_nsec -= 1000000000L;
    }
#if defined(__APPLE__)
    int error = ::pthread_cond_timedwait_relative_np(&m->Condition, &m->Mutex, &deadline);
#else
    int error = ::pthread_cond_timedwait(&m->Condition, &m->Mutex, &deadline);
#endif
    if (error == ETIMEDOUT) return 0;
    if (error != 0) std::abort();
    return 1;
}

// Signal-then-release, in that order and under the lock — the PAL's own
// ordering. Signaling first means the woken thread cannot miss the signal by
// racing the unlock, at the cost of it immediately blocking on the mutex the
// caller still holds for one more instruction.
void SystemNative_LowLevelMonitor_Signal_Release(void* monitor)
{
    auto* m = (Dn2CppPalLowLevelMonitor*)monitor;
    int error = ::pthread_cond_signal(&m->Condition);
    if (error != 0)
        std::abort();
    error = ::pthread_mutex_unlock(&m->Mutex);
    if (error != 0)
        std::abort();
}

#if defined(__linux__)
// ===================== low-level futex =====================================
// pal_threading.c's Linux arm (dotnet/runtime src/native/libs/System.Native/).
// The Linux flavour of CoreLib builds LowLevelThreadBlocker — the wait half of
// LowLevelLock — on these instead of the LowLevelMonitor above, so the reach
// path is the same one (RegisteredWaitHandle's static lock behind
// Process.Dispose). Only that flavour imports them; the Apple one never does.
//
// SystemNative_LowLevelFutex_WaitOnAddressTimeout is NOT reproduced, for the
// reason LowLevelMonitor_TimedWait is not: its only managed caller is
// LowLevelLifoSemaphore, thread-pool machinery the dn2cpp runtime supplies
// itself.
//
// A wait is advisory: the managed caller re-reads *address after every return
// and loops, so EAGAIN (the value already changed), EINTR and a stolen wake all
// read as an ordinary wake and none is an error here.
void SystemNative_LowLevelFutex_WaitOnAddress(int32_t* address, int32_t comparand)
{
    dn2cpp_futex_untimed(address, FUTEX_WAIT_PRIVATE, comparand);
}

void SystemNative_LowLevelFutex_WakeByAddressSingle(int32_t* address)
{
    dn2cpp_futex_untimed(address, FUTEX_WAKE_PRIVATE, 1);
}
#endif // __linux__

} // extern "C"
