// Keep the real NativeMemory routines and the probe in one translation unit.
// r16b can then fold the known valid alignments without a managed throw thunk.
#include "dn2cpp_gc.cpp"
#include "platform/dn2cpp_unix_abi.h"
#include "platform/posix/dn2cpp_posix_stat.h"
#include "platform/posix/dn2cpp_posix_signals.h"
#include "platform/posix/dn2cpp_file_write_posix.h"
#include <sys/un.h>
#include <sys/inotify.h>
#include <sys/socket.h>
#include <poll.h>
#include <unistd.h>
#include <mntent.h>

struct WEvent
{
    uintptr_t data;
    int32_t events;
    uint32_t padding;
};
extern "C"
{
    void* SystemNative_Calloc(uintptr_t, uintptr_t);
    void* SystemNative_Realloc(void*, uintptr_t);
    void SystemNative_Free(void*);
    void* SystemNative_AlignedAlloc(uintptr_t, uintptr_t);
    void* SystemNative_AlignedRealloc(void*, uintptr_t, uintptr_t);
    void SystemNative_AlignedFree(void*);
    int32_t SystemNative_GetAllMountPoints(void (*)(void*, const char*), void*);
    intptr_t SystemNative_INotifyInit();
    int32_t SystemNative_INotifyAddWatch(intptr_t, const char*, uint32_t);
    int32_t SystemNative_INotifyRemoveWatch(intptr_t, int32_t);
    int32_t SystemNative_Accept(intptr_t, uint8_t*, int32_t*, intptr_t*);
    int32_t SystemNative_CreateSocketEventPort(intptr_t*);
    int32_t SystemNative_CloseSocketEventPort(intptr_t);
    int32_t SystemNative_TryChangeSocketEventRegistration(intptr_t, intptr_t, int32_t, int32_t, uintptr_t);
    int32_t SystemNative_WaitForSocketEvents(intptr_t, WEvent*, int32_t*);
    int32_t SystemNative_PosixFAdvise(intptr_t, int64_t, int64_t, int32_t);
    int32_t SystemNative_FAllocate(intptr_t, int64_t, int64_t);
    int32_t SystemNative_FUTimens(intptr_t, Dn2CppPalTimeSpec*);
    int32_t SystemNative_UTimensat(const char*, Dn2CppPalTimeSpec*);
    int32_t SystemNative_SendFile(intptr_t, intptr_t, int64_t, int64_t, int64_t*);
    int32_t SystemNative_CopyFile(intptr_t, intptr_t, int64_t);
    int32_t SystemNative_GetSid(int32_t);
}
#define TEST(x)                                                                                                  \
    do                                                                                                           \
    {                                                                                                            \
        if (!(x))                                                                                                \
        {                                                                                                        \
            std::fprintf(stderr, "fail:%d errno=%d %s\n", __LINE__, errno, #x);                                  \
            std::abort();                                                                                        \
        }                                                                                                        \
    } while (0)
static bool cloexec(int fd)
{
    int fl = fcntl(fd, F_GETFD);
    return fl >= 0 && (fl & FD_CLOEXEC);
}

static void allocations()
{
    auto p = static_cast<unsigned char*>(SystemNative_Calloc(7, 5));
    TEST(p);
    for (int i = 0; i < 35; ++i)
    {
        TEST(p[i] == 0);
        p[i] = static_cast<unsigned char>(i + 1);
    }
    p = static_cast<unsigned char*>(SystemNative_Realloc(p, 97));
    TEST(p);
    for (int i = 0; i < 35; ++i)
        TEST(p[i] == i + 1);
    p = static_cast<unsigned char*>(SystemNative_Realloc(p, 13));
    TEST(p);
    for (int i = 0; i < 13; ++i)
        TEST(p[i] == i + 1);
    SystemNative_Free(p);
    void* initial = SystemNative_Realloc(nullptr, 21);
    TEST(initial);
    SystemNative_Free(initial);
    TEST(!SystemNative_Calloc(SIZE_MAX, 2));

    for (size_t a : {size_t(4), size_t(8), size_t(32), size_t(256), size_t(4096)})
    {
        if (a < sizeof(void*))
            continue;
        auto q = static_cast<unsigned char*>(SystemNative_AlignedAlloc(a, 127));
        TEST(q && !(uintptr_t(q) % a) && dn2cpp_pal_malloc_usable_size(q) >= 127);
        std::memset(q, 0xa5, 127);
        q = static_cast<unsigned char*>(dn2cpp_native_aligned_realloc(q, 200, 128));
        TEST(q && !(uintptr_t(q) % 128));
        for (int i = 0; i < 127; ++i)
            TEST(q[i] == 0xa5);
        q = static_cast<unsigned char*>(SystemNative_AlignedRealloc(q, 64, 64));
        TEST(q && !(uintptr_t(q) % 64));
        for (int i = 0; i < 64; ++i)
            TEST(q[i] == 0xa5);
        q = static_cast<unsigned char*>(dn2cpp_native_aligned_realloc(q, 9, 32));
        TEST(q && !(uintptr_t(q) % 32));
        for (int i = 0; i < 9; ++i)
            TEST(q[i] == 0xa5);
        SystemNative_AlignedFree(q);
        q = static_cast<unsigned char*>(SystemNative_AlignedAlloc(a, 0));
        TEST(q && !(uintptr_t(q) % a));
        dn2cpp_native_aligned_free(q);
    }
    void *a = dn2cpp_native_aligned_alloc(0, 1), *b = dn2cpp_native_aligned_realloc(nullptr, 0, 128);
    TEST(a && b && a != b && uintptr_t(a) % sizeof(void*) == 0 && uintptr_t(b) % 128 == 0);
    SystemNative_AlignedFree(a);
    SystemNative_AlignedFree(b);
    SystemNative_AlignedFree(nullptr);
    void* c = SystemNative_AlignedRealloc(nullptr, 32, 96);
    TEST(c && !(uintptr_t(c) % 32));
    TEST(!SystemNative_AlignedRealloc(c, 3, 96));
    SystemNative_AlignedFree(c);
#if __ANDROID_API__ < 17
    TEST(!SystemNative_AlignedAlloc(0, 4) && !SystemNative_AlignedAlloc(2, 64));
    TEST(!SystemNative_AlignedAlloc(12, 4) && !SystemNative_AlignedAlloc(16, SIZE_MAX - 14));
#endif
}

static void ports()
{
    int serv = socket(AF_UNIX, SOCK_STREAM, 0), cli = socket(AF_UNIX, SOCK_STREAM, 0);
    TEST(serv >= 0 && cli >= 0);
    sockaddr_un ep = {};
    ep.sun_family = AF_UNIX;
    int n = snprintf(ep.sun_path + 1, sizeof(ep.sun_path) - 1, "windaot-android-pal-%d", getpid());
    TEST(n > 0 && static_cast<size_t>(n) < sizeof(ep.sun_path) - 1);
    socklen_t len = static_cast<socklen_t>(offsetof(sockaddr_un, sun_path) + 1 + n);
    TEST(!bind(serv, reinterpret_cast<sockaddr*>(&ep), len) && !listen(serv, 1));
    TEST(!connect(cli, reinterpret_cast<sockaddr*>(&ep), len));
    uint8_t address[128] = {};
    int32_t size = sizeof address;
    intptr_t accepted = -1;
    TEST(SystemNative_Accept(serv, address, &size, &accepted) == 0 && cloexec((int)accepted));
    intptr_t port = -1;
    TEST(SystemNative_CreateSocketEventPort(&port) == 0 && cloexec((int)port));
    TEST(!SystemNative_TryChangeSocketEventRegistration(port, accepted, 0, 1, 7));
    TEST(write(cli, "T", 1) == 1);
    pollfd descriptor = {(int)port, POLLIN, 0};
    TEST(poll(&descriptor, 1, 2500) == 1);
    alignas(8) WEvent events[4] = {};
    int32_t count = 1;
    TEST(!SystemNative_WaitForSocketEvents(port, events, &count) && count == 1 && (events[0].events & 1) &&
         events[0].data == 7);
    TEST(!SystemNative_TryChangeSocketEventRegistration(port, accepted, 1, 0, 7));
    TEST(!SystemNative_CloseSocketEventPort(port));
    TEST(!close((int)accepted) && !close(cli) && !close(serv));
    accepted = 0;
    size = sizeof address;
    TEST(SystemNative_Accept(-1, address, &size, &accepted) != 0 && accepted == -1);
}

static void sigpipe()
{
    int fds[2];
    TEST(!pipe(fds) && !close(fds[0]));
    sigset_t mask, prev, pend;
    TEST(!sigemptyset(&mask) && !sigaddset(&mask, SIGPIPE));
#if defined(__arm__) && __ANDROID_API__ < 21
    errno = EBUSY;
    TEST(dn2cpp_posix::pthread_sigmask(-1, &mask, nullptr) == EINVAL && errno == EBUSY);
#endif
    TEST(!sigprocmask(SIG_UNBLOCK, &mask, &prev));
    TEST(dn2cpp_write_no_sigpipe(fds[1], "a", 1) == -1 && errno == EPIPE);
    TEST(!sigpending(&pend) && sigismember(&pend, SIGPIPE) == 0);
    sigset_t current;
    TEST(!sigprocmask(SIG_BLOCK, &mask, &current) && !sigismember(&current, SIGPIPE));
    TEST(write(fds[1], "a", 1) == -1 && errno == EPIPE);
    TEST(!sigpending(&pend) && sigismember(&pend, SIGPIPE) == 1);
    TEST(dn2cpp_write_no_sigpipe(fds[1], "a", 1) == -1 && errno == EPIPE);
    TEST(!sigpending(&pend) && sigismember(&pend, SIGPIPE) == 1);
    int signo = 0;
    TEST(sigwait(&mask, &signo) == 0 && signo == SIGPIPE);
    TEST(!sigprocmask(SIG_SETMASK, &prev, nullptr) && !close(fds[1]));
}

static void files()
{
    int a = open("source", O_CREAT | O_EXCL | O_RDWR, 0600), b = open("copy", O_CREAT | O_EXCL | O_RDWR, 0600);
    TEST(a >= 0 && b >= 0);
    errno = 0;
    TEST(SystemNative_FAllocate(-1, 0, 1) < 0 && errno == EBADF);
    errno = 0;
    TEST(SystemNative_FAllocate(a, 0, 4096) == 0);
    struct stat st = {};
    TEST(!dn2cpp_posix::fstat(a, &st) && st.st_size == 0 && st.st_blocks > 0);
    // A truncated high word would allocate the same range a second time.
    const auto first = st.st_blocks;
    TEST(SystemNative_FAllocate(a, INT64_C(0x100000000), 4096) == 0);
    TEST(!dn2cpp_posix::fstat(a, &st) && st.st_size == 0 && st.st_blocks > first);
    TEST(lseek(a, 0, SEEK_END) == 0);
    TEST(write(a, "abcde", 5) == 5 && lseek(a, 0, SEEK_SET) == 0);
    errno = EACCES;
    int valid = SystemNative_PosixFAdvise(a, 0, INT64_C(0x100000001), 0);
    int bad = SystemNative_PosixFAdvise(-1, 0, 1, 0);
#if defined(__mips__) && __ANDROID_API__ < 21
    TEST(valid == ENOTSUP && bad == ENOTSUP && errno == EACCES);
#else
    TEST(valid == 0 && bad == EBADF);
    TEST(errno == EACCES);
#endif
    Dn2CppPalTimeSpec times[2] = {{1700000000, 0}, {1700000100, 0}};
    TEST(!SystemNative_UTimensat("source", times));
    TEST(!dn2cpp_posix::fstat(a, &st) && st.st_mtime == 1700000100);
    times[1].tv_sec = 1700000400;
    TEST(!SystemNative_FUTimens(a, times));
    TEST(!dn2cpp_posix::fstat(a, &st) && st.st_mtime == 1700000400);
    TEST(SystemNative_FUTimens(-1, times) == -1 && errno == EBADF);
#if !defined(__LP64__)
    times[1].tv_sec = INT64_C(0x10000000A);
    TEST(SystemNative_FUTimens(a, times) == -1 && errno == EOVERFLOW);
#endif
    int pair[2];
    TEST(socketpair(AF_UNIX, SOCK_STREAM, 0, pair) == 0);
    int64_t sent = -1;
    int ret = SystemNative_SendFile(pair[0], a, INT64_C(0x100000001), 2, &sent);
    TEST(!ret && sent == 0);
    TEST(!SystemNative_SendFile(pair[0], a, 1, 3, &sent) && sent == 3 && lseek(a, 0, SEEK_CUR) == 0);
    char out[10] = {};
    TEST(read(pair[1], out, 3) == 3 && !memcmp(out, "bcd", 3));
    TEST(!close(pair[0]) && !close(pair[1]));
    TEST(!SystemNative_CopyFile(a, b, 5) && lseek(b, 0, SEEK_SET) == 0);
    TEST(read(b, out, 5) == 5 && !memcmp(out, "abcde", 5));
    TEST(!dn2cpp_posix::fstat(b, &st) && st.st_size == 5 && st.st_mtime == 1700000400);
    TEST(!close(a) && !close(b) && !unlink("source") && !unlink("copy"));
}

static void watcher()
{
    int fd = (int)SystemNative_INotifyInit();
    TEST(cloexec(fd) && !(fcntl(fd, F_GETFL) & O_NONBLOCK));
    int wd = SystemNative_INotifyAddWatch(fd, ".", IN_CREATE);
    TEST(wd >= 0);
    int f = open("watch", O_CREAT | O_EXCL | O_WRONLY, 0600);
    TEST(f >= 0 && !close(f));
    pollfd p = {fd, POLLIN, 0};
    TEST(poll(&p, 1, 2500) == 1);
    alignas(8) char buf[512] = {};
    auto ev = reinterpret_cast<inotify_event*>(buf);
    TEST(read(fd, buf, sizeof(buf)) >= static_cast<ssize_t>(sizeof(inotify_event)) && ev->wd == wd &&
         (ev->mask & IN_CREATE) && !strcmp(ev->name, "watch"));
    TEST(!SystemNative_INotifyRemoveWatch(fd, wd) && !close(fd) && !unlink("watch"));
}

// Substitute only the mount table, never the parser or a PAL operation.
static unsigned substituted = 0;
#if __ANDROID_API__ < 23
extern "C" FILE* __real_fopen(const char*, const char*);
extern "C" FILE* __wrap_fopen(const char* path, const char* mode)
{
    if (!strcmp(path, "/proc/mounts"))
    {
        ++substituted;
        return __real_fopen("mount.fixture", mode);
    }
    return __real_fopen(path, mode);
}
#else
extern "C" FILE* __real_setmntent(const char*, const char*);
extern "C" FILE* __wrap_setmntent(const char* path, const char* mode)
{
    TEST(!strcmp(path, "/proc/mounts"));
    ++substituted;
    return __real_setmntent("mount.fixture", mode);
}
#endif
static void mountPoint(void* token, const char* p)
{
    int& count = *static_cast<int*>(token);
    TEST((count == 0 && !strcmp(p, "/")) || (count == 1 && !strcmp(p, "/foo\\040bar")));
    ++count;
}

static void mounts()
{
    TEST(SystemNative_GetAllMountPoints(nullptr, nullptr) == -1 && errno == EINVAL);
    const char m[] = "none / rootfs rw 0 0\nskip\n/dev/a /foo\\040bar ext4 rw,nosuid 0 0\n";
    int desc = open("mount.fixture", O_WRONLY | O_CREAT | O_EXCL, 0600);
    TEST(desc >= 0 && write(desc, m, sizeof m - 1) == sizeof m - 1 && !close(desc));
    int calls = 0;
    TEST(!SystemNative_GetAllMountPoints(mountPoint, &calls) && calls == 2 && substituted == 1);
#if __ANDROID_API__ < 23
    desc = open("mount.fixture", O_WRONLY | O_TRUNC);
    char longLine[8192];
    std::memset(longLine, 'x', sizeof(longLine));
    TEST(desc >= 0 && write(desc, longLine, sizeof(longLine)) == sizeof(longLine) && !close(desc));
    TEST(SystemNative_GetAllMountPoints(mountPoint, &calls) == -1 && errno == ERANGE && calls == 2);
#endif
    substituted = 0;
    TEST(!unlink("mount.fixture"));
    TEST(SystemNative_GetAllMountPoints(mountPoint, &calls) == -1 && errno == ENOENT && substituted == 1);
}

extern "C" __attribute__((visibility("default"))) int historical_probe()
{
    std::setvbuf(stdout, nullptr, _IONBF, 0);
    TEST(SystemNative_GetSid(0) >= 0 && SystemNative_GetSid(0) == SystemNative_GetSid(getpid()));
    allocations();
    ports();
    mounts();
    watcher();
    files();
    sigpipe();
#if defined(__mips__) && __ANDROID_API__ < 21
    const char* advice = "ENOTSUP";
#else
    const char* advice = "OK";
#endif
    std::printf(
        "PASS api=%d ptr=%zu aligned sid mount inotify accept epoll copy sendfile64 fallocate fadvise=%s SIGPIPE\n",
        __ANDROID_API__, sizeof(void*), advice);
    return 0;
}

int main()
{
    return historical_probe();
}
