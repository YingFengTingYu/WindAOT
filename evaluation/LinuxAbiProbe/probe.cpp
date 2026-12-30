// Linux C++11 target-header and System.Native PAL probe. The endpoint
// under test is the probe's own read-only ELF file, never a user file.
#include "platform/dn2cpp_unix_abi.h"
#include "platform/dn2cpp_unix_errno.h"
#include "platform/posix/dn2cpp_socket_unix.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <dirent.h>
#include <fcntl.h>
#include <netinet/in.h>
#include <signal.h>
#include <sys/epoll.h>
#include <sys/file.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <termios.h>
#include <unistd.h>

// Mirror the managed Interop.Sys.FileStatus fields independently of libc.
struct Dn2CppPalFileStatus
{
    int32_t Flags;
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
    uint32_t UserFlags;
    int32_t HardLinkCount;
};
static_assert(sizeof(Dn2CppPalFileStatus) == 120 && offsetof(Dn2CppPalFileStatus, HardLinkCount) == 116,
              "Interop.Sys.FileStatus layout");

extern "C" {
intptr_t SystemNative_Open(const char*, int32_t, int32_t);
int32_t SystemNative_Close(intptr_t);
int32_t SystemNative_FStat(intptr_t, Dn2CppPalFileStatus*);
int64_t SystemNative_LSeek(intptr_t, int64_t, int32_t);
int32_t SystemNative_LockFileRegion(intptr_t, int64_t, int64_t, int16_t);
int64_t SystemNative_WriteV(intptr_t, void*, int32_t);
int64_t SystemNative_SysConf(int32_t);
uint64_t SystemNative_GetTimestamp();
uint64_t SystemNative_GetTimestampResolution();
void* SystemNative_MMap(void*, uint64_t, int32_t, int32_t, intptr_t, int64_t);
int32_t SystemNative_GetPort(const uint8_t*, int32_t, uint16_t*);
int32_t SystemNative_SetPort(uint8_t*, int32_t, uint16_t);
int32_t SystemNative_SetAddressFamily(uint8_t*, int32_t, int32_t);
int32_t SystemNative_GetAddressFamily(const uint8_t*, int32_t, int32_t*);
int32_t SystemNative_Socket(int32_t, int32_t, int32_t, intptr_t*);
int32_t SystemNative_FcntlGetFD(intptr_t);
int32_t SystemNative_GetSocketType(intptr_t, int32_t*, int32_t*, int32_t*, int32_t*);
int32_t SystemNative_SetReceiveTimeout(intptr_t, int32_t);
int32_t SystemNative_GetBytesAvailable(intptr_t, int32_t*);
int32_t SystemNative_GetPlatformSignalNumber(int32_t);
int32_t SystemNative_GetPlatformSIGSTOP();
int32_t SystemNative_CreateSocketEventPort(intptr_t*);
int32_t SystemNative_CloseSocketEventPort(intptr_t);
int32_t SystemNative_CreateSocketEventBuffer(int32_t, void**);
int32_t SystemNative_FreeSocketEventBuffer(void*);
int32_t SystemNative_TryChangeSocketEventRegistration(intptr_t, intptr_t, int32_t, int32_t, uintptr_t);
int32_t SystemNative_WaitForSocketEvents(intptr_t, void*, int32_t*);
}

#define CHECK(x) do { if (!(x)) { std::fprintf(stderr, "line %d: %s (errno=%d)\n", \
    __LINE__, #x, errno); std::exit(1); } } while (false)
#define VALUE(x) std::printf("%s=%lld\n", #x, static_cast<long long>(x))
#define FIELD(t, f) std::printf(#t "." #f "=%zu:%zu\n", offsetof(t, f), sizeof(((t*)0)->f))

static void headers()
{
    VALUE(sizeof(void*)); VALUE(sizeof(off_t)); VALUE(sizeof(time_t));
    VALUE(sizeof(struct stat)); FIELD(struct stat, st_mode); FIELD(struct stat, st_size);
    FIELD(struct stat, st_mtim); FIELD(struct stat, st_ino);
    VALUE(sizeof(struct dirent)); FIELD(struct dirent, d_type); FIELD(struct dirent, d_name);
    VALUE(sizeof(timespec)); FIELD(timespec, tv_nsec); VALUE(sizeof(timeval)); FIELD(timeval, tv_usec);
    VALUE(sizeof(iovec)); FIELD(iovec, iov_len); VALUE(sizeof(msghdr)); FIELD(msghdr, msg_iovlen);
    VALUE(sizeof(cmsghdr)); FIELD(cmsghdr, cmsg_len); VALUE(sizeof(epoll_event)); FIELD(epoll_event, data);
    VALUE(sizeof(sockaddr_in)); FIELD(sockaddr_in, sin_port); FIELD(sockaddr_in, sin_addr);
    VALUE(sizeof(sockaddr_in6)); FIELD(sockaddr_in6, sin6_scope_id);
    VALUE(sizeof(struct flock)); FIELD(struct flock, l_start); FIELD(struct flock, l_len);
    VALUE(O_CLOEXEC); VALUE(O_NONBLOCK); VALUE(O_CREAT); VALUE(O_DIRECTORY); VALUE(O_NOFOLLOW);
    VALUE(F_GETFL); VALUE(F_SETLK); VALUE(F_RDLCK); VALUE(F_WRLCK); VALUE(F_UNLCK);
    VALUE(MAP_PRIVATE); VALUE(MAP_ANONYMOUS); VALUE(MS_SYNC); VALUE(CLOCK_MONOTONIC);
    VALUE(SOCK_STREAM); VALUE(SOCK_DGRAM); VALUE(SOCK_CLOEXEC); VALUE(SOCK_NONBLOCK);
    VALUE(SOL_SOCKET); VALUE(SO_TYPE); VALUE(SO_DOMAIN); VALUE(SO_RCVTIMEO); VALUE(FIONREAD);
    VALUE(SIGCHLD); VALUE(SIGBUS); VALUE(SIGUSR1); VALUE(VMIN); VALUE(VTIME);
    VALUE(EAGAIN); VALUE(EINPROGRESS); VALUE(EADDRINUSE); VALUE(ECONNRESET); VALUE(ENOTSUP);
    VALUE(sysconf(_SC_PAGESIZE));
}

static void files(const char* path)
{
    // These managed enum values pass through without translation.
    CHECK(SEEK_SET == 0 && SEEK_CUR == 1 && SEEK_END == 2);
    CHECK(LOCK_SH == 1 && LOCK_EX == 2 && LOCK_NB == 4 && LOCK_UN == 8);
    CHECK(S_IFMT == 0170000 && S_IFREG == 0100000 && S_IFDIR == 0040000);
    CHECK(sizeof(off_t) == 8 && sizeof(time_t) == 8);
    const intptr_t fd = SystemNative_Open(path, 0x10, 0); // read-only, close-on-exec
    CHECK(fd >= 0 && SystemNative_FcntlGetFD(fd) == FD_CLOEXEC);
    struct stat native = {};
    Dn2CppPalFileStatus pal = {};
    CHECK(fstat(fd, &native) == 0 && SystemNative_FStat(fd, &pal) == 0);
    CHECK(pal.Mode == int32_t(native.st_mode) && S_ISREG(pal.Mode));
    CHECK(pal.Size == native.st_size && pal.Size > 4 && pal.Ino == int64_t(native.st_ino));
    CHECK(pal.HardLinkCount == int32_t(native.st_nlink) && pal.Dev == int64_t(native.st_dev));
    CHECK(pal.MTime == native.st_mtim.tv_sec && pal.MTimeNsec == native.st_mtim.tv_nsec);
    CHECK(SystemNative_LSeek(fd, 0, 2) == pal.Size);
    const int64_t large = (int64_t(1) << 33) + 9;
    CHECK(SystemNative_LSeek(fd, large, 0) == large && SystemNative_LSeek(fd, 0, 1) == large);
    CHECK(SystemNative_LockFileRegion(fd, large, 1, 0) == 0); // shared read lock
    CHECK(SystemNative_LockFileRegion(fd, large, 1, 2) == 0); // release
    const int64_t page = SystemNative_SysConf(2);
    CHECK(page > 0 && page == sysconf(_SC_PAGESIZE));
    CHECK(SystemNative_SysConf(1) == sysconf(_SC_CLK_TCK));
    void* data = SystemNative_MMap(nullptr, 4, 1, 2, fd, 0);
    CHECK(data && std::memcmp(data, "\177ELF", 4) == 0 && munmap(data, 4) == 0);
    CHECK(SystemNative_Close(fd) == 0);
    void* memory = SystemNative_MMap(nullptr, page, 3, 0x12, -1, 0);
    CHECK(memory && static_cast<unsigned char*>(memory)[page-1] == 0 && munmap(memory, page) == 0);
    CHECK(SystemNative_GetTimestampResolution() == 1000000000ULL);
    const uint64_t start = SystemNative_GetTimestamp();
    CHECK(start > 0 && SystemNative_GetTimestamp() >= start);
    CHECK(SystemNative_GetPlatformSignalNumber(-5) == SIGCHLD);
    CHECK(SystemNative_GetPlatformSignalNumber(-6) == SIGCONT);
    CHECK(SystemNative_GetPlatformSignalNumber(-10) == SIGTSTP);
    CHECK(SystemNative_GetPlatformSIGSTOP() == SIGSTOP);
    std::puts("PASS files time mmap signals");
}

static void sockets()
{
    const int errors[][2] = {{EAGAIN,0x10006}, {EINPROGRESS,0x1001a}, {EADDRINUSE,0x10003},
                             {ECONNRESET,0x1000f}, {ENOTSUP,0x1003d}};
    for (const auto& entry : errors) {
        CHECK(dn2cpp_pal_error_from_platform(entry[0]) == entry[1]);
        CHECK(dn2cpp_pal_error_to_platform(entry[1]) == entry[0]);
    }
    uint8_t storage[sizeof(sockaddr_in6)+1] = {};
    uint8_t* address = storage + 1;
    int32_t family = 0;
    uint16_t port = 0;
    CHECK(SystemNative_SetAddressFamily(address, sizeof(sockaddr_in6), 23) == 0);
    CHECK(SystemNative_GetAddressFamily(address, sizeof(sockaddr_in6), &family) == 0 && family == 23);
    CHECK(SystemNative_SetPort(address, sizeof(sockaddr_in6), 0x1234) == 0);
    CHECK(address[2] == 0x12 && address[3] == 0x34);
    CHECK(SystemNative_GetPort(address, sizeof(sockaddr_in6), &port) == 0 && port == 0x1234);
    std::puts("PASS errno address");
    intptr_t fd;
    CHECK(SystemNative_Socket(1, 1, 0, &fd) == 0); // unconnected AF_UNIX
    CHECK(SystemNative_FcntlGetFD(fd) == FD_CLOEXEC);
    int32_t type, protocol, listening;
    CHECK(SystemNative_GetSocketType(fd, &family, &type, &protocol, &listening) == 0);
    std::printf("socket family=%d type=%d protocol=%d listening=%d\n", family, type, protocol, listening);
    CHECK(family == 1 && type == 1 && protocol == 0 && listening == 0);
    CHECK(SystemNative_SetReceiveTimeout(fd, 1500) == 0);
    timeval timeout = {};
    socklen_t size = sizeof(timeout);
    CHECK(getsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &timeout, &size) == 0);
    // Linux rounds up to the kernel clock tick. Use the same target's libc as reference.
    timeval expected = {};
    expected.tv_sec = 1;
    expected.tv_usec = 500000;
    CHECK(setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &expected, sizeof(expected)) == 0);
    socklen_t other = sizeof(expected);
    CHECK(getsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &expected, &other) == 0);
    CHECK(size == sizeof(timeout) && other == size && expected.tv_sec == 1 && expected.tv_usec >= 500000);
    CHECK(timeout.tv_sec == expected.tv_sec && timeout.tv_usec == expected.tv_usec);
    CHECK(SystemNative_Close(fd) == 0);
    std::puts("PASS socket");
}

static void events()
{
    // Both descriptors are ready before waiting. A pair of records exercises
    // the overlapping conversion from native epoll_event to managed SocketEvent.
    int pair[2];
    CHECK(socketpair(AF_UNIX, SOCK_STREAM, 0, pair) == 0);
    intptr_t port;
    CHECK(SystemNative_CreateSocketEventPort(&port) == 0);
    CHECK(SystemNative_FcntlGetFD(port) == FD_CLOEXEC);
    const uintptr_t tag = sizeof(void*) == 8 ? UINT64_C(0x1234567812345000) : 0x12345000;
    uint8_t data[] = {1, 2, 3};
    Dn2CppIOVector vectors[] = {{data, 1}, {data+1, 2}};
    for (int i = 0; i < 2; ++i) {
        CHECK(SystemNative_TryChangeSocketEventRegistration(port, pair[i], 0, 1, tag + i) == 0);
        CHECK(SystemNative_WriteV(pair[1-i], vectors, 2) == 3);
        int32_t bytes = 0;
        CHECK(SystemNative_GetBytesAvailable(pair[i], &bytes) == 0 && bytes == 3);
    }
    struct Event { uintptr_t tag; int32_t events; uint32_t padding; } ready[2];
    void* buffer = nullptr;
    int32_t count = 2;
    CHECK(SystemNative_CreateSocketEventBuffer(count, &buffer) == 0);
    alarm(5);
    CHECK(SystemNative_WaitForSocketEvents(port, buffer, &count) == 0 && count == 2);
    alarm(0);
    std::memcpy(ready, buffer, sizeof(ready));
    CHECK(ready[0].tag != ready[1].tag);
    for (const auto& e : ready) {
        CHECK((e.tag == tag || e.tag == tag+1) && e.events == 1 && e.padding == 0);
    }
    CHECK(SystemNative_FreeSocketEventBuffer(buffer) == 0);
    CHECK(SystemNative_CloseSocketEventPort(port) == 0);
    CHECK(close(pair[0]) == 0 && close(pair[1]) == 0);
    std::puts("PASS writev ioctl epoll");
}

int main(int argc, char** argv)
{
    std::setbuf(stdout, nullptr);
    CHECK(argc == 1);
    headers();
    files(argv[0]);
    sockets();
    events();
}
