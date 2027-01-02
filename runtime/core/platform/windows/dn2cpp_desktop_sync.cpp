#include "dn2cpp_core.h"
#include "dn2cpp_xp.h"
#include <string>

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0602
#include <mutex>

namespace
{
// A waiter owns its event and stack node until it has removed the node
// under the same lock used for the compare/enqueue and for signaling.
struct Waiter
{
    void* address;
    HANDLE event;
    Waiter* next;
    bool notified;
};
std::mutex waitLock;
Waiter* first = nullptr;

void unlink_waiter(Waiter* waiter)
{
    Waiter** link = &first;
    while (*link && *link != waiter) link = &(*link)->next;
    if (*link) *link = waiter->next;
}
}

extern "C" int32_t WINAPI dn2cpp_win_WaitOnAddress(void* address, void* compare, intptr_t size, int32_t timeout)
{
    if (!address || !compare || (size != 1 && size != 2 && size != 4 && size != 8))
    {
        ::SetLastError(ERROR_INVALID_PARAMETER);
        return FALSE;
    }
    Waiter waiter{address, nullptr, nullptr, false};
    {
        std::lock_guard<std::mutex> guard(waitLock);
        // The framework retries after a spurious wake. Never miss a change
        // followed by WakeByAddressSingle between comparison and parking.
        for (intptr_t i = 0; i < size; ++i)
            if (static_cast<volatile BYTE*>(address)[i] != static_cast<BYTE*>(compare)[i])
                return TRUE;
        waiter.event = ::CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!waiter.event) return FALSE;
        Waiter** tail = &first;
        while (*tail) tail = &(*tail)->next;
        *tail = &waiter;
    }
    DWORD result = ::WaitForSingleObject(waiter.event, static_cast<DWORD>(timeout));
    DWORD error = result == WAIT_TIMEOUT ? ERROR_TIMEOUT : ::GetLastError();
    {
        std::lock_guard<std::mutex> guard(waitLock);
        // If the signal won the queue lock just as the OS timeout fired,
        // consume it. Reporting a timeout would lose a single wake.
        if (waiter.notified && result == WAIT_TIMEOUT) result = WAIT_OBJECT_0;
        if (!waiter.notified) unlink_waiter(&waiter);
    }
    ::CloseHandle(waiter.event);
    if (result != WAIT_OBJECT_0) ::SetLastError(error);
    return result == WAIT_OBJECT_0;
}

extern "C" void WINAPI dn2cpp_win_WakeByAddressSingle(void* address)
{
    std::lock_guard<std::mutex> guard(waitLock);
    for (Waiter* w = first; w; w = w->next)
        if (w->address == address)
        {
            if (!::SetEvent(w->event))
                dn2cpp_throw_platform_not_supported("Cannot signal an address waiter");
            w->notified = true;
            unlink_waiter(w);
            return;
        }
}
#endif

#ifdef DN2CPP_WIN32_XP
namespace
{
// The non-Ex creation APIs return full access. Preserve the
// requested mask, inheritance and ERROR_ALREADY_EXISTS on a named open.
intptr_t restrict_handle(HANDLE handle, DWORD access, DWORD full, SECURITY_ATTRIBUTES* attrs)
{
    if (!handle || access == full) return reinterpret_cast<intptr_t>(handle);
    DWORD status = ::GetLastError();
    HANDLE copy = nullptr;
    HANDLE self = ::GetCurrentProcess();
    if (!::DuplicateHandle(self, handle, self, &copy, access, attrs && attrs->bInheritHandle,
                           DUPLICATE_CLOSE_SOURCE))
        return 0;
    ::SetLastError(status);
    return reinterpret_cast<intptr_t>(copy);
}
}

extern "C" intptr_t WINAPI dn2cpp_win_CreateEventExW(intptr_t security, void* name, uint32_t flags, uint32_t access)
{
    auto attrs = reinterpret_cast<SECURITY_ATTRIBUTES*>(security);
    auto path = static_cast<LPCWSTR>(name);
    // CREATE_EVENT_MANUAL_RESET and CREATE_EVENT_INITIAL_SET.
    if (flags & ~3u) { ::SetLastError(ERROR_INVALID_PARAMETER); return 0; }
    HANDLE handle = ::CreateEventW(attrs, (flags & 1) != 0, (flags & 2) != 0, path);
    if (!handle && path && ::GetLastError() == ERROR_ACCESS_DENIED)
    {
        handle = ::OpenEventW(access, attrs && attrs->bInheritHandle, path);
        if (handle) ::SetLastError(ERROR_ALREADY_EXISTS);
        return reinterpret_cast<intptr_t>(handle);
    }
    return restrict_handle(handle, access, EVENT_ALL_ACCESS, attrs);
}

extern "C" intptr_t WINAPI dn2cpp_win_CreateMutexExW(intptr_t security, void* name, uint32_t flags, uint32_t access)
{
    auto attrs = reinterpret_cast<SECURITY_ATTRIBUTES*>(security);
    auto path = static_cast<LPCWSTR>(name);
    if (flags & ~1u) { ::SetLastError(ERROR_INVALID_PARAMETER); return 0; }
    HANDLE handle = ::CreateMutexW(attrs, flags & 1, path);
    if (!handle && path && ::GetLastError() == ERROR_ACCESS_DENIED)
    {
        handle = ::OpenMutexW(access, attrs && attrs->bInheritHandle, path);
        if (handle) ::SetLastError(ERROR_ALREADY_EXISTS);
        return reinterpret_cast<intptr_t>(handle);
    }
    return restrict_handle(handle, access, MUTEX_ALL_ACCESS, attrs);
}

extern "C" intptr_t WINAPI dn2cpp_win_CreateSemaphoreExW(intptr_t security, int32_t initial,
    int32_t maximum, void* name, uint32_t flags, uint32_t access)
{
    auto attrs = reinterpret_cast<SECURITY_ATTRIBUTES*>(security);
    auto path = static_cast<LPCWSTR>(name);
    if (flags) { ::SetLastError(ERROR_INVALID_PARAMETER); return 0; }
    HANDLE handle = ::CreateSemaphoreW(attrs, initial, maximum, path);
    if (!handle && path && ::GetLastError() == ERROR_ACCESS_DENIED)
    {
        handle = ::OpenSemaphoreW(access, attrs && attrs->bInheritHandle, path);
        if (handle) ::SetLastError(ERROR_ALREADY_EXISTS);
        return reinterpret_cast<intptr_t>(handle);
    }
    return restrict_handle(handle, access, SEMAPHORE_ALL_ACCESS, attrs);
}

extern "C" int32_t WINAPI dn2cpp_win_AddMandatoryAce(intptr_t acl, int32_t revision,
    int32_t flags, int32_t policy, intptr_t sid)
{
    // Only the explicitly restricted named-object path needs an integrity
    // label. XP cannot enforce it. Never manufacture a weaker descriptor.
    using Add = BOOL (WINAPI*)(intptr_t, int32_t, int32_t, int32_t, intptr_t);
    DN2CPP_LOCAL_STATIC(auto, add, reinterpret_cast<Add>(
        ::GetProcAddress(::GetModuleHandleW(L"advapi32.dll"), "AddMandatoryAce")));
    if (add) return add(acl, revision, flags, policy, sid);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}

// RegisterWaitForSingleObject runs through the portable pool. CoreLib
// retains the Windows pool's cleanup paths too. Never interpret a PTP_WAIT
// as an XP registration handle or acknowledge cancellation without waiting.
extern "C" void WINAPI dn2cpp_win_SetThreadpoolWait(intptr_t wait, intptr_t handle, intptr_t timeout)
{
    using Set = void (WINAPI*)(intptr_t, intptr_t, intptr_t);
    DN2CPP_LOCAL_STATIC(auto, set, dn2cpp_xp::kernel<Set>("SetThreadpoolWait"));
    if (!set) dn2cpp_throw_platform_not_supported("Native thread pool waits require Windows Vista");
    set(wait, handle, timeout);
}

extern "C" void WINAPI dn2cpp_win_WaitForThreadpoolWaitCallbacks(intptr_t wait, int32_t cancel)
{
    using Drain = void (WINAPI*)(intptr_t, int32_t);
    DN2CPP_LOCAL_STATIC(auto, drain, dn2cpp_xp::kernel<Drain>("WaitForThreadpoolWaitCallbacks"));
    if (!drain) dn2cpp_throw_platform_not_supported("Native thread pool waits require Windows Vista");
    drain(wait, cancel);
}

extern "C" void WINAPI dn2cpp_win_CloseThreadpoolWait(intptr_t wait)
{
    using Close = void (WINAPI*)(intptr_t);
    DN2CPP_LOCAL_STATIC(auto, close, dn2cpp_xp::kernel<Close>("CloseThreadpoolWait"));
    if (!close) dn2cpp_throw_platform_not_supported("Native thread pool waits require Windows Vista");
    close(wait);
}
#endif

#ifndef DN2CPP_WINDOWS_APP
Dn2CppObject* dn2cpp_win_event_new(int32_t initial, int32_t mode, Dn2CppString* name, uint8_t* created)
{
    if (!name || !name->length)
    {
        auto result = dn2cpp_event_new(initial, mode, &dn2cpp_event_type);
        if (created) *created = 1;
        return result;
    }
    if (mode != 0 && mode != 1) dn2cpp_throw_argument_param(DN2CPP_SR_INVALID_FLAG, "mode");
    std::wstring path(reinterpret_cast<const wchar_t*>(name->chars), name->length);
    if (path.find(L'\0') != std::wstring::npos) dn2cpp_throw_argument_param(DN2CPP_SR_INVALID_FLAG, "name");
    auto result = static_cast<Dn2CppWaitHandle*>(dn2cpp_alloc(sizeof(Dn2CppWaitHandle)));
    result->type = &dn2cpp_event_type;
    DWORD flags = (mode ? 1u : 0u) | (initial ? 2u : 0u);
    DWORD access = MAXIMUM_ALLOWED | SYNCHRONIZE | EVENT_MODIFY_STATE;
    ::SetLastError(ERROR_SUCCESS);
#ifdef DN2CPP_WIN32_XP
    intptr_t token = dn2cpp_win_CreateEventExW(0, &path[0], flags, access);
#else
    intptr_t token = reinterpret_cast<intptr_t>(::CreateEventExW(nullptr, path.c_str(), flags, access));
#endif
    DWORD error = ::GetLastError();
    if (!token) dn2cpp_throw_invalid_operation_msg("Cannot create or open the named Windows event");
    Dn2CppObject* safe;
    try { safe = dn2cpp_safewaithandle_new(token, 1); }
    catch (...) { ::CloseHandle(reinterpret_cast<HANDLE>(token)); throw; }
    dn2cpp_waithandle_set_safe(result, safe);
    if (created) *created = error != ERROR_ALREADY_EXISTS;
    return result;
}
#endif
