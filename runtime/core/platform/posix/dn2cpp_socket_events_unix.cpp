// Linux SocketEventPort ABI and epoll translation adapted from .NET 11.0.1
// dotnet/dotnet d203efbcc95e6e682202de9bfe890a1bfd20a3f9,
// src/runtime/src/native/libs/System.Native/pal_networking.{c,h}.
// Copyright (c) .NET Foundation and Contributors. MIT (DOTNET-FOUNDATION-LICENSE.txt).
#if defined(__linux__)
#include "platform/dn2cpp_unix_errno.h"

#include <cstddef>
#include <cstdlib>
#include <cstring>
#include <sys/epoll.h>
#if defined(__ANDROID__) && __ANDROID_API__ < 21
#include <fcntl.h>
#include <sys/syscall.h>
#endif
#include <unistd.h>

namespace
{
// Interop.Sys.SocketEvent has an explicit padding word even on 32-bit targets.
struct SocketEvent
{
    uintptr_t data;
    int32_t events;
    uint32_t padding;
};
static_assert(offsetof(SocketEvent, events) == sizeof(uintptr_t) &&
              offsetof(SocketEvent, padding) == sizeof(uintptr_t) + 4 &&
              sizeof(SocketEvent) == sizeof(uintptr_t) + 8, "Interop.Sys.SocketEvent layout");

constexpr int32_t Read = 1, Write = 2, ReadClose = 4, Close = 8, Error = 16;
constexpr int32_t Supported = Read | Write | ReadClose | Close | Error;
constexpr size_t EventSize = sizeof(epoll_event) > sizeof(SocketEvent) ? sizeof(epoll_event) : sizeof(SocketEvent);

uint32_t epoll_interest(int32_t requested)
{
    uint32_t flags = EPOLLET;
    if (requested & Read) flags |= EPOLLIN;
    if (requested & Write) flags |= EPOLLOUT;
    if (requested & ReadClose) flags |= EPOLLRDHUP;
    if (requested & Close) flags |= EPOLLHUP;
    if (requested & Error) flags |= EPOLLERR;
    return flags;
}

int32_t socket_ready(uint32_t flags)
{
    // As in System.Native, let read/write processing distinguish a real
    // disconnect from a spurious HUP on a connection-oriented socket.
    int32_t ready = 0;
    if (flags & (EPOLLIN | EPOLLHUP)) ready |= Read;
    if (flags & (EPOLLOUT | EPOLLHUP)) ready |= Write;
    if (flags & EPOLLRDHUP) ready |= ReadClose;
    if (flags & EPOLLERR) ready |= Error;
    return ready;
}
}

extern "C" {
int32_t SystemNative_CreateSocketEventPort(intptr_t* port)
{
    if (!port) return dn2cpp_pal_error_from_platform(EFAULT);
#if defined(__ANDROID__) && __ANDROID_API__ < 21
    // EPOLL_CLOEXEC is O_CLOEXEC. The NDK hides the alias before API 21.
    int fd = static_cast<int>(::syscall(SYS_epoll_create1, O_CLOEXEC));
#else
    int fd = ::epoll_create1(EPOLL_CLOEXEC);
#endif
    *port = fd;
    return fd < 0 ? dn2cpp_pal_error_from_platform(errno) : 0;
}

int32_t SystemNative_CloseSocketEventPort(intptr_t port)
{
    // A Linux close interrupted by a signal must not retry a recycled fd.
    if (::close(static_cast<int>(port)) == 0 || errno == EINTR) return 0;
    return dn2cpp_pal_error_from_platform(errno);
}

int32_t SystemNative_CreateSocketEventBuffer(int32_t count, SocketEvent** buffer)
{
    if (!buffer || count < 0) return dn2cpp_pal_error_from_platform(EFAULT);
    size_t capacity = static_cast<size_t>(count);
    if (capacity > SIZE_MAX / EventSize) return dn2cpp_pal_error_from_platform(ENOMEM);
    *buffer = static_cast<SocketEvent*>(std::malloc(capacity * EventSize));
    return *buffer ? 0 : dn2cpp_pal_error_from_platform(ENOMEM);
}

int32_t SystemNative_FreeSocketEventBuffer(SocketEvent* buffer)
{
    std::free(buffer);
    return 0;
}

int32_t SystemNative_TryChangeSocketEventRegistration(intptr_t port, intptr_t socket,
                                                     int32_t current, int32_t requested, uintptr_t data)
{
    if ((current | requested) & ~Supported) return dn2cpp_pal_error_from_platform(EINVAL);
    if (current == requested) return 0;
    int op = !current ? EPOLL_CTL_ADD : !requested ? EPOLL_CTL_DEL : EPOLL_CTL_MOD;
    epoll_event event = {};
    event.events = epoll_interest(requested);
    event.data.ptr = reinterpret_cast<void*>(data);
    if (::epoll_ctl(static_cast<int>(port), op, static_cast<int>(socket), &event) == 0) return 0;
    return dn2cpp_pal_error_from_platform(errno);
}

int32_t SystemNative_WaitForSocketEvents(intptr_t port, SocketEvent* buffer, int32_t* count)
{
    if (!buffer || !count || *count < 0) return dn2cpp_pal_error_from_platform(EFAULT);
    int received;
    do
    {
        received = ::epoll_wait(static_cast<int>(port), reinterpret_cast<epoll_event*>(buffer), *count, -1);
    } while (received < 0 && errno == EINTR);
    if (received < 0)
    {
        *count = 0;
        return dn2cpp_pal_error_from_platform(errno);
    }

    // Expand backwards on x64 (12 -> 16), contract forwards on ARM EABI
    // (16 -> 12). Snapshot each record before touching overlapping bytes.
    auto* bytes = reinterpret_cast<unsigned char*>(buffer);
    for (int i = 0; i < received; ++i)
    {
        size_t index = static_cast<size_t>(sizeof(epoll_event) < sizeof(SocketEvent) ? received - i - 1 : i);
        epoll_event event;
        std::memcpy(&event, bytes + index * sizeof(event), sizeof(event));
        SocketEvent ready = { reinterpret_cast<uintptr_t>(event.data.ptr), socket_ready(event.events), 0 };
        std::memcpy(bytes + index * sizeof(ready), &ready, sizeof(ready));
    }
    *count = received;
    return 0;
}
} // extern "C"
#endif
