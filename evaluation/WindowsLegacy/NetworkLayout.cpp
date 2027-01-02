// Exercise the XP-to-.NET 11 projection entirely in memory, on x86 and x64.
#include "../../runtime/core/platform/windows/dn2cpp_xp_network.h"
#include <cstdio>
#include <cstdlib>

using namespace dn2cpp_xp::network;
using Notifications = dn2cpp_desktop::AddressNotifications;

struct Unsupported {};
[[noreturn]] void dn2cpp_throw_platform_not_supported(const char*) { throw Unsupported{}; }

template<class Test> bool rejects(Test test)
{
    try { test(); }
    catch (const Unsupported&) { return true; }
    return false;
}

// These are markers only. No callback or IP Helper function should run.
DWORD WINAPI notify(ADDRESS_FAMILY, PMIB_UNICASTIPADDRESS_TABLE*,
    PSTABLE_UNICAST_IPADDRESS_TABLE_CALLBACK, PVOID, HANDLE*) { std::abort(); }
void WINAPI release(PVOID) { std::abort(); }
DWORD WINAPI cancel(HANDLE) { std::abort(); }

static int outstanding;
static DWORD registration, cancellation;
static bool early;
void dn2cpp_native_task_join() { ++outstanding; }
void dn2cpp_native_task_leave() { if (--outstanding < 0) std::abort(); }
DWORD WINAPI end_notification(HANDLE)
{
    if (!outstanding) std::abort();
    return cancellation;
}
DWORD WINAPI begin_notification(ADDRESS_FAMILY, PMIB_UNICASTIPADDRESS_TABLE*,
    PSTABLE_UNICAST_IPADDRESS_TABLE_CALLBACK, PVOID context, HANDLE*)
{
    if (!outstanding) std::abort();
    if (early) static_cast<const Notifications*>(context)->stop(nullptr);
    return registration;
}

DWORD ip(const SOCKET_ADDRESS& socket)
{
    if (!socket.lpSockaddr || socket.iSockaddrLength != sizeof(sockaddr_in) ||
        socket.lpSockaddr->sa_family != AF_INET) return 0;
    return reinterpret_cast<const sockaddr_in*>(socket.lpSockaddr)->sin_addr.s_addr;
}

int main()
{
    // The XP records are non-contiguous. Only new nodes may be written
    // into the first half, and all address pointers must remain valid.
    alignas(8) BYTE memory[8192] = {};
    Buffer out{memory, 4096};
    Buffer raw{memory + 4096, 4096};
    std::memset(out.cursor, 0xa5, out.remaining);
    auto nic = raw.make<IP_ADAPTER_ADDRESSES_XP>();
    auto info = raw.make<IP_ADAPTER_INFO>();
    auto loop = raw.make<IP_ADAPTER_ADDRESSES_XP>();
    nic->Length = loop->Length = sizeof(*nic);
    nic->Next = loop;
    nic->IfIndex = info->Index = 42;
    nic->IfType = IF_TYPE_ETHERNET_CSMACD;
    nic->Mtu = 1500;
    nic->Flags = IP_ADAPTER_DDNS_ENABLED;
    nic->OperStatus = IfOperStatusUp;
    nic->AdapterName = reinterpret_cast<char*>(raw.make<uint64_t>());
    std::memcpy(nic->AdapterName, "Wired", 6);
    std::memcpy(info->AdapterName, "WIRED", 6);
    loop->IfType = IF_TYPE_SOFTWARE_LOOPBACK;
    loop->IfIndex = 1;
    loop->AdapterName = reinterpret_cast<char*>(raw.make<uint64_t>());
    std::memcpy(loop->AdapterName, "Loop", 5);
    info->DhcpEnabled = info->HaveWins = TRUE;
    info->DhcpServer.IpAddress = {"192.0.2.3"};
    info->PrimaryWinsServer.IpAddress = {"192.0.2.4"};
    info->SecondaryWinsServer.IpAddress = {"192.0.2.5"};
    info->GatewayList.IpAddress = {"192.0.2.1"};
    info->GatewayList.Next = raw.make<IP_ADDR_STRING>();
    info->GatewayList.Next->IpAddress = {"192.0.2.2"};

    auto unicast = [&](DWORD address) -> IP_ADAPTER_UNICAST_ADDRESS_XP* {
        auto entry = raw.make<IP_ADAPTER_UNICAST_ADDRESS_XP>();
        auto socket = raw.make<sockaddr_in>();
        socket->sin_family = AF_INET;
        socket->sin_addr.s_addr = address;
        entry->Length = sizeof(*entry);
        entry->LeaseLifetime = 900;
        entry->Address = {reinterpret_cast<sockaddr*>(socket), sizeof(*socket)};
        const auto fields = offsetof(Unicast, OnLinkPrefixLength);
        std::memset(reinterpret_cast<BYTE*>(entry) + fields, 0xff, sizeof(*entry) - fields);
        return entry;
    };
    nic->FirstUnicastAddress = unicast(0x060200c0);
    nic->FirstUnicastAddress->Next = unicast(0x070200c0);
    loop->FirstUnicastAddress = unicast(0x0100007f);
    struct { DWORD count; MIB_IPADDRROW entries[4]; } masks = {4, {
        {0x060200c0, 1, 0xffffffff}, {0x060200c0, 42, 0x00ffffff},
        {0x070200c0, 42, 0}, {0x0100007f, 1, 0xffffffff}}};
    auto table = reinterpret_cast<MIB_IPADDRTABLE*>(&masks);
    auto convert = [&] {
        return project(out, nic, info, table, [](MIB_IFROW* row) -> DWORD {
            row->dwSpeed = row->dwIndex == 42 ? 100000000 : 10000000;
            return ERROR_SUCCESS;
        });
    };

    if (convert()) return 1;
    auto a = reinterpret_cast<Adapter*>(memory);
    if (a->Length != sizeof(*a) || a->IfIndex != 42 || a->ReceiveLinkSpeed != 100000000 ||
        a->OperStatus != IfOperStatusUp || a->Mtu != 1500 || a->AdapterName != nic->AdapterName ||
        a->Flags != (IP_ADAPTER_DDNS_ENABLED | IP_ADAPTER_IPV4_ENABLED | IP_ADAPTER_DHCP_ENABLED)) return 2;
    if (!a->Next || a->Next->Next || a->Next->IfIndex != 1 || a->Next->ReceiveLinkSpeed != 10000000 ||
        a->Next->FirstGatewayAddress || a->Next->FirstWinsServerAddress || a->Next->Dhcpv4Server.lpSockaddr ||
        a->Dhcpv6Server.lpSockaddr || a->Next->Dhcpv6Server.lpSockaddr)
        return 3;
    auto u = a->FirstUnicastAddress;
    if (!u || !u->Next || u->Next->Next || u->Length != sizeof(*u) || u->LeaseLifetime != 900 ||
        u->OnLinkPrefixLength != 24 || u->Next->OnLinkPrefixLength != 0 ||
        a->Next->FirstUnicastAddress->OnLinkPrefixLength != 32 || ip(u->Address) != 0x060200c0) return 4;
    auto gateway = a->FirstGatewayAddress;
    auto wins = a->FirstWinsServerAddress;
    if (!gateway || !gateway->Next || gateway->Next->Next || ip(gateway->Address) != 0x010200c0 ||
        ip(gateway->Next->Address) != 0x020200c0 || ip(a->Dhcpv4Server) != 0x030200c0 ||
        !wins || !wins->Next || wins->Next->Next || ip(wins->Address) != 0x040200c0 ||
        ip(wins->Next->Address) != 0x050200c0) return 5;
    std::puts("XP IPv4 interface, loopback, prefix, DHCP, WINS and gateway layouts passed");

    masks.entries[0].dwIndex = 42;
    if (!rejects(convert)) return 6;
    masks.entries[0].dwIndex = 1;
    masks.entries[1].dwMask = 0x00ff00ff;
    if (!rejects(convert)) return 7;
    masks.entries[1].dwIndex = 7;
    if (!rejects(convert)) return 8;
    masks.entries[1].dwIndex = 42;
    masks.entries[1].dwMask = 0x00ffffff;
    nic->Ipv6IfIndex = 7;
    if (!rejects(convert)) return 9;
    nic->Ipv6IfIndex = 0;
    info->Index = 7;
    if (!rejects(convert)) return 10;
    info->Index = 42;
    info->AdapterName[0] = 'X';
    if (!rejects(convert)) return 10;
    info->AdapterName[0] = 'W';
    nic->FirstUnicastAddress->Length = 16;
    if (!rejects(convert)) return 11;
    nic->FirstUnicastAddress->Length = sizeof(*nic->FirstUnicastAddress);
    nic->Length -= 4;
    if (!rejects(convert)) return 12;
    nic->Length = sizeof(*nic);
    info->GatewayList.IpAddress = {"192.0.2.999"};
    if (!rejects(convert)) return 13;
    info->GatewayList.IpAddress = {"0.0.0.0"};
    if (convert() || !a->FirstGatewayAddress || a->FirstGatewayAddress->Next) return 14;
    if (project(out, nic, info, table, [](MIB_IFROW*) { return ERROR_NOT_FOUND; }) != ERROR_NOT_FOUND)
        return 15;
    out.remaining = sizeof(Adapter) - 1;
    memory[sizeof(Adapter) - 1] = 0xa5;
    try { convert(); return 16; }
    catch (const NeedSpace&) { if (memory[sizeof(Adapter) - 1] != 0xa5) return 17; }
    std::puts("XP layout, metadata, address-family and capacity boundaries passed");

    MIB_IFROW src = {};
    src.dwInOctets = 0xffffffff;
    src.dwInUcastPkts = 1;
    src.dwInNUcastPkts = 2;
    src.dwInDiscards = 3;
    src.dwInErrors = 4;
    src.dwInUnknownProtos = 5;
    src.dwOutOctets = 0x80000000;
    src.dwOutUcastPkts = 6;
    src.dwOutNUcastPkts = 7;
    src.dwOutDiscards = 8;
    src.dwOutErrors = 9;
    src.dwOutQLen = 10;
    MIB_IF_ROW2 dest = {};
    auto read = [&] {
        return counters(&dest, [&](MIB_IFROW* row) -> DWORD {
            if (row->dwIndex != 42) return ERROR_NOT_FOUND;
            *row = src;
            return ERROR_SUCCESS;
        });
    };
    if (!rejects(read)) return 18;
    dest.InterfaceIndex = 41;
    if (read() != ERROR_NOT_FOUND || dest.InOctets) return 19;
    dest.InterfaceIndex = 42;
    dest.InterfaceLuid.Value = 1;
    if (!rejects(read)) return 20;
    dest.InterfaceLuid.Value = 0;
    if (read() || dest.InOctets != 4294967295ull || dest.InUcastPkts != 1 || dest.InNUcastPkts != 2 ||
        dest.InDiscards != 3 || dest.InErrors != 4 || dest.InUnknownProtos != 5 ||
        dest.OutOctets != 2147483648ull || dest.OutUcastPkts != 6 || dest.OutNUcastPkts != 7 ||
        dest.OutDiscards != 8 || dest.OutErrors != 9 || dest.OutQLen != 10) return 21;
    Notifications{notify, release, cancel}.require();
    if (!rejects([] { Notifications{nullptr, release, cancel}.require(); }) ||
        !rejects([] { Notifications{notify, nullptr, cancel}.require(); }) ||
        !rejects([] { Notifications{notify, release, nullptr}.require(); })) return 22;
    std::puts("XP counter widening and stable unicast notification prerequisites passed");
    auto lookup = [](MIB_IFROW* row) -> DWORD {
        if (row->dwIndex == 23) return ERROR_NOT_FOUND;
        row->dwType = row->dwIndex == 31 ? IF_TYPE_SOFTWARE_LOOPBACK : IF_TYPE_ETHERNET_CSMACD;
        return NO_ERROR;
    };
    IP_PER_ADAPTER_INFO config = {};
    config.AutoconfigEnabled = config.AutoconfigActive = 1;
    ULONG size = 0;
    if (loopback_config(23, &config, sizeof(config), &size, lookup) != ERROR_NOT_FOUND ||
        loopback_config(1, &config, sizeof(config), &size, lookup) != ERROR_NO_DATA || size) return 23;
    if (loopback_config(31, nullptr, 0, &size, lookup) != ERROR_BUFFER_OVERFLOW || size != sizeof(config) ||
        loopback_config(31, &config, size - 1, &size, lookup) != ERROR_BUFFER_OVERFLOW ||
        !config.AutoconfigEnabled || !config.AutoconfigActive) return 24;
    if (loopback_config(31, &config, size, &size, lookup) || config.AutoconfigEnabled ||
        config.AutoconfigActive) return 25;
    std::puts("XP APIPA projection limited to a verified loopback interface");
    Notifications api{begin_notification, release, end_notification};
    auto start = [&] { return api.start(AF_UNSPEC, nullptr, nullptr, &api, nullptr); };
    if (start() != NO_ERROR || outstanding) return 26;
    registration = ERROR_ACCESS_DENIED;
    if (start() != ERROR_ACCESS_DENIED || outstanding) return 27;
    registration = ERROR_IO_PENDING;
    if (start() != ERROR_IO_PENDING || start() != ERROR_IO_PENDING || outstanding != 2) return 28;
    if (api.stop(nullptr) || outstanding != 1) return 29;
    cancellation = ERROR_INVALID_HANDLE;
    if (api.stop(nullptr) != ERROR_INVALID_HANDLE || outstanding) return 30;
    early = true;
    cancellation = 0;
    if (start() != ERROR_IO_PENDING || outstanding) return 31;
    api.notify = nullptr;
    if (!rejects(start) || outstanding) return 32;
    std::puts("Synchronous, failed, pending and early address notifications balanced scheduler work");
    return 0;
}
