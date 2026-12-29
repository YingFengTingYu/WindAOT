// Native Linux preflight for ABIs with only futex_time64 (e.g. RV32).
// A mismatched expected value must give EAGAIN instead of waiting; an empty
// wake must return zero. Both operations intentionally pass no timeout.
#include <cerrno>
#include <cstdint>
#include <cstdio>
#include <linux/futex.h>
#include <sys/syscall.h>
#include <unistd.h>
#if defined(SYS_futex)
#define TEST_FUTEX SYS_futex
#elif defined(SYS_futex_time64)
#define TEST_FUTEX SYS_futex_time64
#else
#error No Linux futex syscall available
#endif
int main()
{
    int32_t value = 1;
    errno = 0;
    long wait = ::syscall(TEST_FUTEX, &value, FUTEX_WAIT_PRIVATE, 0, nullptr, nullptr, 0);
    if (wait != -1 || errno != EAGAIN) return 1;
    long wake = ::syscall(TEST_FUTEX, &value, FUTEX_WAKE_PRIVATE, 1, nullptr, nullptr, 0);
    if (wake != 0) return 2;
    std::printf("futex ABI pass: %ld\n", static_cast<long>(TEST_FUTEX));
    return 0;
}
