#include "dn2cpp_core.h"
#include "dn2cpp_xp.h"

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0601
extern "C" intptr_t WINAPI dn2cpp_win_FindFirstFileExW(void* path, uint32_t level, void* data,
    uint32_t search, intptr_t filter, int32_t flags)
{
    // XP and Vista expose the function but reject FindExInfoBasic and
    // FIND_FIRST_EX_LARGE_FETCH. Standard supplies the same long name.
    HANDLE result = ::FindFirstFileExW(static_cast<LPCWSTR>(path),
        level == 1 ? FindExInfoStandard : static_cast<FINDEX_INFO_LEVELS>(level), data,
        static_cast<FINDEX_SEARCH_OPS>(search), reinterpret_cast<void*>(filter), flags & ~2u);
    return reinterpret_cast<intptr_t>(result);
}

extern "C" int32_t WINAPI dn2cpp_win_SetThreadErrorMode(uint32_t mode, void* previous)
{
    using Set = BOOL (WINAPI*)(DWORD, LPDWORD);
    DN2CPP_LOCAL_STATIC(auto, set, reinterpret_cast<Set>(
        ::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), "SetThreadErrorMode")));
    if (set) return set(mode, static_cast<LPDWORD>(previous));
    // SetErrorMode affects unrelated threads. Leave the process policy
    // intact and report the missing optional thread-local operation.
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return FALSE;
}
#endif

#ifdef DN2CPP_WIN32_XP
#include "dn2cpp_xp_files.h"

extern "C" uint8_t WINAPI dn2cpp_win_CreateSymbolicLinkW(void* link, void* target, int32_t flags)
{
    using Create = BOOLEAN (WINAPI*)(LPCWSTR, LPCWSTR, DWORD);
    DN2CPP_LOCAL_STATIC(auto, create, dn2cpp_xp::kernel<Create>("CreateSymbolicLinkW"));
    // A hard link or a junction has different lifetime and path semantics.
    if (!create) dn2cpp_throw_platform_not_supported("Windows symbolic links require Vista or later");
    return create(static_cast<LPCWSTR>(link), static_cast<LPCWSTR>(target), flags);
}

extern "C" uint32_t WINAPI dn2cpp_win_GetFinalPathNameByHandleW(intptr_t file, void* output,
    uint32_t capacity, uint32_t flags)
{
    using Query = DWORD (WINAPI*)(HANDLE, LPWSTR, DWORD, DWORD);
    DN2CPP_LOCAL_STATIC(auto, query, dn2cpp_xp::kernel<Query>("GetFinalPathNameByHandleW"));
    auto handle = reinterpret_cast<HANDLE>(file);
    auto buffer = static_cast<wchar_t*>(output);
    if (query) return query(handle, buffer, capacity, flags);
    return dn2cpp_xp::final_path(handle, buffer, capacity, flags);
}

extern "C" int32_t WINAPI dn2cpp_win_GetFileInformationByHandleEx(intptr_t file, int32_t kind, void* out, uint32_t size)
{
    using Get = BOOL (WINAPI*)(intptr_t, int32_t, void*, uint32_t);
    DN2CPP_LOCAL_STATIC(auto, get, dn2cpp_xp::kernel<Get>("GetFileInformationByHandleEx"));
    if (get) return get(file, kind, out, size);
    return dn2cpp_xp::file_information(file, kind, out, size, false);
}

extern "C" int32_t WINAPI dn2cpp_win_SetFileInformationByHandle(intptr_t file, int32_t kind, void* data, uint32_t size)
{
    using Set = BOOL (WINAPI*)(intptr_t, int32_t, void*, uint32_t);
    DN2CPP_LOCAL_STATIC(auto, set, dn2cpp_xp::kernel<Set>("SetFileInformationByHandle"));
    if (set) return set(file, kind, data, size);
    return dn2cpp_xp::file_information(file, kind, data, size, true);
}

extern "C" int32_t WINAPI dn2cpp_win_CancelIoEx(intptr_t file, void* overlapped)
{
    using Cancel = BOOL (WINAPI*)(intptr_t, void*);
    DN2CPP_LOCAL_STATIC(auto, cancel, dn2cpp_xp::kernel<Cancel>("CancelIoEx"));
    if (cancel) return cancel(file, overlapped);
    return dn2cpp_xp::cancel_io(reinterpret_cast<HANDLE>(file), static_cast<OVERLAPPED*>(overlapped));
}

extern "C" int32_t WINAPI dn2cpp_win_CancelSynchronousIo(intptr_t thread)
{
    using Cancel = BOOL (WINAPI*)(intptr_t);
    DN2CPP_LOCAL_STATIC(auto, cancel, dn2cpp_xp::kernel<Cancel>("CancelSynchronousIo"));
    return cancel ? cancel(thread) : dn2cpp_xp::file_unavailable();
}

void dn2cpp_win_check_sync_pipe(intptr_t file)
{
    DN2CPP_LOCAL_STATIC(auto, cancel, dn2cpp_xp::kernel<FARPROC>("CancelSynchronousIo"));
    if (!cancel && ::GetFileType(reinterpret_cast<HANDLE>(file)) == FILE_TYPE_PIPE)
        dn2cpp_throw_platform_not_supported("Cancelable synchronous pipe I/O requires Windows Vista or later. Use an overlapped pipe.");
}

extern "C" int32_t WINAPI dn2cpp_win_SetFileCompletionNotificationModes(intptr_t file, uint8_t flags)
{
    using Set = BOOL (WINAPI*)(intptr_t, uint8_t);
    DN2CPP_LOCAL_STATIC(auto, set, dn2cpp_xp::kernel<Set>("SetFileCompletionNotificationModes"));
    // False leaves normal IOCP notifications enabled, including synchronous
    // completions. The socket PAL uses this result to choose its wait path.
    return set ? set(file, flags) : dn2cpp_xp::file_unavailable();
}

// The portable pool binds through BindIoCompletionCallback on XP. Keep
// CoreLib's native threadpool-only branches loadable without a Vista import.
extern "C" intptr_t WINAPI dn2cpp_win_CreateThreadpoolIo(intptr_t file, void* callback, intptr_t context, intptr_t env)
{
    using Create = intptr_t (WINAPI*)(intptr_t, void*, intptr_t, intptr_t);
    DN2CPP_LOCAL_STATIC(auto, create, dn2cpp_xp::kernel<Create>("CreateThreadpoolIo"));
    if (create) return create(file, callback, context, env);
    ::SetLastError(ERROR_CALL_NOT_IMPLEMENTED);
    return 0;
}

using IoAction = void (WINAPI*)(intptr_t);
static void dispatch_io(IoAction action, intptr_t io)
{
    if (!action) dn2cpp_throw_platform_not_supported("Native thread pool I/O requires Windows Vista");
    action(io);
}

extern "C" void WINAPI dn2cpp_win_StartThreadpoolIo(intptr_t io)
{
    dispatch_io(dn2cpp_xp::kernel<IoAction>("StartThreadpoolIo"), io);
}
extern "C" void WINAPI dn2cpp_win_CancelThreadpoolIo(intptr_t io)
{
    dispatch_io(dn2cpp_xp::kernel<IoAction>("CancelThreadpoolIo"), io);
}
extern "C" void WINAPI dn2cpp_win_CloseThreadpoolIo(intptr_t io)
{
    dispatch_io(dn2cpp_xp::kernel<IoAction>("CloseThreadpoolIo"), io);
}
#endif
