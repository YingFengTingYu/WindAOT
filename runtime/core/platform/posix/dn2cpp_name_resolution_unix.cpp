// Linux host entry ABI and name resolution adapted from .NET 11.0.1
// dotnet/dotnet d203efbcc95e6e682202de9bfe890a1bfd20a3f9,
// src/runtime/src/native/libs/System.Native/pal_networking.{c,h}.
// Copyright (c) .NET Foundation and Contributors. MIT (DOTNET-FOUNDATION-LICENSE.txt).
#if defined(__linux__)
#include "platform/posix/dn2cpp_ip_address_unix.h"
#include "platform/posix/dn2cpp_socket_unix.h"

#include <cstddef>
#include <cerrno>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <limits.h>
#include <netdb.h>
#include <netinet/in.h>
#include <strings.h>
#include <sys/socket.h>
#include <sys/utsname.h>
#include <unistd.h>
#if !defined(__ANDROID__) || __ANDROID_API__ >= 24
#include <ifaddrs.h>
#include <net/if.h>
#define DN2CPP_DNS_HAS_IFADDRS 1
#endif

namespace
{
struct HostEntry
{
    uint8_t* canonicalName;
    uint8_t** aliases;
    Dn2CppIPAddress* addresses;
    int32_t count;
};
static_assert(sizeof(HostEntry) == 4 * sizeof(void*) && offsetof(HostEntry, count) == 3 * sizeof(void*),
              "Interop.Sys.HostEntry");

// Interop.Sys.GetAddrInfoErrorFlags uses its own values, independent of errno.
constexpr int32_t FamilyError = 4, BadArgument = 6, OutOfMemory = 8;

int32_t name_error(int error)
{
    switch (error)
    {
        case 0: return 0;
        case EAI_AGAIN: return 1;
        case EAI_BADFLAGS: return 2;
        case EAI_FAIL: return 3;
        case EAI_FAMILY: return FamilyError;
#if defined(EAI_NODATA) && EAI_NODATA != EAI_NONAME
        case EAI_NODATA:
#endif
        case EAI_NONAME: return 5;
        case EAI_MEMORY: return OutOfMemory;
        case EAI_SYSTEM: return 9;
        default: return -1;
    }
}

bool is_ip(int family)
{
    return family == AF_INET || family == AF_INET6;
}

void copy_ip(const sockaddr* address, Dn2CppIPAddress& result)
{
    if (address->sa_family == AF_INET6)
    {
        const auto* v6 = reinterpret_cast<const sockaddr_in6*>(address);
        std::memcpy(result.address, &v6->sin6_addr, sizeof(v6->sin6_addr));
        result.isIPv6 = 1;
        result.scopeId = v6->sin6_scope_id;
    }
    else
    {
        const auto* v4 = reinterpret_cast<const sockaddr_in*>(address);
        std::memcpy(result.address, &v4->sin_addr, sizeof(v4->sin_addr));
    }
}

#ifdef DN2CPP_DNS_HAS_IFADDRS
bool eligible(const ifaddrs& item, int family)
{
    return item.ifa_addr && (item.ifa_flags & IFF_UP) && is_ip(item.ifa_addr->sa_family) &&
           (family == AF_UNSPEC || family == item.ifa_addr->sa_family);
}
#endif

struct Lookup
{
    addrinfo* info;
#ifdef DN2CPP_DNS_HAS_IFADDRS
    ifaddrs* interfaces;
#endif
    ~Lookup()
    {
        if (info) ::freeaddrinfo(info);
#ifdef DN2CPP_DNS_HAS_IFADDRS
        if (interfaces) ::freeifaddrs(interfaces);
#endif
    }
};
}

extern "C" {
int32_t SystemNative_GetDomainName(uint8_t* name, int32_t length)
{
    if (!name || length <= 0)
    {
        errno = EINVAL;
        return -1;
    }
#if defined(__ANDROID__)
    struct utsname value;
    if (::uname(&value) < 0) return -1;
    size_t bytes = std::strlen(value.domainname) + 1;
    if (bytes > static_cast<size_t>(length))
    {
        errno = EINVAL;
        return -1;
    }
    std::memcpy(name, value.domainname, bytes);
    return 0;
#else
    return ::getdomainname(reinterpret_cast<char*>(name), static_cast<size_t>(length));
#endif
}

void SystemNative_FreeHostEntry(HostEntry* entry)
{
    if (!entry) return;
    std::free(entry->canonicalName);
    std::free(entry->addresses);
    entry->canonicalName = nullptr;
    entry->addresses = nullptr;
    entry->count = 0;
}

int32_t SystemNative_GetHostEntryForName(const uint8_t* address, int32_t addressFamily, HostEntry* entry)
{
    if (!address || !entry) return BadArgument;
    addrinfo hints = {};
    hints.ai_family = dn2cpp_native_socket_family(addressFamily);
    if (hints.ai_family < 0) return FamilyError;
    hints.ai_flags = AI_CANONNAME;

    const auto* host = reinterpret_cast<const char*>(address);
    addrinfo* info = nullptr;
    int error = ::getaddrinfo(host, nullptr, &hints, &info);
    if (error) return name_error(error);

    Lookup lookup = {};
    lookup.info = info;
    *entry = HostEntry{};
    size_t capacity = 0;
    const char* canonical = nullptr;
    for (const addrinfo* ai = info; ai; ai = ai->ai_next)
    {
        if (!canonical) canonical = ai->ai_canonname;
        if (is_ip(ai->ai_family)) ++capacity;
    }

#ifdef DN2CPP_DNS_HAS_IFADDRS
    // For the machine's own name, append active local interfaces. Suppress
    // loopback interfaces only for families with a non-loopback alternative.
    char local[_POSIX_HOST_NAME_MAX] = {};
    bool hasV4 = false, hasV6 = false;
    if (::gethostname(local, sizeof(local)) == 0 && ::strcasecmp(local, host) == 0)
    {
        ifaddrs* interfaces = nullptr;
        if (::getifaddrs(&interfaces) == 0) lookup.interfaces = interfaces;
        for (const ifaddrs* it = lookup.interfaces; it; it = it->ifa_next)
        {
            if (!eligible(*it, hints.ai_family)) continue;
            ++capacity;
            if (!(it->ifa_flags & IFF_LOOPBACK))
            {
                if (it->ifa_addr->sa_family == AF_INET) hasV4 = true;
                else hasV6 = true;
            }
        }
    }
#endif
    if (capacity > INT32_MAX || capacity > SIZE_MAX / sizeof(Dn2CppIPAddress)) return OutOfMemory;
    if (canonical)
    {
        entry->canonicalName = reinterpret_cast<uint8_t*>(::strdup(canonical));
        if (!entry->canonicalName) return OutOfMemory;
    }
    if (!capacity) return 0;
    entry->addresses = static_cast<Dn2CppIPAddress*>(std::calloc(capacity, sizeof(Dn2CppIPAddress)));
    if (!entry->addresses)
    {
        SystemNative_FreeHostEntry(entry);
        return OutOfMemory;
    }

    // Keep getaddrinfo order and duplicates; the managed layer filters them.
    for (const addrinfo* ai = info; ai; ai = ai->ai_next)
        if (is_ip(ai->ai_family)) copy_ip(ai->ai_addr, entry->addresses[entry->count++]);

#ifdef DN2CPP_DNS_HAS_IFADDRS
    for (const ifaddrs* it = lookup.interfaces; it; it = it->ifa_next)
    {
        if (!eligible(*it, hints.ai_family)) continue;
        if ((it->ifa_flags & IFF_LOOPBACK) && (it->ifa_addr->sa_family == AF_INET ? hasV4 : hasV6)) continue;
        copy_ip(it->ifa_addr, entry->addresses[entry->count++]);
    }
#endif
    return 0;
}

int32_t SystemNative_GetNameInfo(const uint8_t* address, int32_t length, int8_t isIPv6,
                                 uint8_t* host, int32_t hostLength, uint8_t* service,
                                 int32_t serviceLength, int32_t flags)
{
    if (!address || length != (isIPv6 ? 16 : 4) || hostLength < 0 || serviceLength < 0)
        return BadArgument;
    int nativeFlags = 0;
    if (flags & 1) nativeFlags |= NI_NAMEREQD;
    if (flags & 2) nativeFlags |= NI_NUMERICHOST;

    sockaddr_in v4 = {};
    sockaddr_in6 v6 = {};
    if (isIPv6)
    {
        v6.sin6_family = AF_INET6;
        std::memcpy(&v6.sin6_addr, address, sizeof(v6.sin6_addr));
    }
    else
    {
        v4.sin_family = AF_INET;
        std::memcpy(&v4.sin_addr, address, sizeof(v4.sin_addr));
    }
    const sockaddr* sa = isIPv6 ? reinterpret_cast<const sockaddr*>(&v6) : reinterpret_cast<const sockaddr*>(&v4);
    return name_error(::getnameinfo(sa, isIPv6 ? sizeof(v6) : sizeof(v4),
                                     reinterpret_cast<char*>(host), static_cast<socklen_t>(hostLength),
                                     reinterpret_cast<char*>(service), static_cast<socklen_t>(serviceLength), nativeFlags));
}
}
#endif
