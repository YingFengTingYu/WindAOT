#pragma once

#include <windows.h>
#include "../../dn2cpp_local_static.h"

// Keep desktop downlevel probes out of the Store/Phone API partitions.
#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0600
#define DN2CPP_WIN32_XP 1

namespace dn2cpp_xp
{
void* shell_import(const char* assembly, const char* module, const char* entry);
using StartIo = BOOL (*)(void*);
BOOL issue_io(HANDLE file, OVERLAPPED* operation, StartIo start, void* parameters);
template<class Start> BOOL issue_io(HANDLE file, OVERLAPPED* operation, Start start)
{
    // issue_io returns only after the issuer has consumed the call arguments.
    return issue_io(file, operation, [](void* p) -> BOOL { return (*static_cast<Start*>(p))(); }, &start);
}
void complete_io(OVERLAPPED* operation);
BOOL cancel_io(HANDLE file, OVERLAPPED* operation);

template<class T> inline T kernel(const char* name)
{
    return reinterpret_cast<T>(::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), name));
}
}
#endif
