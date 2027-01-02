#pragma once

#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
#include <netioapi.h>

// Existing scheduler hooks for an outstanding native completion.
void dn2cpp_native_task_join();
void dn2cpp_native_task_leave();
[[noreturn]] void dn2cpp_throw_platform_not_supported(const char* message);

namespace dn2cpp_desktop
{
struct AddressNotifications
{
    decltype(&::NotifyStableUnicastIpAddressTable) notify;
    decltype(&::FreeMibTable) release;
    decltype(&::CancelMibChangeNotify2) cancel;

    void require() const
    {
        if (!notify || !release || !cancel)
            dn2cpp_throw_platform_not_supported("Stable unicast address notifications require Windows Vista");
    }

    // TeredoHelper's synchronous path owns only a table. Its pending path
    // owns only a cancellation handle. A native callback queues a managed
    // worker that disposes that handle before settling the waiting task.
    DWORD start(ADDRESS_FAMILY family, PMIB_UNICASTIPADDRESS_TABLE* table,
        PSTABLE_UNICAST_IPADDRESS_TABLE_CALLBACK callback, void* context, HANDLE* handle) const
    {
        require();
        // A callback may start before the registration call returns.
        dn2cpp_native_task_join();
        DWORD result = notify(family, table, callback, context, handle);
        if (result != ERROR_IO_PENDING) dn2cpp_native_task_leave();
        return result;
    }

    DWORD stop(HANDLE handle) const
    {
        // SafeCancelMibChangeNotify calls this exactly once, outside the
        // native callback. Return the actual status even on cancellation error.
        DWORD result = cancel(handle);
        dn2cpp_native_task_leave();
        return result;
    }
};
}
