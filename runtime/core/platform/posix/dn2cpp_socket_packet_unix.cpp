// Socket ancillary data ABI from .NET 11 System.Native pal_networking.{c,h},
// dotnet/dotnet d203efbcc95e6e682202de9bfe890a1bfd20a3f9.
// Copyright (c) .NET Foundation and Contributors. MIT (DOTNET-FOUNDATION-LICENSE.txt).
#if defined(__linux__)
#include "dn2cpp_socket_unix.h"
#include "dn2cpp_ip_address_unix.h"
#include "platform/dn2cpp_unix_errno.h"

#include <cstring>
#include <netinet/in.h>

namespace
{
struct PacketInformation
{
    Dn2CppIPAddress address;
    int32_t index;
    int32_t padding;
};
static_assert(offsetof(PacketInformation, index) == 24 && sizeof(PacketInformation) == 32,
              "System.Native IPPacketInformation");
}

extern "C"
{
int32_t SystemNative_GetControlMessageBufferSize(int32_t ipv4, int32_t ipv6)
{
    return static_cast<int32_t>((ipv4 ? CMSG_SPACE(sizeof(in_pktinfo)) : 0)
        + (ipv6 ? CMSG_SPACE(sizeof(in6_pktinfo)) : 0));
}

int32_t SystemNative_TryGetIPPacketInformation(const SocketMessage* message, int32_t ipv4, PacketInformation* info)
{
    if (!message || !info || !message->control || message->controlLength <= 0) return 0;
    const uint8_t* next = message->control;
    size_t remaining = static_cast<size_t>(message->controlLength);
    // The managed control span may be unaligned. Read native-endian lengths
    // and interface indices via memcpy, leaving network addresses as bytes.
    while (remaining >= CMSG_LEN(0))
    {
        cmsghdr header;
        std::memcpy(&header, next, sizeof(header));
        if (header.cmsg_len < CMSG_LEN(0) || header.cmsg_len > remaining) break;
        size_t size = header.cmsg_len - CMSG_LEN(0);
        const uint8_t* data = next + CMSG_LEN(0);
        if (ipv4 && header.cmsg_level == IPPROTO_IP && header.cmsg_type == IP_PKTINFO)
        {
            if (size < sizeof(in_pktinfo)) return 0;
            in_pktinfo packet;
            std::memcpy(&packet, data, sizeof(packet));
            std::memcpy(info->address.address, &packet.ipi_addr, sizeof(packet.ipi_addr));
            info->index = packet.ipi_ifindex;
            return 1;
        }
        if (!ipv4 && header.cmsg_level == IPPROTO_IPV6 && header.cmsg_type == IPV6_PKTINFO)
        {
            if (size < sizeof(in6_pktinfo)) return 0;
            in6_pktinfo packet;
            std::memcpy(&packet, data, sizeof(packet));
            std::memcpy(info->address.address, &packet.ipi6_addr, sizeof(packet.ipi6_addr));
            info->address.isIPv6 = 1;
            info->index = static_cast<int32_t>(packet.ipi6_ifindex);
            return 1;
        }
        size_t advance = CMSG_SPACE(size);
        if (advance > remaining) break;
        next += advance;
        remaining -= advance;
    }
    return 0;
}

// Socket.Select in the Unix BCL uses SystemNative_Poll on Linux. Its distinct
// Darwin descriptor-array entry point returns ENOTSUP on Linux in System.Native.
int32_t SystemNative_Select(int*, int, int*, int, int*, int, int32_t, int, int*)
{
    return dn2cpp_pal_error_from_platform(ENOTSUP);
}
}
#endif
