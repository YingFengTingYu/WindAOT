// Linux synchronous socket PAL, adapted from .NET 11 System.Native
// pal_networking.c and pal_networking.h in dotnet/dotnet at
// d203efbcc95e6e682202de9bfe890a1bfd20a3f9 (src/runtime/src/native/libs).
// Copyright (c) .NET Foundation and Contributors.
// MIT license in src/WindAOT/notices/DOTNET-FOUNDATION-LICENSE.txt.
#if defined(__linux__)

#include "platform/dn2cpp_unix_errno.h"
#include "dn2cpp_socket_unix.h"
#include "platform/posix/dn2cpp_ip_address_unix.h"
#include <algorithm>
#include <climits>
#include <cstddef>
#include <cstring>
#include <fcntl.h>
#include <memory>
#include <new>
#include <linux/errqueue.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <sys/ioctl.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <sys/uio.h>
#include <sys/un.h>
#if defined(__ANDROID__) && __ANDROID_API__ < 21
#include <sys/syscall.h>
#include <unistd.h>
#endif

int dn2cpp_gc_kernel_write_unsafe(const void* p);

namespace
{
int32_t pal(int error) { return dn2cpp_pal_error_from_platform(error); }
int32_t status(int result) { return result < 0 ? pal(errno) : 0; }

// Values on the left are System.Net.Sockets enums, not libc constants.
struct Mapping { int32_t managed; int native; };

const Mapping types[] = {
    {1, SOCK_STREAM}, {2, SOCK_DGRAM}, {3, SOCK_RAW}, {4, SOCK_RDM}, {5, SOCK_SEQPACKET}
};
const Mapping internetProtocols[] = {
    {6, IPPROTO_TCP}, {17, IPPROTO_UDP}, {2, IPPROTO_IGMP}, {255, IPPROTO_RAW}
};
const Mapping ipv6Protocols[] = {
    {58, IPPROTO_ICMPV6}, {1, IPPROTO_ICMPV6}, {60, IPPROTO_DSTOPTS},
    {59, IPPROTO_NONE}, {43, IPPROTO_ROUTING}, {44, IPPROTO_FRAGMENT}
};

template <size_t N>
int translate(const Mapping (&items)[N], int value, bool toNative)
{
    for (const Mapping& item : items)
        if ((toNative ? item.managed : item.native) == value)
            return toNative ? item.native : item.managed;
    return -1;
}

int protocol(int family, int value, bool toNative)
{
    if (value == 0 || family == AF_PACKET)
        return value;
    if (family == AF_CAN)
    {
        // System.Net.ProtocolType.Raw is CAN_RAW (1) for controller area networks.
        if (toNative) return value == 255 ? 1 : -1;
        return value == 1 ? 255 : -1;
    }
    if (family != AF_INET && family != AF_INET6)
        return -1;
    int mapped = translate(internetProtocols, value, toNative);
    if (mapped != -1)
        return mapped;
    if (family == AF_INET6)
        return translate(ipv6Protocols, value, toNative);
    return value == 1 ? IPPROTO_ICMP : -1;
}

int socketOption(int fd, int name)
{
    int value;
    socklen_t length = sizeof(value);
    return getsockopt(fd, SOL_SOCKET, name, &value, &length) == 0 ? value : -1;
}

const int familyEnd = offsetof(sockaddr, sa_family) + sizeof(sa_family_t);
} // namespace

extern "C" void SystemNative_GetDomainSocketSizes(int32_t* offset, int32_t* capacity, int32_t* size)
{
    *offset = offsetof(sockaddr_un, sun_path);
    *capacity = sizeof(sockaddr_un::sun_path);
    *size = sizeof(sockaddr_un);
}

extern "C" int32_t SystemNative_GetMaximumAddressSize()
{
    return sizeof(sockaddr_storage);
}

extern "C" int32_t SystemNative_GetSocketAddressSizes(int32_t* ipv4, int32_t* ipv6, int32_t* uds, int32_t* maximum)
{
    if (!ipv4 || !ipv6 || !uds || !maximum)
        return pal(EFAULT);
    *ipv4 = sizeof(sockaddr_in);
    *ipv6 = sizeof(sockaddr_in6);
    *uds = sizeof(sockaddr_un);
    *maximum = sizeof(sockaddr_storage);
    return 0;
}

extern "C" int32_t SystemNative_GetAddressFamily(const uint8_t* address, int32_t length, int32_t* family)
{
    if (!address || length < familyEnd || !family)
        return pal(EFAULT);
    sa_family_t native;
    std::memcpy(&native, address + offsetof(sockaddr, sa_family), sizeof(native));
    *family = dn2cpp_pal_socket_family(native);
    return 0;
}

extern "C" int32_t SystemNative_SetAddressFamily(uint8_t* address, int32_t length, int32_t family)
{
    if (!address || length < familyEnd)
        return pal(EFAULT);
    const int value = dn2cpp_native_socket_family(family);
    const sa_family_t native = static_cast<sa_family_t>(value < 0 ? family : value);
    std::memcpy(address + offsetof(sockaddr, sa_family), &native, sizeof(native));
    return value < 0 ? pal(EAFNOSUPPORT) : 0;
}

extern "C" int32_t SystemNative_Socket(int32_t family, int32_t type, int32_t proto, intptr_t* created)
{
    if (!created)
        return pal(EFAULT);
    *created = -1;
    const int domain = dn2cpp_native_socket_family(family);
    if (domain < 0)
        return pal(EAFNOSUPPORT);
    const int kind = translate(types, type, true);
    if (kind < 0)
        return pal(EPROTOTYPE);
    const int number = protocol(domain, proto, true);
    if (number == -1 && domain != AF_PACKET)
        return pal(EPROTONOSUPPORT);
    int fd = socket(domain, kind | SOCK_CLOEXEC, number);
    *created = fd;
    return status(fd);
}

extern "C" int32_t SystemNative_GetSocketType(intptr_t fd, int32_t* family, int32_t* type,
                                              int32_t* proto, int32_t* listening)
{
    if (!family || !type || !proto || !listening)
        return pal(EFAULT);
    // The BCL also probes handles it did not create, including pipe descriptors.
    // Unavailable fields are Unknown. A failed probe is not a failed PAL call.
    int domain = socketOption(fd, SO_DOMAIN);
    *family = dn2cpp_pal_socket_family(domain);
    *type = translate(types, socketOption(fd, SO_TYPE), false);
    *proto = protocol(domain, socketOption(fd, SO_PROTOCOL), false);
    *listening = socketOption(fd, SO_ACCEPTCONN) > 0;
    return 0;
}

namespace
{
// Linux cannot fault in a writable page via the Boehm incremental write
// barrier. Let the kernel fill native scratch memory for protected outputs,
// then copy only initialized bytes through the normal user-space barrier.
class SocketOutput
{
    std::unique_ptr<uint8_t[]> scratch;
    void* target = nullptr;
    size_t capacity = 0;

public:
    bool prepare(void* p, size_t n, bool preserve = false)
    {
        target = p;
        capacity = n;
        if (!n || !p || !dn2cpp_gc_kernel_write_unsafe(p))
            return true;
        scratch.reset(new (std::nothrow) uint8_t[n]);
        if (!scratch)
            return false;
        // MSG_TRUNC on a TCP stream can report bytes consumed without writing
        // them. Ancillary data may also contain padding the kernel skips.
        if (preserve)
            std::memcpy(scratch.get(), p, n);
        return true;
    }

    void* data() const { return scratch ? scratch.get() : target; }

    void commit(size_t n) const
    {
        if (scratch && n)
            std::memcpy(target, scratch.get(), std::min(n, capacity));
    }
};

enum class AddressQuery { Accept, Peer, Local };

int32_t queryAddress(int fd, uint8_t* address, int32_t* length, AddressQuery query, intptr_t* accepted = nullptr)
{
    if (!address || !length || *length < 0 || (query == AddressQuery::Accept && !accepted))
        return pal(EFAULT);
    sockaddr_storage storage = {};
    sockaddr* name = reinterpret_cast<sockaddr*>(&storage);
    socklen_t capacity = std::min<socklen_t>(*length, sizeof(storage));
    socklen_t size = capacity;
    int result;
    if (query == AddressQuery::Accept)
    {
#if defined(__ANDROID__) && __ANDROID_API__ < 21
        // Do not open an inheritable fd even briefly on a concurrent exec.
#if defined(SYS_accept4)
        do result = static_cast<int>(::syscall(SYS_accept4, fd, name, &size, SOCK_CLOEXEC));
#else
        do { errno = ENOSYS; result = -1; }
#endif
#else
        do result = accept4(fd, name, &size, SOCK_CLOEXEC);
#endif
        while (result < 0 && errno == EINTR);
        *accepted = result;
    }
    else if (query == AddressQuery::Peer)
        result = getpeername(fd, name, &size);
    else
        result = getsockname(fd, name, &size);
    if (result < 0)
        return pal(errno);
    std::memcpy(address, name, std::min(size, capacity));
    *length = static_cast<int32_t>(size);
    return 0;
}

int32_t socketIoctl(int fd, unsigned long command, int32_t* value)
{
    if (!value)
        return pal(EFAULT);
    int result, amount;
    do result = ioctl(fd, command, &amount);
    while (result < 0 && errno == EINTR);
    *value = result < 0 ? 0 : amount;
    return status(result);
}
} // namespace

extern "C" int32_t SystemNative_Accept(intptr_t fd, uint8_t* address, int32_t* length, intptr_t* accepted)
{
    return queryAddress(fd, address, length, AddressQuery::Accept, accepted);
}

extern "C" int32_t SystemNative_GetPeerName(intptr_t fd, uint8_t* address, int32_t* length)
{
    return queryAddress(fd, address, length, AddressQuery::Peer);
}

extern "C" int32_t SystemNative_GetSockName(intptr_t fd, uint8_t* address, int32_t* length)
{
    return queryAddress(fd, address, length, AddressQuery::Local);
}

extern "C" int32_t SystemNative_Bind(intptr_t fd, int32_t proto, uint8_t* address, int32_t length)
{
    if (!address || length < 0)
        return pal(EFAULT);
    if (proto == 6) // ProtocolType.Tcp
    {
        const int enabled = 1;
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &enabled, sizeof(enabled));
    }
    return status(bind(fd, reinterpret_cast<sockaddr*>(address), static_cast<socklen_t>(length)));
}

extern "C" int32_t SystemNative_Listen(intptr_t fd, int32_t backlog)
{
    return status(listen(fd, backlog));
}

extern "C" int32_t SystemNative_Connect(intptr_t fd, uint8_t* address, int32_t length)
{
    if (!address || length < 0)
        return pal(EFAULT);
    int result;
    do result = connect(fd, reinterpret_cast<sockaddr*>(address), static_cast<socklen_t>(length));
    while (result < 0 && errno == EINTR);
    return status(result);
}

extern "C" int32_t SystemNative_Connectx(intptr_t fd, uint8_t* address, int32_t length,
                                         uint8_t*, int32_t, int32_t, int32_t* sent)
{
    if (!address || length < 0 || !sent)
        return pal(EFAULT);
#if defined(TCP_FASTOPEN)
    // System.Native's Linux fallback connects only. The caller sends its data
    // separately. TCP_FASTOPEN_CONNECT appeared before glibc exposed its name.
    int enabled = 1;
    socklen_t size = sizeof(enabled);
    if (getsockopt(fd, IPPROTO_TCP, TCP_FASTOPEN, &enabled, &size) == 0 && enabled)
    {
#ifdef TCP_FASTOPEN_CONNECT
        const int option = TCP_FASTOPEN_CONNECT;
#else
        const int option = 30;
#endif
        setsockopt(fd, IPPROTO_TCP, option, &enabled, size);
    }
#endif
    return SystemNative_Connect(fd, address, length);
}

extern "C" int32_t SystemNative_Shutdown(intptr_t fd, int32_t how)
{
    const int modes[] = { SHUT_RD, SHUT_WR, SHUT_RDWR };
    if (how < 0 || how > 2)
        return pal(EINVAL);
    return status(shutdown(fd, modes[how]));
}

extern "C" int32_t SystemNative_Disconnect(intptr_t fd)
{
    sockaddr address = {};
    address.sa_family = AF_UNSPEC;
    if (connect(fd, &address, sizeof(address)) == 0)
        return 0;
    return status(shutdown(fd, SHUT_RDWR));
}

extern "C" int32_t SystemNative_GetSocketErrorOption(intptr_t fd, int32_t* error)
{
    if (!error)
        return pal(EFAULT);
    const int result = socketOption(fd, SO_ERROR);
    if (result < 0)
        return pal(errno);
    *error = pal(result);
    return 0;
}

extern "C" int32_t SystemNative_GetAtOutOfBandMark(intptr_t fd, int32_t* atMark)
{
    return socketIoctl(fd, SIOCATMARK, atMark);
}

extern "C" int32_t SystemNative_GetBytesAvailable(intptr_t fd, int32_t* available)
{
    return socketIoctl(fd, FIONREAD, available);
}

namespace
{
struct SocketLinger
{
    int32_t enabled;
    int32_t seconds;
};

int32_t setTimeout(int fd, int32_t milliseconds, int name)
{
    if (milliseconds < 0)
        return pal(EINVAL);
    timeval timeout = {};
    timeout.tv_sec = milliseconds / 1000;
    timeout.tv_usec = (milliseconds % 1000) * 1000;
    return status(setsockopt(fd, SOL_SOCKET, name, &timeout, sizeof(timeout)));
}

constexpr int socketLevel = 0xffff;
constexpr int exclusiveAddressUse = ~0x0004;
constexpr int reuseAddress = 0x0004;
constexpr int optionType = 0x1008;
constexpr int ipDontFragment = 14;

// SocketOptionName values overlap across levels. Translate both before
// making a syscall. The raw option APIs below deliberately bypass this map.
bool mapOption(int32_t level, int32_t name, int& nativeLevel, int& nativeName)
{
    switch (level)
    {
        case socketLevel:
        {
            static const Mapping options[] = {
                {0x0001, SO_DEBUG},
                {0x0002, SO_ACCEPTCONN},
                {0x0008, SO_KEEPALIVE},
                {0x0010, SO_DONTROUTE},
                {0x0020, SO_BROADCAST},
                {0x0080, SO_LINGER},
                {0x0100, SO_OOBINLINE},
                {0x1001, SO_SNDBUF},
                {0x1002, SO_RCVBUF},
                {0x1003, SO_SNDLOWAT},
                {0x1004, SO_RCVLOWAT},
                {0x1005, SO_SNDTIMEO},
                {0x1006, SO_RCVTIMEO},
                {0x1007, SO_ERROR},
                {optionType, SO_TYPE},
            };
            nativeLevel = SOL_SOCKET;
            nativeName = translate(options, name, true);
            return nativeName >= 0;
        }
        case 0:
        {
            static const Mapping options[] = {
                {1, IP_OPTIONS},
                {2, IP_HDRINCL},
                {3, IP_TOS},
                {4, IP_TTL},
                {9, IP_MULTICAST_IF},
                {10, IP_MULTICAST_TTL},
                {11, IP_MULTICAST_LOOP},
                {12, IP_ADD_MEMBERSHIP},
                {13, IP_DROP_MEMBERSHIP},
                {ipDontFragment, IP_MTU_DISCOVER},
                {15, IP_ADD_SOURCE_MEMBERSHIP},
                {16, IP_DROP_SOURCE_MEMBERSHIP},
                {17, IP_BLOCK_SOURCE},
                {18, IP_UNBLOCK_SOURCE},
                {19, IP_PKTINFO},
            };
            nativeLevel = IPPROTO_IP;
            nativeName = translate(options, name, true);
            return nativeName >= 0;
        }
        case 41:
        {
            static const Mapping options[] = {
                {21, IPV6_HOPLIMIT},
                {27, IPV6_V6ONLY},
                {19, IPV6_RECVPKTINFO},
                {9, IPV6_MULTICAST_IF},
                {11, IPV6_MULTICAST_LOOP},
                {10, IPV6_MULTICAST_HOPS},
                {4, IPV6_UNICAST_HOPS},
            };
            nativeLevel = IPPROTO_IPV6;
            nativeName = translate(options, name, true);
            return nativeName >= 0;
        }
        case 6:
        {
            static const Mapping options[] = {
                {1, TCP_NODELAY},
                {16, TCP_KEEPCNT},
                {3, TCP_KEEPIDLE},
                {17, TCP_KEEPINTVL},
#ifdef TCP_FASTOPEN
                {15, TCP_FASTOPEN},
#endif
            };
            nativeLevel = IPPROTO_TCP;
            nativeName = translate(options, name, true);
            return nativeName >= 0;
        }
        default: return false;
    }
}

void convertFragmentOption(uint8_t* value, int32_t length, bool toNative)
{
    if (!length)
        return;
    // Byte arrays need not be aligned.
    int32_t raw = *value;
    if (length >= 4)
        std::memcpy(&raw, value, sizeof(raw));
    raw = toNative ? (raw ? IP_PMTUDISC_DO : IP_PMTUDISC_DONT) : (raw == IP_PMTUDISC_DO);
    if (length >= 4)
        std::memcpy(value, &raw, sizeof(raw));
    else
        *value = static_cast<uint8_t>(raw);
}
} // namespace

extern "C" int32_t SystemNative_SetReceiveTimeout(intptr_t fd, int32_t timeout)
{
    return setTimeout(fd, timeout, SO_RCVTIMEO);
}

extern "C" int32_t SystemNative_SetSendTimeout(intptr_t fd, int32_t timeout)
{
    return setTimeout(fd, timeout, SO_SNDTIMEO);
}

extern "C" int32_t SystemNative_GetLingerOption(intptr_t fd, SocketLinger* option)
{
    if (!option)
        return pal(EFAULT);
    linger value;
    socklen_t length = sizeof(value);
    if (getsockopt(fd, SOL_SOCKET, SO_LINGER, &value, &length) < 0)
        return pal(errno);
    option->enabled = value.l_onoff;
    option->seconds = value.l_linger;
    return 0;
}

extern "C" int32_t SystemNative_SetLingerOption(intptr_t fd, SocketLinger* option)
{
    if (!option)
        return pal(EFAULT);
    if (option->enabled && (option->seconds < 0 || option->seconds > 65535))
        return pal(EINVAL);
    const linger value = {option->enabled, option->seconds};
    return status(setsockopt(fd, SOL_SOCKET, SO_LINGER, &value, sizeof(value)));
}

extern "C" int32_t SystemNative_GetRawSockOpt(intptr_t fd, int32_t level, int32_t name,
                                             uint8_t* value, int32_t* length)
{
    if (!length || *length < 0)
        return pal(EFAULT);
    socklen_t size = static_cast<socklen_t>(*length);
    SocketOutput output;
    if (!output.prepare(value, size, true))
        return pal(ENOMEM);
    if (getsockopt(fd, level, name, output.data(), &size) < 0)
        return pal(errno);
    output.commit(size);
    *length = static_cast<int32_t>(size);
    return 0;
}

extern "C" int32_t SystemNative_SetRawSockOpt(intptr_t fd, int32_t level, int32_t name,
                                             uint8_t* value, int32_t length)
{
    if (!value || length < 0)
        return pal(EFAULT);
    return status(setsockopt(fd, level, name, value, static_cast<socklen_t>(length)));
}

extern "C" int32_t SystemNative_GetSockOpt(intptr_t fd, int32_t level, int32_t name,
                                          uint8_t* value, int32_t* length)
{
    if (!length || *length < 0)
        return pal(EFAULT);
    if (level == socketLevel && (name == exclusiveAddressUse || name == reuseAddress))
    {
        if (*length != sizeof(int32_t))
            return pal(EINVAL);
        if (!value)
            return pal(EFAULT);
        int32_t result = socketOption(fd, SO_REUSEPORT);
        if (result < 0)
            return pal(errno);
        result = name == exclusiveAddressUse ? result == 0 : result != 0;
        std::memcpy(value, &result, sizeof(result));
        return 0;
    }
    int nativeLevel, nativeName;
    if (!mapOption(level, name, nativeLevel, nativeName))
        return pal(ENOTSUP);
    int32_t size = *length;
    int32_t error = SystemNative_GetRawSockOpt(fd, nativeLevel, nativeName, value, &size);
    if (error)
        return error;
    if (level == 0 && name == ipDontFragment)
        convertFragmentOption(value, size, false);
    if (level == socketLevel && name == optionType)
    {
        if (size != sizeof(int32_t))
            return pal(ENOTSUP);
        int32_t type;
        std::memcpy(&type, value, sizeof(type));
        type = translate(types, type, false);
        if (type < 0)
            return pal(ENOTSUP);
        std::memcpy(value, &type, sizeof(type));
    }
    *length = size;
    return 0;
}

extern "C" int32_t SystemNative_SetSockOpt(intptr_t fd, int32_t level, int32_t name,
                                          uint8_t* value, int32_t length)
{
    if (!value || length < 0)
        return pal(EFAULT);
    if (level == socketLevel && (name == exclusiveAddressUse || name == reuseAddress))
    {
        if (length != sizeof(int32_t))
            return pal(EINVAL);
        int32_t enabled;
        std::memcpy(&enabled, value, sizeof(enabled));
        if (name == exclusiveAddressUse)
        {
            if (enabled != 0 && enabled != 1)
                return pal(EINVAL);
            enabled = !enabled;
        }
        if (setsockopt(fd, SOL_SOCKET, SO_REUSEPORT, &enabled, sizeof(enabled)) != 0)
            return pal(errno);
        return status(setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &enabled, sizeof(enabled)));
    }
    int nativeLevel, nativeName;
    if (!mapOption(level, name, nativeLevel, nativeName))
        return pal(ENOTSUP);
    if (level == 0 && name == ipDontFragment)
        convertFragmentOption(value, length, true);
    return SystemNative_SetRawSockOpt(fd, nativeLevel, nativeName, value, length);
}

// This descriptor probe is a libc-style API. Managed code reads errno on -1.
extern "C" int32_t SystemNative_FcntlGetFD(intptr_t fd)
{
    int result;
    do result = fcntl(fd, F_GETFD);
    while (result < 0 && errno == EINTR);
    return result;
}

namespace
{
struct Multicast4
{
    uint32_t group;
    uint32_t local;
    int32_t index;
    int32_t padding;
};

struct Multicast6
{
    Dn2CppIPAddress group;
    int32_t index;
    int32_t padding;
};

static_assert(sizeof(Multicast4) == 16 && sizeof(Multicast6) == 32, "System.Native multicast options");
const int multicast4[] = {IP_ADD_MEMBERSHIP, IP_DROP_MEMBERSHIP, IP_MULTICAST_IF};
const int multicast6[] = {IPV6_ADD_MEMBERSHIP, IPV6_DROP_MEMBERSHIP, IPV6_MULTICAST_IF};
} // namespace

extern "C" int32_t SystemNative_GetIPv4MulticastOption(intptr_t fd, int32_t name, Multicast4* option)
{
    if (!option)
        return pal(EFAULT);
    if (name < 0 || name > 2)
        return pal(EINVAL);
    ip_mreqn request = {};
    socklen_t length = sizeof(request);
    if (getsockopt(fd, IPPROTO_IP, multicast4[name], &request, &length) < 0)
        return pal(errno);
    option->group = request.imr_multiaddr.s_addr;
    option->local = request.imr_address.s_addr;
    option->index = request.imr_ifindex;
    option->padding = 0;
    return 0;
}

extern "C" int32_t SystemNative_SetIPv4MulticastOption(intptr_t fd, int32_t name, Multicast4* option)
{
    if (!option)
        return pal(EFAULT);
    if (name < 0 || name > 2)
        return pal(EINVAL);
    ip_mreqn request = {};
    request.imr_multiaddr.s_addr = option->group;
    request.imr_address.s_addr = option->local;
    request.imr_ifindex = option->index;
    return status(setsockopt(fd, IPPROTO_IP, multicast4[name], &request, sizeof(request)));
}

extern "C" int32_t SystemNative_GetIPv6MulticastOption(intptr_t fd, int32_t name, Multicast6* option)
{
    if (!option)
        return pal(EFAULT);
    if (name < 0 || name > 2)
        return pal(EINVAL);
    ipv6_mreq request = {};
    socklen_t length = sizeof(request);
    if (getsockopt(fd, IPPROTO_IPV6, multicast6[name], &request, &length) < 0)
        return pal(errno);
    std::memcpy(option->group.address, &request.ipv6mr_multiaddr, sizeof(option->group.address));
    option->index = static_cast<int32_t>(request.ipv6mr_interface);
    return 0;
}

extern "C" int32_t SystemNative_SetIPv6MulticastOption(intptr_t fd, int32_t name, Multicast6* option)
{
    if (!option)
        return pal(EFAULT);
    if (name < 0 || name > 2)
        return pal(EINVAL);
    ipv6_mreq request = {};
    std::memcpy(&request.ipv6mr_multiaddr, option->group.address, sizeof(option->group.address));
    request.ipv6mr_interface = option->index;
    return status(setsockopt(fd, IPPROTO_IPV6, multicast6[name], &request, sizeof(request)));
}

extern "C" int32_t SystemNative_PlatformSupportsDualModeIPv4PacketInfo()
{
    // Linux delivers IP_PKTINFO on dual-mode IPv6 sockets.
    return 1;
}

namespace
{
int messageFlags(int32_t flags)
{
    static const Mapping masks[] = {
        {0x0001, MSG_OOB}, {0x0002, MSG_PEEK}, {0x0004, MSG_DONTROUTE},
        {0x0100, MSG_TRUNC}, {0x0200, MSG_CTRUNC}, {0x1000, MSG_DONTWAIT}, {0x2000, MSG_ERRQUEUE}
    };
    int native = 0;
    for (const Mapping& flag : masks)
    {
        if (flags & flag.managed)
        {
            flags &= ~flag.managed;
            native |= flag.native;
        }
    }
    return flags == 0 ? native : -1;
}

int32_t returnedFlags(int flags)
{
    return ((flags & MSG_OOB) ? 0x0001 : 0) | ((flags & MSG_DONTROUTE) ? 0x0004 : 0)
        | ((flags & MSG_TRUNC) ? 0x0100 : 0) | ((flags & MSG_CTRUNC) ? 0x0200 : 0);
}

} // namespace

extern "C" int32_t SystemNative_Send(intptr_t fd, void* data, int32_t size, int32_t flags, int32_t* sent)
{
    if (!data || size < 0 || !sent)
        return pal(EFAULT);
    const int native = messageFlags(flags);
    if (native < 0)
        return pal(ENOTSUP);
    ssize_t result;
    do result = send(fd, data, size, native | MSG_NOSIGNAL);
    while (result < 0 && errno == EINTR);
    *sent = result < 0 ? 0 : static_cast<int32_t>(result);
    return result < 0 ? pal(errno) : 0;
}

extern "C" int32_t SystemNative_Receive(intptr_t fd, void* data, int32_t size, int32_t flags, int32_t* received)
{
    if (!data || size < 0 || !received)
        return pal(EFAULT);
    const int native = messageFlags(flags);
    if (native < 0)
        return pal(ENOTSUP);
    *received = 0;
    SocketOutput output;
    if (!output.prepare(data, size, (native & MSG_TRUNC) != 0))
        return pal(ENOMEM);
    ssize_t result;
    do result = recv(fd, output.data(), size, native);
    while (result < 0 && errno == EINTR);
    if (result < 0)
        return pal(errno);
    output.commit(result);
    *received = static_cast<int32_t>(result);
    return 0;
}

namespace
{
int32_t transferMessage(int fd, SocketMessage* msg, int32_t flags, int64_t* bytes, bool receive)
{
    if (!msg || !bytes || msg->addressLength < 0 || msg->controlLength < 0 || msg->vectorCount < 0)
        return pal(EFAULT);
    const int native = messageFlags(flags);
    if (native < 0)
        return pal(ENOTSUP);
    *bytes = 0;
    msghdr header = {};
    header.msg_name = msg->address;
    header.msg_namelen = static_cast<socklen_t>(msg->addressLength);
    header.msg_iov = msg->vectors;
    header.msg_iovlen = msg->vectorCount;
    header.msg_control = msg->control;
    header.msg_controllen = msg->controlLength;
    // Only a stream may be split at IOV_MAX without changing its semantics.
    if (msg->vectorCount > IOV_MAX && socketOption(fd, SO_TYPE) == SOCK_STREAM)
        header.msg_iovlen = IOV_MAX;

    ssize_t result;
    if (!receive)
    {
        do result = sendmsg(fd, &header, native | MSG_NOSIGNAL);
        while (result < 0 && errno == EINTR);
        if (result < 0)
            return pal(errno);
        *bytes = result;
        return 0;
    }

    SocketOutput name, control;
    if (!name.prepare(msg->address, header.msg_namelen) || !control.prepare(msg->control, header.msg_controllen, true))
        return pal(ENOMEM);
    header.msg_name = name.data();
    header.msg_control = control.data();
    // Keep the managed iovecs unchanged, including partially filled and
    // truncated receives. Let the kernel reject oversized datagram vectors.
    SocketOutput localOutputs[4];
    iovec localVectors[4];
    SocketOutput* outputs = localOutputs;
    std::unique_ptr<SocketOutput[]> manyOutputs;
    std::unique_ptr<iovec[]> manyVectors;
    const size_t count = header.msg_iov && header.msg_iovlen <= IOV_MAX ? header.msg_iovlen : 0;
    if (count > 4)
    {
        manyOutputs.reset(new (std::nothrow) SocketOutput[count]);
        manyVectors.reset(new (std::nothrow) iovec[count]);
        if (!manyOutputs || !manyVectors)
            return pal(ENOMEM);
        outputs = manyOutputs.get();
        header.msg_iov = manyVectors.get();
    }
    else if (count)
        header.msg_iov = localVectors;
    for (size_t i = 0; i < count; ++i)
    {
        iovec segment;
        std::memcpy(&segment, msg->vectors + i, sizeof(segment));
        if (!outputs[i].prepare(segment.iov_base, segment.iov_len, (native & MSG_TRUNC) != 0))
            return pal(ENOMEM);
        header.msg_iov[i].iov_base = outputs[i].data();
        header.msg_iov[i].iov_len = segment.iov_len;
    }
    do result = recvmsg(fd, &header, native);
    while (result < 0 && errno == EINTR);
    msg->addressLength = std::min<int32_t>(header.msg_namelen, msg->addressLength);
    msg->controlLength = std::min<int32_t>(header.msg_controllen, msg->controlLength);
    msg->flags = returnedFlags(header.msg_flags);
    if (result < 0)
        return pal(errno);
    name.commit(msg->addressLength);
    control.commit(msg->controlLength);
    size_t remaining = static_cast<size_t>(result);
    for (size_t i = 0; i < count && remaining; ++i)
    {
        size_t written = std::min(header.msg_iov[i].iov_len, remaining);
        outputs[i].commit(written);
        remaining -= written;
    }
    *bytes = result;
    return 0;
}
} // namespace

extern "C" int32_t SystemNative_SendMessage(intptr_t fd, SocketMessage* msg, int32_t flags, int64_t* sent)
{
    return transferMessage(fd, msg, flags, sent, false);
}

extern "C" int32_t SystemNative_ReceiveMessage(intptr_t fd, SocketMessage* msg, int32_t flags, int64_t* received)
{
    return transferMessage(fd, msg, flags, received, true);
}

// Ping.CreatePingReplyForUnreachableHost consumes only the offender address.
// Keep ancillary storage local rather than returning a pointer into this stack.
extern "C" int32_t SystemNative_ReceiveSocketError(intptr_t fd, SocketMessage* message)
{
    if (!message || message->addressLength < 0 || (message->addressLength && !message->address))
        return pal(EFAULT);
    SocketMessage pending = *message;
    const int32_t capacity = message->addressLength;
    message->addressLength = 0;
    alignas(cmsghdr) uint8_t control[CMSG_SPACE(sizeof(sock_extended_err) + sizeof(sockaddr_storage))] = {};
    pending.control = control;
    pending.controlLength = sizeof(control);
    pending.address = nullptr;
    pending.addressLength = 0;
    uint8_t icmp[8];
    iovec fallback = {icmp, sizeof(icmp)};
    if (!pending.vectorCount || !pending.vectors)
    {
        pending.vectors = &fallback;
        pending.vectorCount = 1;
    }
    int64_t bytes;
    int32_t error = transferMessage(fd, &pending, 0x1000 | 0x2000, &bytes, true);
    if (error)
        return error;
    msghdr header = {};
    header.msg_control = control;
    header.msg_controllen = pending.controlLength;
    for (cmsghdr* cmsg = CMSG_FIRSTHDR(&header); cmsg; cmsg = CMSG_NXTHDR(&header, cmsg))
    {
        if (cmsg->cmsg_level != IPPROTO_IP || cmsg->cmsg_type != IP_RECVERR ||
            cmsg->cmsg_len < CMSG_LEN(sizeof(sock_extended_err) + sizeof(sockaddr_in)))
            continue;
        sock_extended_err extended;
        std::memcpy(&extended, CMSG_DATA(cmsg), sizeof(extended));
        if (extended.ee_origin != SO_EE_ORIGIN_ICMP)
            continue;
        message->addressLength = std::min<int32_t>(capacity, sizeof(sockaddr_in));
        if (message->addressLength)
            std::memcpy(message->address, CMSG_DATA(cmsg) + sizeof(extended), message->addressLength);
        break;
    }
    return 0;
}

#endif // __linux__
