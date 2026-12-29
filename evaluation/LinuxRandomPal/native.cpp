// Link this test and platform/posix/dn2cpp_system_native.cpp with -ffunction-sections
// -fdata-sections -Wl,--gc-sections,--wrap=syscall,--wrap=open,--wrap=read,--wrap=close.
// Test against an old glibc sysroot (e.g. 2.17) to exercise the Linux fallback.
#include <cerrno>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <sys/syscall.h>
#include <unistd.h>

extern "C" int32_t SystemNative_GetCryptographicallySecureRandomBytes(uint8_t*, int32_t);
#define CHECK(c) do { if (!(c)) { std::fprintf(stderr, "failure at line %d\n", __LINE__); std::abort(); } } while (0)
static uint8_t storage[519], expected[517];
static bool bounce;
static int guardCalls;
int dn2cpp_gc_kernel_write_unsafe(const void* p)
{
    CHECK(p == storage + 1);
    ++guardCalls;
    return bounce;
}

#if defined(__linux__) && defined(__GLIBC__) && __GLIBC__ == 2 && __GLIBC_MINOR__ < 25
enum Case { Kernel, Unsupported, Denied, KernelError, KernelEof, OpenError, ReadError, ReadEof };
static Case mode;
static int calls, opens, reads, closes;
static size_t written;

static int fail(int error) { errno = error; return -1; }
static ssize_t record(void* p, ssize_t n)
{
    CHECK(n > 0 && size_t(n) <= sizeof(expected) - written);
    CHECK((p == storage + 1 + written) != bounce);
    std::memcpy(expected + written, p, size_t(n));
    written += size_t(n);
    return n;
}

extern "C" long __real_syscall(long, ...);
extern "C" int __real_open(const char*, int, ...);
extern "C" ssize_t __real_read(int, void*, size_t);
extern "C" int __real_close(int);
#ifdef SYS_getrandom
static bool haveGetrandom;
extern "C" long __wrap_syscall(long op, ...)
{
    CHECK(op == SYS_getrandom);
    va_list args;
    va_start(args, op);
    uint8_t* p = va_arg(args, uint8_t*);
    size_t count = va_arg(args, size_t);
    unsigned long flags = va_arg(args, unsigned long);
    va_end(args);
    CHECK(flags == 0 && count == sizeof(expected) - written);
    if (++calls == 1) return fail(EINTR);
    if (mode == KernelError) return fail(EACCES);
    if (mode == KernelEof) return 0;
    if (mode == Denied) return fail(EPERM);
    if (mode != Kernel && (!haveGetrandom || written != 0)) return fail(ENOSYS);
    return record(p, __real_syscall(op, p, count > 11 ? 11 : count, flags));
}
#endif
extern "C" int __wrap_open(const char* path, int flags, ...)
{
    CHECK(std::strcmp(path, "/dev/urandom") == 0 && flags == (O_RDONLY | O_CLOEXEC));
    if (++opens == 1) return fail(EINTR);
    return mode == OpenError ? fail(ENOENT) : __real_open(path, flags);
}
extern "C" ssize_t __wrap_read(int fd, void* p, size_t count)
{
    CHECK(::fcntl(fd, F_GETFD) == FD_CLOEXEC && count == sizeof(expected) - written);
    if (++reads == 1) return fail(EINTR);
    if (reads > 2 && mode == ReadError) return fail(EACCES);
    if (reads > 2 && mode == ReadEof) return 0;
    return record(p, __real_read(fd, p, count > 13 ? 13 : count));
}
extern "C" int __wrap_close(int fd)
{
    ++closes;
    CHECK(__real_close(fd) == 0);
    errno = EBUSY;
    return 0;
}
static void test(Case which, int error, bool device, bool protect)
{
    mode = which;
    bounce = protect;
    guardCalls = calls = opens = reads = closes = 0;
    written = 0;
    std::memset(storage, 0xa5, sizeof(storage));
    int rc = SystemNative_GetCryptographicallySecureRandomBytes(storage + 1, sizeof(expected));
    CHECK(guardCalls == 1 && rc == (error ? -1 : 0));
    CHECK(storage[0] == 0xa5 && storage[sizeof(storage)-1] == 0xa5);
    CHECK(opens == (device ? 2 : 0) && closes == int(device && mode != OpenError));
    if (error)
    {
        CHECK(errno == error);
        for (uint8_t b : storage) CHECK(b == 0xa5);
    }
    else CHECK(written == sizeof(expected) && std::memcmp(expected, storage + 1, written) == 0);
}
#endif

int main()
{
    CHECK(SystemNative_GetCryptographicallySecureRandomBytes(nullptr, 1) == -1);
    CHECK(SystemNative_GetCryptographicallySecureRandomBytes(storage + 1, -1) == -1);
    CHECK(SystemNative_GetCryptographicallySecureRandomBytes(storage + 1, 0) == 0 && guardCalls == 0);
#if defined(__linux__) && defined(__GLIBC__) && __GLIBC__ == 2 && __GLIBC_MINOR__ < 25
#ifdef SYS_getrandom
    uint8_t byte;
    long rc;
    do { rc = __real_syscall(SYS_getrandom, &byte, sizeof(byte), 0UL); } while (rc < 0 && errno == EINTR);
    haveGetrandom = rc == 1;
    CHECK(haveGetrandom || (rc < 0 && (errno == ENOSYS || errno == EPERM)));
    if (haveGetrandom)
    {
        test(Kernel, 0, false, false);
        test(Kernel, 0, false, true);
    }
    test(KernelError, EACCES, false, true);
    test(KernelEof, EIO, false, true);
    test(Denied, 0, true, true);
#endif
    test(Unsupported, 0, true, false);
    test(Unsupported, 0, true, true);
    test(OpenError, ENOENT, true, true);
    test(ReadError, EACCES, true, true);
    test(ReadEof, EIO, true, true);
#else
    for (int i = 0; i < 2; ++i)
    {
        bounce = i != 0;
        CHECK(SystemNative_GetCryptographicallySecureRandomBytes(storage + 1, sizeof(expected)) == 0);
        CHECK(storage[0] == 0 && storage[sizeof(storage)-1] == 0 && guardCalls == i + 1);
    }
#endif
    std::puts("PASS Linux random PAL");
}
