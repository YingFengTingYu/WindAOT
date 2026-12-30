// Exercise the same no-timeout syscall path as the Linux PAL.
// A mismatched comparand must give EAGAIN and an empty wake returns zero.
#include "../../runtime/core/platform/posix/dn2cpp_futex_linux.h"
#include <cerrno>
#include <cstdio>

int main()
{
    int32_t value = 1;
    errno = 0;
    long wait = dn2cpp_futex_untimed(&value, FUTEX_WAIT_PRIVATE, 0);
    if (wait != -1 || errno != EAGAIN) return 1;
    if (dn2cpp_futex_untimed(&value, FUTEX_WAKE_PRIVATE, 1) != 0) return 2;
#if defined(SYS_futex)
    std::printf("PASS futex=%ld\n", static_cast<long>(SYS_futex));
#else
    std::printf("PASS futex_time64=%ld\n", static_cast<long>(SYS_futex_time64));
#endif
    return 0;
}
