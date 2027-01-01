#pragma once

#include <windows.h>

// Keep desktop downlevel probes out of the Store/Phone API partitions.
#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0600
#define DN2CPP_WIN32_XP 1

namespace dn2cpp_xp
{
void complete_pipe(OVERLAPPED* operation);
BOOL cancel_pipe(HANDLE file, OVERLAPPED* operation);

template<class T> inline T kernel(const char* name)
{
    return reinterpret_cast<T>(::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), name));
}
}
#endif
