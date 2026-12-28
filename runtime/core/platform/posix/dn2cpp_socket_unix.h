#pragma once

// System.Net.AddressFamily values from .NET 11 System.Native pal_networking.h.
// Copyright (c) .NET Foundation and Contributors.
// MIT license in src/WindAOT/notices/DOTNET-FOUNDATION-LICENSE.txt.
#if defined(__linux__)
#include <cstddef>
#include <cstdint>
#include <sys/uio.h>
#include <sys/socket.h>

static inline int dn2cpp_native_socket_family(int32_t family)
{
    switch (family)
    {
        case 0: return AF_UNSPEC;
        case 1: return AF_UNIX;
        case 2: return AF_INET;
        case 23: return AF_INET6;
        case 65536: return AF_PACKET;
        case 65537: return AF_CAN;
        default: return -1;
    }
}

static inline int32_t dn2cpp_pal_socket_family(int family)
{
    switch (family)
    {
        case AF_UNSPEC: return 0;
        case AF_UNIX: return 1;
        case AF_INET: return 2;
        case AF_INET6: return 23;
        case AF_PACKET: return 65536;
        case AF_CAN: return 65537;
        default: return -1;
    }
}

struct SocketMessage
{
    uint8_t* address;
    iovec* vectors;
    uint8_t* control;
    int32_t addressLength;
    int32_t vectorCount;
    int32_t controlLength;
    int32_t flags;
};
static_assert(sizeof(iovec) == 2 * sizeof(void*) && offsetof(iovec, iov_len) == sizeof(void*),
              "System.Native IOVector");
static_assert(sizeof(SocketMessage) == 3 * sizeof(void*) + 16
              && offsetof(SocketMessage, addressLength) == 3 * sizeof(void*), "System.Native MessageHeader");
#endif
