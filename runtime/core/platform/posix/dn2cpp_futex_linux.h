#pragma once

#include <cstdint>
#include <linux/futex.h>
#include <sys/syscall.h>
#include <unistd.h>

// Both wait and wake pass a null timeout. This makes their calling convention
// identical on ABIs that only expose futex_time64 (including RISC-V ILP32).
// A timed wait would need to select the matching kernel timespec layout.
static inline long dn2cpp_futex_untimed(int32_t* address, int operation, int32_t value)
{
#if defined(SYS_futex)
    const long number = SYS_futex;
#elif defined(SYS_futex_time64)
    const long number = SYS_futex_time64;
#else
#error Linux PAL requires an available futex syscall
#endif
    return ::syscall(number, address, operation, value, nullptr, nullptr, 0);
}
