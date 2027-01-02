#if defined(_WIN32) && !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0602
#include <winsock2.h>
#include <mswsock.h>
#include "dn2cpp_core.h"
#include "dn2cpp_desktop_library.h"
#include "dn2cpp_xp.h"

extern "C" intptr_t WINAPI dn2cpp_win_WSASocketW(int32_t family, int32_t type, int32_t protocol,
    intptr_t info, uint32_t group, int32_t flags)
{
    constexpr DWORD nonInheritable = 0x80; // WSA_FLAG_NO_HANDLE_INHERIT
    auto parameters = reinterpret_cast<LPWSAPROTOCOL_INFOW>(info);
    SOCKET socket = ::WSASocketW(family, type, protocol, parameters, group, flags);
    if (flags & nonInheritable)
    {
        if (socket == INVALID_SOCKET && ::WSAGetLastError() == WSAEINVAL)
            socket = ::WSASocketW(family, type, protocol, parameters, group, flags & ~nonInheritable);
        // Some providers ignore the flag. Never return an inheritable
        // socket to a caller that explicitly disabled inheritance.
        if (socket != INVALID_SOCKET &&
            !::SetHandleInformation(reinterpret_cast<HANDLE>(socket), HANDLE_FLAG_INHERIT, 0))
        {
            DWORD error = ::GetLastError();
            ::closesocket(socket);
            ::WSASetLastError(error);
            return -1;
        }
    }
    return static_cast<intptr_t>(socket);
}

namespace
{
template<class T> T winsock(const char* name)
{
    return reinterpret_cast<T>(::GetProcAddress(::GetModuleHandleW(L"ws2_32.dll"), name));
}
}

extern "C" int32_t WINAPI dn2cpp_win_GetAddrInfoExW(void* host, void* service, int32_t space,
    intptr_t provider, void* hints, void* results, intptr_t timeout, void* overlapped,
    void* callback, void* cancelHandle)
{
    using Lookup = int (WINAPI*)(void*, void*, int32_t, intptr_t, void*, void*, intptr_t, void*, void*, void*);
    DN2CPP_LOCAL_STATIC(auto, lookup, winsock<Lookup>("GetAddrInfoExW"));
    DN2CPP_LOCAL_STATIC(auto, cancel, winsock<FARPROC>("GetAddrInfoExCancel"));
    // NameResolutionPal normally probes for cancellation first. Even when
    // it gets here, WSATRY_AGAIN makes the BCL schedule GetAddrInfoW on
    // its portable pool instead of waiting for an unavailable callback.
    if ((overlapped || callback) && !cancel) return WSATRY_AGAIN;
    if (!lookup) return WSAEOPNOTSUPP;
    return lookup(host, service, space, provider, hints, results, timeout, overlapped, callback, cancelHandle);
}

extern "C" int32_t WINAPI dn2cpp_win_GetAddrInfoExCancel(void* handle)
{
    using Cancel = int (WINAPI*)(void*);
    DN2CPP_LOCAL_STATIC(auto, cancel, winsock<Cancel>("GetAddrInfoExCancel"));
    return cancel ? cancel(handle) : WSA_INVALID_HANDLE;
}

#ifdef DN2CPP_WIN32_XP
namespace
{
const GUID acceptId = WSAID_ACCEPTEX;

BOOL WINAPI xp_accept(SOCKET listener, SOCKET accepted, PVOID buffer, DWORD receive, DWORD local,
    DWORD remote, LPDWORD bytes, LPOVERLAPPED operation)
{
    // Extension function pointers belong to a provider. Query this
    // socket, rather than saving a single global pointer for all sockets.
    LPFN_ACCEPTEX accept = nullptr;
    DWORD written = 0;
    GUID id = acceptId;
    if (::WSAIoctl(listener, SIO_GET_EXTENSION_FUNCTION_POINTER, &id, sizeof(id), &accept,
                   sizeof(accept), &written, nullptr, nullptr) != 0)
        return FALSE;
    return dn2cpp_xp::issue_io(reinterpret_cast<HANDLE>(listener), operation, [=] {
        return accept(listener, accepted, buffer, receive, local, remote, bytes, operation);
    });
}

template<class Start>
int transfer(intptr_t socket, LPWSAOVERLAPPED operation, intptr_t callback, Start start)
{
    DN2CPP_LOCAL_STATIC(auto, cancel, dn2cpp_xp::kernel<FARPROC>("CancelIoEx"));
    if (cancel || !operation || operation->hEvent || callback) return start();
    BOOL ok = dn2cpp_xp::issue_io(reinterpret_cast<HANDLE>(socket), operation, [=] {
        return start() != SOCKET_ERROR;
    });
    return ok ? 0 : SOCKET_ERROR;
}
}

extern "C" int32_t WINAPI dn2cpp_win_WSARecv(intptr_t socket, void* buffers, int32_t count,
    void* bytes, void* flags, void* overlapped, intptr_t callback)
{
    auto operation = static_cast<LPWSAOVERLAPPED>(overlapped);
    return transfer(socket, operation, callback, [=] {
        return ::WSARecv(socket, static_cast<LPWSABUF>(buffers), count, static_cast<LPDWORD>(bytes),
            static_cast<LPDWORD>(flags), operation, reinterpret_cast<LPWSAOVERLAPPED_COMPLETION_ROUTINE>(callback));
    });
}

extern "C" int32_t WINAPI dn2cpp_win_WSASend(intptr_t socket, void* buffers, int32_t count,
    void* bytes, int32_t flags, void* overlapped, intptr_t callback)
{
    auto operation = static_cast<LPWSAOVERLAPPED>(overlapped);
    return transfer(socket, operation, callback, [=] {
        return ::WSASend(socket, static_cast<LPWSABUF>(buffers), count, static_cast<LPDWORD>(bytes),
            flags, operation, reinterpret_cast<LPWSAOVERLAPPED_COMPLETION_ROUTINE>(callback));
    });
}

extern "C" int32_t WINAPI dn2cpp_win_WSAIoctl(intptr_t socket, int32_t code, void* input, int32_t inSize,
    void* output, int32_t outSize, void* bytes, intptr_t operation, intptr_t callback)
{
    DN2CPP_LOCAL_STATIC(auto, cancel, dn2cpp_xp::kernel<FARPROC>("CancelIoEx"));
    int result = ::WSAIoctl(socket, code, input, inSize, output, outSize, static_cast<LPDWORD>(bytes),
        reinterpret_cast<LPOVERLAPPED>(operation), reinterpret_cast<LPWSAOVERLAPPED_COMPLETION_ROUTINE>(callback));
    if (!result && !cancel && !operation && !callback &&
        static_cast<DWORD>(code) == SIO_GET_EXTENSION_FUNCTION_POINTER &&
        input && inSize == sizeof(GUID) && output && outSize == sizeof(LPFN_ACCEPTEX) &&
        std::memcmp(input, &acceptId, sizeof(acceptId)) == 0)
        *static_cast<LPFN_ACCEPTEX*>(output) = xp_accept;
    return result;
}

extern "C" void WINAPI dn2cpp_win_FreeAddrInfoExW(void* result)
{
    using Free = void (WINAPI*)(void*);
    DN2CPP_LOCAL_STATIC(auto, release, winsock<Free>("FreeAddrInfoExW"));
    if (!release) dn2cpp_throw_platform_not_supported("FreeAddrInfoExW requires Windows Vista");
    release(result);
}

namespace
{
using Convert = DWORD (WINAPI*)(void*, void*);
Convert interface_conversion(const char* name)
{
    DN2CPP_LOCAL_STATIC(auto, module, dn2cpp_desktop::system_library(L"iphlpapi.dll"));
    return module ? reinterpret_cast<Convert>(::GetProcAddress(module, name)) : nullptr;
}
}

extern "C" uint32_t WINAPI dn2cpp_win_ConvertInterfaceNameToLuidW(void* name, void* luid)
{
    DN2CPP_LOCAL_STATIC(auto, convert, interface_conversion("ConvertInterfaceNameToLuidW"));
    return convert ? convert(name, luid) : ERROR_NOT_SUPPORTED;
}
extern "C" uint32_t WINAPI dn2cpp_win_ConvertInterfaceLuidToIndex(void* luid, void* index)
{
    DN2CPP_LOCAL_STATIC(auto, convert, interface_conversion("ConvertInterfaceLuidToIndex"));
    return convert ? convert(luid, index) : ERROR_NOT_SUPPORTED;
}
#endif
#endif
