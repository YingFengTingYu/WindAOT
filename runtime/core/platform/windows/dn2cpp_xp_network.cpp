#if defined(_WIN32) && !defined(DN2CPP_WINDOWS_APP)
#include <winsock2.h>
#include "dn2cpp_xp.h"
#include "dn2cpp_desktop_notifications.h"

#ifdef DN2CPP_WIN32_XP
#include "dn2cpp_core.h"
#include "dn2cpp_desktop_library.h"
#include "dn2cpp_xp_network.h"

namespace
{
using namespace dn2cpp_xp::network;

FARPROC ip_helper(const char* name)
{
    DN2CPP_LOCAL_STATIC(auto, module, dn2cpp_desktop::system_library(L"iphlpapi.dll"));
    if (!module) dn2cpp_throw_platform_not_supported("Cannot load the system IP Helper library");
    return ::GetProcAddress(module, name);
}

decltype(&::GetIfEntry2) native_entry()
{
    DN2CPP_LOCAL_STATIC(auto, entry, reinterpret_cast<decltype(&::GetIfEntry2)>(ip_helper("GetIfEntry2")));
    return entry;
}

const dn2cpp_desktop::AddressNotifications& notifications()
{
    DN2CPP_LOCAL_STATIC(auto, api, dn2cpp_desktop::AddressNotifications{
        reinterpret_cast<decltype(&::NotifyStableUnicastIpAddressTable)>(ip_helper("NotifyStableUnicastIpAddressTable")),
        reinterpret_cast<decltype(&::FreeMibTable)>(ip_helper("FreeMibTable")),
        reinterpret_cast<decltype(&::CancelMibChangeNotify2)>(ip_helper("CancelMibChangeNotify2"))});
    api.require();
    return api;
}

uint64_t aligned(ULONG bytes)
{
    return (uint64_t(bytes) + 7) & ~uint64_t(7);
}

DWORD resize(ULONG* size, uint64_t bytes)
{
    // SystemNetworkInterface allocates with Marshal.AllocHGlobal((int)size).
    if (bytes > INT32_MAX) return ERROR_NOT_ENOUGH_MEMORY;
    *size = static_cast<ULONG>(bytes);
    return ERROR_BUFFER_OVERFLOW;
}

DWORD adapters(BYTE* output, ULONG* size)
{
    // Neither INCLUDE_ALL_INTERFACES nor INCLUDE_GATEWAYS/INCLUDE_WINS_INFO
    // exists on XP. Preserve the OS's IP-bound adapter set in both passes.
    ULONG raw = 0, info = 0, masks = 0;
    DWORD error = ::GetAdaptersAddresses(AF_UNSPEC, 0, nullptr, nullptr, &raw);
    if (error != ERROR_BUFFER_OVERFLOW) return error ? error : ERROR_INVALID_DATA;
    error = ::GetAdaptersInfo(nullptr, &info);
    if (error == ERROR_NO_DATA) info = 0; // loopback only
    else if (error != ERROR_BUFFER_OVERFLOW) return error ? error : ERROR_INVALID_DATA;
    error = ::GetIpAddrTable(nullptr, &masks, FALSE);
    if (error == ERROR_NO_DATA) return ERROR_NOT_SUPPORTED;
    if (error != ERROR_INSUFFICIENT_BUFFER) return error ? error : ERROR_INVALID_DATA;
    if (raw < sizeof(IP_ADAPTER_ADDRESSES_XP) || masks < offsetof(MIB_IPADDRTABLE, table))
        dn2cpp_throw_platform_not_supported("Incomplete XP IP Helper tables");

    // Allow up to three XP record sizes for each expanded adapter or
    // unicast node, plus space for gateways, DHCP and WINS addresses.
    const uint64_t sources = aligned(raw) + aligned(info) + aligned(masks);
    const uint64_t total = sources + 3 * aligned(raw) + aligned(info);
    if (!output || *size < total) return resize(size, total);
    if (*size > INT32_MAX) return ERROR_NOT_ENOUGH_MEMORY;
    const auto extra = static_cast<size_t>((*size & ~7u) - sources);
    auto src = reinterpret_cast<IP_ADAPTER_ADDRESSES_XP*>(output + extra);
    auto cfg = reinterpret_cast<IP_ADAPTER_INFO*>(output + extra + aligned(raw));
    auto table = reinterpret_cast<MIB_IPADDRTABLE*>(output + extra + aligned(raw) + aligned(info));
    const ULONG tableBytes = masks;

    error = ::GetAdaptersAddresses(AF_UNSPEC, 0, nullptr, src, &raw);
    if (error == ERROR_NO_DATA) return error;
    if (!error && info) error = ::GetAdaptersInfo(cfg, &info);
    if (!error) error = ::GetIpAddrTable(table, &masks, FALSE);
    if (error == ERROR_BUFFER_OVERFLOW || error == ERROR_INSUFFICIENT_BUFFER)
        return resize(size, 2ull * *size); // a source table grew during the query
    if (error == ERROR_NO_DATA) return ERROR_NOT_SUPPORTED;
    if (error) return error;
    if (table->dwNumEntries > (tableBytes - offsetof(MIB_IPADDRTABLE, table)) / sizeof(MIB_IPADDRROW))
        dn2cpp_throw_platform_not_supported("Incomplete XP IPv4 address table");
    try
    {
        error = project({output, extra}, src, info ? cfg : nullptr, table, ::GetIfEntry);
        return error == ERROR_NO_DATA ? ERROR_NOT_SUPPORTED : error;
    }
    catch (const NeedSpace&) { return resize(size, 2ull * *size); }
}
}

extern "C" uint32_t WINAPI dn2cpp_win_GetAdaptersAddresses(int32_t family, uint32_t flags,
    intptr_t reserved, intptr_t buffer, void* length)
{
    auto size = static_cast<ULONG*>(length);
    if (native_entry())
        return ::GetAdaptersAddresses(family, flags, reinterpret_cast<void*>(reserved),
            reinterpret_cast<PIP_ADAPTER_ADDRESSES>(buffer), size);
    constexpr ULONG legacy = GAA_FLAG_INCLUDE_GATEWAYS | GAA_FLAG_INCLUDE_WINS_INFO;
    if (!size || reserved || family != AF_UNSPEC ||
        (flags != legacy && flags != (legacy | GAA_FLAG_INCLUDE_ALL_INTERFACES)))
        dn2cpp_throw_platform_not_supported("Unsupported XP adapter query");
    DWORD error = adapters(reinterpret_cast<BYTE*>(buffer), size);
    // The BCL treats ERROR_INVALID_PARAMETER as an empty adapter list.
    if (error == ERROR_INVALID_PARAMETER || error == ERROR_NOT_SUPPORTED)
        dn2cpp_throw_platform_not_supported("XP cannot provide the requested IPv4 interface information");
    return error;
}

extern "C" uint32_t WINAPI dn2cpp_win_GetPerAdapterInfo(uint32_t index, intptr_t buffer, void* length)
{
    auto dest = reinterpret_cast<IP_PER_ADAPTER_INFO*>(buffer);
    auto size = static_cast<ULONG*>(length);
    if (!size) return ERROR_INVALID_PARAMETER;
    ULONG capacity = *size;
    DWORD error = ::GetPerAdapterInfo(index, dest, size);
    if (error != ERROR_NO_DATA || native_entry()) return error;
    return dn2cpp_xp::network::loopback_config(index, dest, capacity, size, ::GetIfEntry);
}

extern "C" uint32_t WINAPI dn2cpp_win_GetIfEntry2(void* row)
{
    auto dest = static_cast<MIB_IF_ROW2*>(row);
    if (auto native = native_entry()) return native(dest);
    return dn2cpp_xp::network::counters(dest, ::GetIfEntry);
}

extern "C" uint32_t WINAPI dn2cpp_win_NotifyStableUnicastIpAddressTable(int32_t family,
    void* table, void* callback, intptr_t context, void* handle)
{
    return notifications().notify(static_cast<ADDRESS_FAMILY>(family),
        static_cast<PMIB_UNICASTIPADDRESS_TABLE*>(table),
        reinterpret_cast<PSTABLE_UNICAST_IPADDRESS_TABLE_CALLBACK>(callback),
        reinterpret_cast<void*>(context), static_cast<HANDLE*>(handle));
}

extern "C" void WINAPI dn2cpp_win_FreeMibTable(intptr_t table)
{
    notifications().release(reinterpret_cast<void*>(table));
}

extern "C" uint32_t WINAPI dn2cpp_win_CancelMibChangeNotify2(intptr_t handle)
{
    return notifications().cancel(reinterpret_cast<HANDLE>(handle));
}
#else
#include <cstdint>
namespace
{
const dn2cpp_desktop::AddressNotifications& notifications()
{
    static const dn2cpp_desktop::AddressNotifications api{
        ::NotifyStableUnicastIpAddressTable, ::FreeMibTable, ::CancelMibChangeNotify2};
    return api;
}
}
#endif

extern "C" uint32_t WINAPI dn2cpp_win_tracked_NotifyStableUnicastIpAddressTable(int32_t family,
    void* table, void* callback, intptr_t context, void* handle)
{
    return notifications().start(static_cast<ADDRESS_FAMILY>(family),
        static_cast<PMIB_UNICASTIPADDRESS_TABLE*>(table),
        reinterpret_cast<PSTABLE_UNICAST_IPADDRESS_TABLE_CALLBACK>(callback),
        reinterpret_cast<void*>(context), static_cast<HANDLE*>(handle));
}

extern "C" uint32_t WINAPI dn2cpp_win_tracked_CancelMibChangeNotify2(intptr_t handle)
{
    return notifications().stop(reinterpret_cast<HANDLE>(handle));
}
#endif
