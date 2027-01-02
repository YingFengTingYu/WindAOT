// C++11 code emitted by clang-cl uses the MSVC thread-safe local static
// ABI. VC11 and VC12 predate it. A zero guard is uninitialized, -1 means
// in progress, and a completed guard is the epoch of its initialization.
#include <windows.h>
#include <climits>
#include <exception>

#if defined(_M_ARM) && !defined(__clang__)
// On ARM32 the VC11/12 EH array helpers encode their element count as
// int (H), v143 as unsigned int (I). Both pass the same 32-bit register,
// and no C++ object in this image can occupy more than INT_MAX bytes.
#pragma comment(linker, "/alternatename:??_L@YAXPAXIIP6AX0@Z1@Z=??_L@YAXPAXIHP6AX0@Z1@Z")
#pragma comment(linker, "/alternatename:??_M@YAXPAXIIP6AX0@Z@Z=??_M@YAXPAXIHP6AX0@Z@Z")
#endif

namespace {
SRWLOCK lock = SRWLOCK_INIT;
CONDITION_VARIABLE changed = CONDITION_VARIABLE_INIT;
int epoch = INT_MIN;
}

extern "C" {
// Phone 8.0/8.1 import libraries resolve GetCPInfo but the public app
// contracts exclude it. Report the failed query without writing a CPINFO.
// CoreLib Marshal.GetSystemMaxDBCSCharSize handles this case itself.
BOOL WINAPI windaot_GetCPInfo(UINT, void*)
{
    SetLastError(ERROR_NOT_SUPPORTED);
    return FALSE;
}

__declspec(thread) int _Init_thread_epoch = INT_MIN;

void __cdecl _Init_thread_header(int* guard)
{
    AcquireSRWLockExclusive(&lock);
    while (*guard == -1)
        SleepConditionVariableSRW(&changed, &lock, INFINITE, 0);
    if (*guard == 0) *guard = -1;
    else _Init_thread_epoch = epoch;
    ReleaseSRWLockExclusive(&lock);
}

void __cdecl _Init_thread_footer(int* guard)
{
    AcquireSRWLockExclusive(&lock);
    _Init_thread_epoch = *guard = ++epoch;
    ReleaseSRWLockExclusive(&lock);
    WakeAllConditionVariable(&changed);
}

void __cdecl _Init_thread_abort(int* guard)
{
    AcquireSRWLockExclusive(&lock);
    *guard = 0;
    ReleaseSRWLockExclusive(&lock);
    WakeAllConditionVariable(&changed);
}

__declspec(noreturn) void __cdecl __std_terminate()
{
    std::terminate();
}
}
