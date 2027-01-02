#pragma once

#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
// iphlpapi.h includes this only for Vista targets. We need the layout
// and function types, never a static import of the Vista entry points.
#include <netioapi.h>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <new>

[[noreturn]] void dn2cpp_throw_platform_not_supported(const char* message);

namespace dn2cpp_xp
{
namespace network
{
// The .NET 11 System.Net.NetworkInformation interop layout, with the
// default Windows packing. XP's x86 unicast record has padding at the
// same offset as Vista's prefix byte, even when the Length values agree.
using Adapter = IP_ADAPTER_ADDRESSES_LH;
using Unicast = IP_ADAPTER_UNICAST_ADDRESS_LH;
static_assert(sizeof(IP_ADAPTER_ADDRESSES_XP) == offsetof(Adapter, TransmitLinkSpeed) &&
    offsetof(Adapter, ReceiveLinkSpeed) == 112 + 10 * sizeof(void*) &&
    sizeof(Adapter) >= 296 + 18 * sizeof(void*), "IpAdapterAddresses layout");
static_assert(offsetof(IP_ADAPTER_UNICAST_ADDRESS_XP, LeaseLifetime) + sizeof(ULONG) ==
    offsetof(Unicast, OnLinkPrefixLength) && offsetof(Unicast, OnLinkPrefixLength) == 32 + 3 * sizeof(void*) &&
    sizeof(Unicast) == 32 + 4 * sizeof(void*), "IpAdapterUnicastAddress layout");
static_assert(offsetof(MIB_IF_ROW2, InterfaceIndex) == 8 && offsetof(MIB_IF_ROW2, InOctets) == 1208 &&
    offsetof(MIB_IF_ROW2, OutOctets) == 1280 && offsetof(MIB_IF_ROW2, OutQLen) == 1344 &&
    sizeof(MIB_IF_ROW2) == 1352, "MibIfRow2 layout");

// TeredoHelper can release the table or cancel on a different thread.
// Require the whole lifetime contract before accepting a registration.
struct Notifications
{
    decltype(&::NotifyStableUnicastIpAddressTable) notify;
    decltype(&::FreeMibTable) release;
    decltype(&::CancelMibChangeNotify2) cancel;

    void require() const
    {
        if (!notify || !release || !cancel)
            dn2cpp_throw_platform_not_supported("Stable unicast address notifications require Windows Vista");
    }
};

// XP has no per-adapter configuration record for the software loopback.
// SystemIPv4InterfaceProperties only consumes the APIPA flags. The loopback
// address is stack-assigned and never configured through DHCP or APIPA.
template<class GetRow>
DWORD loopback_config(DWORD index, IP_PER_ADAPTER_INFO* dest, ULONG capacity, ULONG* size, GetRow getRow)
{
    MIB_IFROW row = {};
    row.dwIndex = index;
    DWORD error = getRow(&row);
    if (error) return error;
    if (row.dwType != IF_TYPE_SOFTWARE_LOOPBACK) return ERROR_NO_DATA;
    *size = sizeof(*dest);
    if (!dest || capacity < sizeof(*dest)) return ERROR_BUFFER_OVERFLOW;
    *dest = IP_PER_ADAPTER_INFO{};
    return ERROR_SUCCESS;
}

// SystemIPInterfaceStatistics and SystemIPv4InterfaceStatistics read
// only these counters. XP's DWORD snapshots wrap at 32 bits.
template<class GetRow>
DWORD counters(MIB_IF_ROW2* dest, GetRow getRow)
{
    if (!dest || dest->InterfaceLuid.Value || !dest->InterfaceIndex)
        dn2cpp_throw_platform_not_supported("XP interface counters require an interface index");
    MIB_IFROW src = {};
    src.dwIndex = dest->InterfaceIndex;
    DWORD error = getRow(&src);
    if (error) return error;
    dest->InOctets = src.dwInOctets;
    dest->InUcastPkts = src.dwInUcastPkts;
    dest->InNUcastPkts = src.dwInNUcastPkts;
    dest->InDiscards = src.dwInDiscards;
    dest->InErrors = src.dwInErrors;
    dest->InUnknownProtos = src.dwInUnknownProtos;
    dest->OutOctets = src.dwOutOctets;
    dest->OutUcastPkts = src.dwOutUcastPkts;
    dest->OutNUcastPkts = src.dwOutNUcastPkts;
    dest->OutDiscards = src.dwOutDiscards;
    dest->OutErrors = src.dwOutErrors;
    dest->OutQLen = src.dwOutQLen;
    return ERROR_SUCCESS;
}

// The caller owns one buffer. Allocate new, aligned nodes from its
// beginning. The original XP records and their pointees stay at the end.
struct NeedSpace {};
struct Buffer
{
    BYTE* cursor;
    size_t remaining;

    template<class T> T* make()
    {
        constexpr size_t bytes = (sizeof(T) + 7) & ~size_t(7);
        if (bytes > remaining) throw NeedSpace{};
        T* node = new (cursor) T();
        cursor += bytes;
        remaining -= bytes;
        return node;
    }
};

inline BYTE prefix(const MIB_IPADDRTABLE* table, DWORD index, const SOCKET_ADDRESS& address)
{
    if (!address.lpSockaddr || address.iSockaddrLength != sizeof(sockaddr_in) ||
        address.lpSockaddr->sa_family != AF_INET)
        dn2cpp_throw_platform_not_supported("XP interface reporting requires IPv4 unicast addresses");
    DWORD ip = reinterpret_cast<const sockaddr_in*>(address.lpSockaddr)->sin_addr.s_addr;
    const DWORD* mask = nullptr;
    for (DWORD i = 0; table && i < table->dwNumEntries; ++i)
    {
        const auto& row = table->table[i];
        if (row.dwIndex != index || row.dwAddr != ip || (row.wType & MIB_IPADDR_DELETED)) continue;
        if (mask && *mask != row.dwMask)
            dn2cpp_throw_platform_not_supported("Ambiguous XP IPv4 subnet mask");
        mask = &row.dwMask;
    }
    if (!mask) dn2cpp_throw_platform_not_supported("No matching XP IPv4 subnet mask");

    // dwMask is in network byte order. A real /0 is distinct from no match.
    const BYTE* bytes = reinterpret_cast<const BYTE*>(mask);
    BYTE bits = 0;
    for (unsigned i = 0; i < 32; ++i)
    {
        if (!(bytes[i / 8] & (0x80 >> (i % 8)))) continue;
        if (i != bits) dn2cpp_throw_platform_not_supported("Non-contiguous XP IPv4 subnet mask");
        ++bits;
    }
    return bits;
}

// IP_ADDR_STRING uses a fixed 16-byte dotted-decimal field. An empty
// string or INADDR_ANY denotes an unconfigured server or gateway.
inline sockaddr* server(Buffer& buffer, const IP_ADDRESS_STRING& field)
{
    const char* p = field.String;
    if (!*p) return nullptr;
    BYTE bytes[4];
    for (int i = 0; i < 4; ++i)
    {
        unsigned octet = 0;
        const char* start = p;
        while (p - start < 3 && *p >= '0' && *p <= '9')
            octet = octet * 10 + (*p++ - '0');
        if (p == start || octet > 255 || *p++ != (i == 3 ? '\0' : '.'))
            dn2cpp_throw_platform_not_supported("Invalid XP IPv4 server address");
        bytes[i] = static_cast<BYTE>(octet);
    }
    if (!(bytes[0] | bytes[1] | bytes[2] | bytes[3])) return nullptr;
    auto value = buffer.make<sockaddr_in>();
    value->sin_family = AF_INET;
    std::memcpy(&value->sin_addr, bytes, sizeof(bytes));
    return reinterpret_cast<sockaddr*>(value);
}

template<class T>
T** servers(Buffer& buffer, T** next, const IP_ADDR_STRING* addresses)
{
    for (; addresses; addresses = addresses->Next)
    {
        auto ip = server(buffer, addresses->IpAddress);
        if (!ip) continue;
        auto node = buffer.make<T>();
        node->Length = sizeof(T);
        node->Address = {ip, sizeof(sockaddr_in)};
        *next = node;
        next = &node->Next;
    }
    return next;
}

inline void configuration(Buffer& buffer, Adapter& dest, const IP_ADAPTER_INFO* info)
{
    // GetAdaptersInfo omits the software loopback. For other adapters
    // require both identities to match across the independent snapshots.
    // Follow Next: the trailing time_t fields can differ in size on x86.
    if (dest.IfType == IF_TYPE_SOFTWARE_LOOPBACK) return;
    while (info && (info->Index != dest.IfIndex ||
        _strnicmp(info->AdapterName, dest.AdapterName, sizeof(info->AdapterName))))
        info = info->Next;
    if (!info) dn2cpp_throw_platform_not_supported("Missing XP IPv4 adapter configuration");
    servers(buffer, &dest.FirstGatewayAddress, &info->GatewayList);
    if (info->HaveWins)
    {
        auto tail = servers(buffer, &dest.FirstWinsServerAddress, &info->PrimaryWinsServer);
        servers(buffer, tail, &info->SecondaryWinsServer);
        if (!dest.FirstWinsServerAddress)
            dn2cpp_throw_platform_not_supported("Missing XP WINS server addresses");
    }
    if (info->DhcpEnabled)
    {
        dest.Flags |= IP_ADAPTER_DHCP_ENABLED;
        if (info->DhcpServer.Next)
            dn2cpp_throw_platform_not_supported("Multiple XP DHCP servers on one interface");
        if (auto ip = server(buffer, info->DhcpServer.IpAddress))
            dest.Dhcpv4Server = {ip, sizeof(sockaddr_in)};
    }
    else dest.Flags &= ~IP_ADAPTER_DHCP_ENABLED;
}

// Only the framework's IPv4-bound adapter view can be reconstructed.
// XP has no equivalent of Vista's IPv6 gateway or full NDIS enumeration.
template<class GetRow>
DWORD project(Buffer buffer, const IP_ADAPTER_ADDRESSES_XP* src, const IP_ADAPTER_INFO* info,
    const MIB_IPADDRTABLE* masks, GetRow getRow)
{
    if (!src) return ERROR_NO_DATA;
    Adapter* last = nullptr;
    for (; src; src = src->Next)
    {
        if (src->Length != sizeof(*src) || !src->AdapterName ||
            src->PhysicalAddressLength > sizeof(src->PhysicalAddress))
            dn2cpp_throw_platform_not_supported("Unsupported XP network adapter layout");
        if (!src->IfIndex || src->Ipv6IfIndex || (src->Flags & IP_ADAPTER_IPV6_ENABLED))
            dn2cpp_throw_platform_not_supported("XP interface reporting requires IPv4-only adapters");

        MIB_IFROW row = {};
        row.dwIndex = src->IfIndex;
        DWORD error = getRow(&row);
        if (error) return error;
        auto dest = buffer.make<Adapter>();
        std::memcpy(dest, src, sizeof(*src));
        dest->Length = sizeof(*dest);
        dest->Next = nullptr;
        if (last) last->Next = dest;
        last = dest;
        dest->ReceiveLinkSpeed = row.dwSpeed;
        dest->Flags |= IP_ADAPTER_IPV4_ENABLED;
        configuration(buffer, *dest, info);

        auto tail = &dest->FirstUnicastAddress;
        for (auto p = src->FirstUnicastAddress; p; p = p->Next)
        {
            constexpr size_t fields = offsetof(Unicast, OnLinkPrefixLength);
            if (p->Length < fields)
                dn2cpp_throw_platform_not_supported("Incomplete XP unicast address");
            auto address = buffer.make<Unicast>();
            std::memcpy(address, p, fields);
            address->Length = sizeof(*address);
            address->OnLinkPrefixLength = prefix(masks, src->IfIndex, p->Address);
            *tail = address;
            tail = &address->Next;
        }
        *tail = nullptr;
    }
    return ERROR_SUCCESS;
}
}
}
