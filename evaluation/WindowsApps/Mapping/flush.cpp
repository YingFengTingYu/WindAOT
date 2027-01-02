#include "dn2cpp_core.h"
#include <windows.h>
#include <cassert>
#include <cerrno>
#include <fcntl.h>
#include <io.h>
#include <share.h>
#include <sys/stat.h>
#ifdef NDEBUG
#error This probe requires assertions.
#endif

static int calls, waits, yields, conflicts;
static DWORD finalError;
static uint8_t region[8];
static BOOL TestFlush(LPCVOID address, SIZE_T bytes)
{
    assert(address == region && bytes == sizeof(region));
    DWORD error = ++calls <= conflicts ? ERROR_LOCK_VIOLATION : finalError;
    SetLastError(error);
    return error == 0;
}
void dn2cpp_thread_sleep(int32_t delay) { assert(delay == (1 << waits)); ++waits; }
int32_t dn2cpp_thread_yield() { return ++yields; }

// Test the Windows PAL in isolation. Substitute the OS flush call and the
// final throw sites, retaining the real Win32 error classification.
#define FlushViewOfFile TestFlush
#define dn2cpp_throw_of(type) throw 1
#define dn2cpp_throw_sr0(type, key) throw 2
#define dn2cpp_mmap_file_dispose local_dispose
#define dn2cpp_mmap_view_flush local_flush
// Limit linkage to the single tested entry point and its helpers.
namespace {
#include "platform/windows/dn2cpp_mmap_windows.cpp"
}
#undef dn2cpp_mmap_view_flush
#undef dn2cpp_mmap_file_dispose
#undef dn2cpp_throw_sr0
#undef dn2cpp_throw_of
#undef FlushViewOfFile

static void test(int locks, DWORD last, int result, int attempts, int sleeps, int spins)
{
    calls = waits = yields = 0;
    conflicts = locks;
    finalError = last;
    Dn2CppMappedView view = { region + 1, region, sizeof(region), 2, 0 };
    int raised = 0;
    try { local_flush(view); }
    catch (int code) { raised = code; }
    assert(raised == result && calls == attempts && waits == sleeps && yields == spins);
}

int main()
{
    test(0, 0, 0, 1, 0, 0);
    test(0, ERROR_WRITE_FAULT, 1, 1, 0, 0);
    test(0, ERROR_ACCESS_DENIED, 2, 1, 0, 0);
    test(1, 0, 0, 2, 1, 0);
    test(2, ERROR_WRITE_FAULT, 1, 3, 1, 1);
    test(21, 0, 0, 22, 2, 20);
    test(301, 0, 1, 301, 15, 300);
    return 0;
}
