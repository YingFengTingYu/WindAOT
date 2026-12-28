// Linux socket address ABI adapted from .NET 11.0.1
// dotnet/dotnet d203efbcc95e6e682202de9bfe890a1bfd20a3f9,
// src/runtime/src/native/libs/System.Native/pal_networking.{c,h}.
// Copyright (c) .NET Foundation and Contributors. MIT (DOTNET-FOUNDATION-LICENSE.txt).
#if defined(__linux__)
#include "platform/dn2cpp_unix_errno.h"

#include <cstddef>
#include <cstring>
#include <netinet/in.h>
#include <sys/socket.h>

namespace
{
// SocketAddress can be a slice of a managed byte array with no alignment guarantee.
static_assert(offsetof(sockaddr, sa_family) == 0 && offsetof(sockaddr_in, sin_family) == 0 &&
              offsetof(sockaddr_in6, sin6_family) == 0, "Linux sockaddr family offset");
static_assert(offsetof(sockaddr_in, sin_port) == offsetof(sockaddr_in6, sin6_port), "Linux port offset");
static_assert(sizeof(in_addr) == 4 && sizeof(in6_addr) == 16, "IP address sizes");

sa_family_t socket_family(const uint8_t* address)
{
    sa_family_t family;
    std::memcpy(&family, address, sizeof(family));
    return family;
}

int32_t check_port(const uint8_t* address, int32_t length)
{
    if (!address || length < static_cast<int32_t>(sizeof(sa_family_t))) return dn2cpp_pal_error_from_platform(EFAULT);
    switch (socket_family(address))
    {
        case AF_INET:
            return length >= static_cast<int32_t>(sizeof(sockaddr_in)) ? 0 : dn2cpp_pal_error_from_platform(EFAULT);
        case AF_INET6:
            return length >= static_cast<int32_t>(sizeof(sockaddr_in6)) ? 0 : dn2cpp_pal_error_from_platform(EFAULT);
        default:
            return dn2cpp_pal_error_from_platform(EAFNOSUPPORT);
    }
}
}

extern "C" {
int32_t SystemNative_GetPort(const uint8_t* socketAddress, int32_t length, uint16_t* port)
{
    if (!port) return dn2cpp_pal_error_from_platform(EFAULT);
    int32_t error = check_port(socketAddress, length);
    if (error) return error;
    uint16_t value;
    std::memcpy(&value, socketAddress + offsetof(sockaddr_in, sin_port), sizeof(value));
    *port = ntohs(value);
    return 0;
}

int32_t SystemNative_SetPort(uint8_t* socketAddress, int32_t length, uint16_t port)
{
    int32_t error = check_port(socketAddress, length);
    if (error) return error;
    uint16_t value = htons(port);
    std::memcpy(socketAddress + offsetof(sockaddr_in, sin_port), &value, sizeof(value));
    return 0;
}

// Unlike port numbers, address bytes are already in network order.
int32_t SystemNative_GetIPv4Address(const uint8_t* socketAddress, int32_t length, uint32_t* address)
{
    if (!socketAddress || !address || length < static_cast<int32_t>(sizeof(sockaddr_in)))
        return dn2cpp_pal_error_from_platform(EFAULT);
    if (socket_family(socketAddress) != AF_INET) return dn2cpp_pal_error_from_platform(EINVAL);
    std::memmove(address, socketAddress + offsetof(sockaddr_in, sin_addr), sizeof(in_addr));
    return 0;
}

int32_t SystemNative_SetIPv4Address(uint8_t* socketAddress, int32_t length, uint32_t address)
{
    if (!socketAddress || length < static_cast<int32_t>(sizeof(sockaddr_in)))
        return dn2cpp_pal_error_from_platform(EFAULT);
    if (socket_family(socketAddress) != AF_INET) return dn2cpp_pal_error_from_platform(EINVAL);
    std::memcpy(socketAddress + offsetof(sockaddr_in, sin_addr), &address, sizeof(in_addr));
    return 0;
}

int32_t SystemNative_GetIPv6Address(const uint8_t* socketAddress, int32_t length, uint8_t* address,
                                    int32_t addressLength, uint32_t* scopeId)
{
    if (!socketAddress || !address || !scopeId || length < static_cast<int32_t>(sizeof(sockaddr_in6)) ||
        addressLength < static_cast<int32_t>(sizeof(in6_addr)))
        return dn2cpp_pal_error_from_platform(EFAULT);
    if (socket_family(socketAddress) != AF_INET6) return dn2cpp_pal_error_from_platform(EINVAL);
    std::memmove(address, socketAddress + offsetof(sockaddr_in6, sin6_addr), sizeof(in6_addr));
    std::memmove(scopeId, socketAddress + offsetof(sockaddr_in6, sin6_scope_id), sizeof(*scopeId));
    return 0;
}

int32_t SystemNative_SetIPv6Address(uint8_t* socketAddress, int32_t length, uint8_t* address,
                                    int32_t addressLength, uint32_t scopeId)
{
    if (!socketAddress || !address || length < static_cast<int32_t>(sizeof(sockaddr_in6)) ||
        addressLength < static_cast<int32_t>(sizeof(in6_addr)))
        return dn2cpp_pal_error_from_platform(EFAULT);
    if (socket_family(socketAddress) != AF_INET6) return dn2cpp_pal_error_from_platform(EINVAL);
    std::memmove(socketAddress + offsetof(sockaddr_in6, sin6_addr), address, sizeof(in6_addr));
    std::memset(socketAddress + offsetof(sockaddr_in6, sin6_flowinfo), 0, sizeof(uint32_t));
    std::memcpy(socketAddress + offsetof(sockaddr_in6, sin6_scope_id), &scopeId, sizeof(scopeId));
    return 0;
}
}
#endif
