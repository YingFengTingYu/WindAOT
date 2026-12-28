// Linux C++11 socket PAL smoke test. Link against either libSystem.Native.so
// or the Linux socket, packet, name resolution and file write translation units.
// The declarations below mirror generated P/Invokes, independently of the PAL.
#ifndef _FILE_OFFSET_BITS
#define _FILE_OFFSET_BITS 64
#endif
#include "platform/dn2cpp_unix_errno.h"
#include <cstddef>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <netinet/in.h>
#include <signal.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <unistd.h>

extern "C"
{
    void SystemNative_GetDomainSocketSizes(void*, void*, void*);
    int32_t SystemNative_SetAddressFamily(void*, int32_t, int32_t);
    int32_t SystemNative_GetAddressFamily(void*, int32_t, void*);
    int32_t SystemNative_Socket(int32_t, int32_t, int32_t, void*);
    int32_t SystemNative_FcntlGetFD(intptr_t);
    int32_t SystemNative_GetSocketType(intptr_t, void*, void*, void*, void*);
    int32_t SystemNative_Bind(intptr_t, int32_t, void*, int32_t);
    int32_t SystemNative_Listen(intptr_t, int32_t);
    int32_t SystemNative_Accept(intptr_t, void*, void*, void*);
    int32_t SystemNative_Connect(intptr_t, void*, int32_t);
    int32_t SystemNative_GetPeerName(intptr_t, void*, void*);
    int32_t SystemNative_GetSockName(intptr_t, void*, void*);
    int32_t SystemNative_SetReceiveTimeout(intptr_t, int32_t);
    int32_t SystemNative_GetBytesAvailable(intptr_t, void*);
    int32_t SystemNative_Send(intptr_t, void*, int32_t, int32_t, void*);
    int32_t SystemNative_Receive(intptr_t, void*, int32_t, int32_t, void*);
    int32_t SystemNative_SendMessage(intptr_t, void*, int32_t, void*);
    int32_t SystemNative_ReceiveMessage(intptr_t, void*, int32_t, void*);
    int32_t SystemNative_Shutdown(intptr_t, int32_t);
    int32_t SystemNative_SendFile(intptr_t, intptr_t, int64_t, int64_t, int64_t*);
    int32_t SystemNative_GetControlMessageBufferSize(int32_t, int32_t);
    int32_t SystemNative_TryGetIPPacketInformation(void*, int32_t, void*);
    int32_t SystemNative_GetDomainName(uint8_t*, int32_t);
    int32_t SystemNative_Select(int*, int, int*, int, int*, int, int32_t, int, int*);
}

struct Vector
{
    uint8_t* base;
    uintptr_t count;
};
struct Message
{
    uint8_t* address;
    Vector* vectors;
    uint8_t* control;
    int32_t addressSize, count, controlSize, flags;
};

static int protectOutputs;
int dn2cpp_gc_kernel_write_unsafe(const void*) { return protectOutputs; }

static int checks;
#define CHECK(x) do { ++checks; if (!(x)) { \
    std::fprintf(stderr, "line %d: %s\n", __LINE__, #x); std::exit(1); } } while (false)

static void listener()
{
    int32_t offset, capacity, size, af, type, protocol, listening;
    SystemNative_GetDomainSocketSizes(&offset, &capacity, &size);
    CHECK(size == sizeof(sockaddr_un) && offset == offsetof(sockaddr_un, sun_path));
    CHECK(capacity == sizeof(sockaddr_un::sun_path));
    // Abstract address with an embedded NUL. Include the process id so that
    // independent test runs do not share endpoints or leave a socket file.
    uint8_t bytes[sizeof(sockaddr_un) + 1] = {};
    uint8_t* address = bytes + 1;
    CHECK(SystemNative_SetAddressFamily(address, size, 1) == 0);
    CHECK(SystemNative_GetAddressFamily(address, size, &af) == 0 && af == 1);
    CHECK(SystemNative_GetAddressFamily(address, 1, &af) == dn2cpp_pal_error_from_platform(EFAULT));
    std::memcpy(address + offset + 1, "WindAOT", 7);
    const pid_t pid = getpid();
    std::memcpy(address + offset + 9, &pid, sizeof(pid));
    size = offset + 9 + sizeof(pid);
    intptr_t server, client, peer;
    CHECK(SystemNative_Socket(1, 1, 0, &server) == 0);
    CHECK(SystemNative_FcntlGetFD(server) == FD_CLOEXEC);
    CHECK(SystemNative_Bind(server, 0, address, size) == 0);
    CHECK(SystemNative_Listen(server, 1) == 0);
    CHECK(SystemNative_GetSocketType(server, &af, &type, &protocol, &listening) == 0);
    CHECK(af == 1 && type == 1 && protocol == 0 && listening == 1);
    CHECK(SystemNative_Socket(1, 1, 0, &client) == 0);
    CHECK(SystemNative_Connect(client, address, size) == 0);
    uint8_t name[sizeof(sockaddr_un)] = {};
    int32_t length = sizeof(name);
    CHECK(SystemNative_Accept(server, name, &length, &peer) == 0);
    CHECK(SystemNative_FcntlGetFD(peer) == FD_CLOEXEC);
    length = sizeof(name);
    CHECK(SystemNative_GetPeerName(client, name, &length) == 0);
    CHECK(length == size && !std::memcmp(name, address, size));
    std::memset(name, 0x55, sizeof(name));
    length = 3;
    CHECK(SystemNative_GetSockName(server, name, &length) == 0);
    CHECK(length == size && !std::memcmp(name, address, 3) && name[3] == 0x55);
    CHECK(SystemNative_SetReceiveTimeout(peer, -1) == dn2cpp_pal_error_from_platform(EINVAL));
    CHECK(SystemNative_SetReceiveTimeout(peer, 1000) == 0);
    uint8_t data[] = {0x81, 0, 42, 1, 2, 3, 4, 5, 6};
    uint8_t output[16] = {};
    int32_t count;
    CHECK(SystemNative_Receive(peer, output, 1, 0x1000, &count) == dn2cpp_pal_error_from_platform(EAGAIN));
    CHECK(count == 0);
    CHECK(SystemNative_Send(client, data, 3, 0, &count) == 0 && count == 3);
    CHECK(SystemNative_GetBytesAvailable(peer, &count) == 0 && count == 3);
    CHECK(SystemNative_Receive(peer, output, 16, 2, &count) == 0 && count == 3);
    CHECK(!std::memcmp(data, output, 3) && output[3] == 0);
    CHECK(SystemNative_Receive(peer, output, 16, 0, &count) == 0 && count == 3);
    Vector source[] = {{data, 3}, {data + 3, 6}};
    Message send = {nullptr, source, nullptr, 0, 2, 0, 0};
    int64_t transferred;
    CHECK(SystemNative_SendMessage(peer, &send, 0, &transferred) == 0 && transferred == 9);
    Vector target[] = {{output, 2}, {output + 2, 1}, {output + 3, 0}, {output + 3, 1}, {output + 4, 11}};
    Message receive = {nullptr, target, nullptr, 0, 5, 0, -1};
    std::memset(output, 0x55, sizeof(output));
    CHECK(SystemNative_ReceiveMessage(client, &receive, 0, &transferred) == 0 && transferred == 9);
    CHECK(!std::memcmp(output, data, 9) && output[9] == 0x55 && receive.flags == 0);
    CHECK(target[4].base == output + 4 && target[4].count == 11);
    CHECK(SystemNative_Shutdown(client, 1) == 0);
    CHECK(SystemNative_Receive(peer, output, 16, 0, &count) == 0 && count == 0);
    CHECK(close(server) == 0 && close(client) == 0 && close(peer) == 0);
}

static void datagram()
{
    int sockets[2];
    CHECK(socketpair(AF_UNIX, SOCK_DGRAM, 0, sockets) == 0);
    uint8_t data[] = {1, 2, 3, 4, 5};
    uint8_t output[] = {0, 0, 0, 0x55};
    int32_t count;
    int64_t received;
    CHECK(SystemNative_Send(sockets[0], data, 5, 0, &count) == 0 && count == 5);
    Vector vector = {output, 3};
    Message message = {nullptr, &vector, nullptr, 0, 1, 0, 0};
    CHECK(SystemNative_ReceiveMessage(sockets[1], &message, 0x0100, &received) == 0);
    CHECK(received == 5 && message.flags == 0x0100);
    CHECK(!std::memcmp(output, data, 3) && output[3] == 0x55);
    CHECK(close(sockets[0]) == 0 && close(sockets[1]) == 0);
}

static void packets()
{
    const int v4 = CMSG_SPACE(sizeof(in_pktinfo));
    const int v6 = CMSG_SPACE(sizeof(in6_pktinfo));
    CHECK(SystemNative_GetControlMessageBufferSize(0, 0) == 0);
    CHECK(SystemNative_GetControlMessageBufferSize(1, 0) == v4);
    CHECK(SystemNative_GetControlMessageBufferSize(0, 1) == v6);
    CHECK(SystemNative_GetControlMessageBufferSize(1, 1) == v4 + v6);
    alignas(cmsghdr) uint8_t bytes[128] = {};
    CHECK(v4 + v6 <= static_cast<int>(sizeof(bytes)));
    cmsghdr control = {};
    control.cmsg_level = IPPROTO_IP;
    control.cmsg_type = IP_PKTINFO;
    control.cmsg_len = CMSG_LEN(sizeof(in_pktinfo));
    in_pktinfo a = {};
    a.ipi_ifindex = 19;
    a.ipi_addr.s_addr = htonl(0x7f000009);
    std::memcpy(bytes, &control, sizeof(control));
    std::memcpy(bytes + CMSG_LEN(0), &a, sizeof(a));
    control.cmsg_level = IPPROTO_IPV6;
    control.cmsg_type = IPV6_PKTINFO;
    control.cmsg_len = CMSG_LEN(sizeof(in6_pktinfo));
    in6_pktinfo b = {};
    b.ipi6_ifindex = 101;
    b.ipi6_addr.s6_addr[15] = 33;
    std::memcpy(bytes + v4, &control, sizeof(control));
    std::memcpy(bytes + v4 + CMSG_LEN(0), &b, sizeof(b));
    Message message = {nullptr, nullptr, bytes, 0, 0, v4 + v6, 0};
    struct Info { uint8_t bytes[16]; uint32_t isV6, scope; int32_t index, padding; };
    Info info = {};
    CHECK(SystemNative_TryGetIPPacketInformation(&message, 1, &info) == 1);
    CHECK(info.bytes[0] == 127 && info.bytes[3] == 9 && info.isV6 == 0 && info.index == 19);
    CHECK(SystemNative_TryGetIPPacketInformation(&message, 0, &info) == 1);
    CHECK(info.bytes[0] == 0 && info.bytes[15] == 33 && info.isV6 == 1 && info.index == 101);
    message.controlSize = v4;
    CHECK(SystemNative_TryGetIPPacketInformation(&message, 0, &info) == 0);
    message.controlSize = 0;
    CHECK(SystemNative_TryGetIPPacketInformation(&message, 1, &info) == 0);
    int triggered = -1;
    CHECK(SystemNative_Select(nullptr, 0, nullptr, 0, nullptr, 0, 0, 0, &triggered)
        == dn2cpp_pal_error_from_platform(ENOTSUP));
    uint8_t domain[256] = {};
    char expected[256] = {};
    CHECK(getdomainname(expected, sizeof(expected)) == 0);
    CHECK(SystemNative_GetDomainName(domain, sizeof(domain)) == 0);
    CHECK(!std::strcmp(expected, reinterpret_cast<char*>(domain)));
}

static void sendFile(bool standalone)
{
    int endpoints[2];
    CHECK(socketpair(AF_UNIX, SOCK_STREAM, 0, endpoints) == 0);
    std::FILE* file = std::tmpfile();
    CHECK(file != nullptr);
    const int fd = fileno(file);
    const int64_t offset = (int64_t(1) << 32) + 7;
    CHECK(pwrite(fd, "hello", 5, offset) == 5);
    int64_t sent = -1;
    CHECK(SystemNative_SendFile(endpoints[0], fd, offset + 1, 7, &sent) == 0 && sent == 4);
    CHECK(lseek(fd, 0, SEEK_CUR) == 0);
    char buffer[5] = {};
    CHECK(read(endpoints[1], buffer, sizeof(buffer)) == 4 && !std::strcmp(buffer, "ello"));
    CHECK(close(endpoints[1]) == 0);
    // A standalone executable does not inherit the CLR's SIGPIPE disposition.
    auto previous = signal(SIGPIPE, standalone ? SIG_DFL : SIG_IGN);
    CHECK(previous != SIG_ERR);
    CHECK(SystemNative_SendFile(endpoints[0], fd, offset, 5, &sent) == dn2cpp_pal_error_from_platform(EPIPE));
    CHECK(sent == 0);
    CHECK(signal(SIGPIPE, previous) != SIG_ERR);
    CHECK(close(endpoints[0]) == 0 && std::fclose(file) == 0);
}

int main(int argc, char** argv)
{
    alarm(10);
    packets();
    sendFile(argc == 2 && !std::strcmp(argv[1], "--standalone"));
    for (protectOutputs = 0; protectOutputs <= 1; ++protectOutputs)
    {
        listener();
        datagram();
    }
    std::printf("socket PAL checks passed: %d\n", checks);
}
