// Linux backing store for the .NET 11 WaitSubsystem's named mutexes.
// The on-disk ABI is shared with CoreCLR and NativeAOT. Use the target's
// pthread types and alignment, even when the conversion host is different.
// ABI reference: dotnet/runtime, src/native/libs/System.Native/pal_crossprocessmutex.h.
#if defined(__linux__) && !defined(__ANDROID__)
#include <pthread.h>
// Bionic does not provide the robust process-shared pthread mutex ABI.
#if !defined(__BIONIC__)
#include "platform/dn2cpp_unix_errno.h"
#include <cstddef>
#include <cstdint>
#include <ctime>
#include <dlfcn.h>
#include <limits>

namespace
{
struct SharedMutex
{
    pthread_mutex_t lock;
    uint32_t process;
    uint64_t thread;
    uint8_t abandoned;
};
static_assert(offsetof(SharedMutex, process) == sizeof(pthread_mutex_t), "shared PID offset");
static_assert(offsetof(SharedMutex, abandoned) == offsetof(SharedMutex, thread) + 8, "shared abandoned flag");

int lock_with_timeout(pthread_mutex_t* lock, int32_t ms)
{
    if (ms < 0) return pthread_mutex_lock(lock);
    if (!ms) return pthread_mutex_trylock(lock);

    // Pick a monotonic deadline when supported without imposing a newer
    // glibc requirement on programs targeting older systems.
    using ClockLock = int (*)(pthread_mutex_t*, clockid_t, const timespec*);
#if defined(__USE_TIME_BITS64) && defined(__TIMESIZE) && __TIMESIZE == 32
    // The public symbol uses the old 32-bit timespec on this libc.
    static const ClockLock lockAt = nullptr;
#else
    static const auto lockAt = reinterpret_cast<ClockLock>(dlsym(RTLD_DEFAULT, "pthread_mutex_clocklock"));
#endif
    timespec until;
    const clockid_t clock = lockAt ? CLOCK_MONOTONIC : CLOCK_REALTIME;
    if (clock_gettime(clock, &until) != 0) return errno;
    const long ns = until.tv_nsec + (ms % 1000) * 1000000L;
    time_t add = ms / 1000 + ns / 1000000000L;
    if (until.tv_sec > std::numeric_limits<time_t>::max() - add) return EOVERFLOW;
    until.tv_sec += add;
    until.tv_nsec = ns % 1000000000L;
    return lockAt ? lockAt(lock, clock, &until) : pthread_mutex_timedlock(lock, &until);
}
}

extern "C" {
int32_t SystemNative_LowLevelCrossProcessMutex_Size()
{
    return static_cast<int32_t>(sizeof(SharedMutex));
}

int32_t SystemNative_LowLevelCrossProcessMutex_Init(SharedMutex* m)
{
    m->process = UINT32_MAX;
    m->thread = UINT64_MAX;
    m->abandoned = 0;
    pthread_mutexattr_t attr;
    int rc = pthread_mutexattr_init(&attr);
    if (rc) return dn2cpp_pal_error_from_platform(rc);
    rc = pthread_mutexattr_setpshared(&attr, PTHREAD_PROCESS_SHARED);
    if (!rc) rc = pthread_mutexattr_settype(&attr, PTHREAD_MUTEX_RECURSIVE);
    if (!rc) rc = pthread_mutexattr_setrobust(&attr, PTHREAD_MUTEX_ROBUST);
    if (!rc) rc = pthread_mutex_init(&m->lock, &attr);
    pthread_mutexattr_destroy(&attr);
    return dn2cpp_pal_error_from_platform(rc);
}

int32_t SystemNative_LowLevelCrossProcessMutex_Acquire(SharedMutex* m, int32_t ms)
{
    int rc = lock_with_timeout(&m->lock, ms);
    if (rc == EOWNERDEAD)
    {
        // Return EOWNERDEAD to CoreLib even after repairing the pthread
        // mutex. The managed caller owns it and must report abandonment.
        int recovered = pthread_mutex_consistent(&m->lock);
        if (recovered)
        {
            pthread_mutex_unlock(&m->lock);
            rc = recovered;
        }
    }
    return dn2cpp_pal_error_from_platform(rc);
}

int32_t SystemNative_LowLevelCrossProcessMutex_Release(SharedMutex* m)
{
    return dn2cpp_pal_error_from_platform(pthread_mutex_unlock(&m->lock));
}

int32_t SystemNative_LowLevelCrossProcessMutex_Destroy(SharedMutex* m)
{
    return dn2cpp_pal_error_from_platform(pthread_mutex_destroy(&m->lock));
}

void SystemNative_LowLevelCrossProcessMutex_GetOwnerProcessAndThreadId(
    SharedMutex* m, uint32_t* process, uint64_t* thread)
{
    *process = __atomic_load_n(&m->process, __ATOMIC_RELAXED);
    *thread = __atomic_load_n(&m->thread, __ATOMIC_RELAXED);
}

void SystemNative_LowLevelCrossProcessMutex_SetOwnerProcessAndThreadId(
    SharedMutex* m, uint32_t process, uint64_t thread)
{
    __atomic_store_n(&m->process, process, __ATOMIC_RELAXED);
    __atomic_store_n(&m->thread, thread, __ATOMIC_RELAXED);
}

uint8_t SystemNative_LowLevelCrossProcessMutex_IsAbandoned(SharedMutex* m)
{
    return __atomic_load_n(&m->abandoned, __ATOMIC_RELAXED);
}

void SystemNative_LowLevelCrossProcessMutex_SetAbandoned(SharedMutex* m, uint8_t value)
{
    __atomic_store_n(&m->abandoned, value, __ATOMIC_RELAXED);
}
}
#elif !defined(__LP64__)
// The source-built 32-bit Linux Bionic packs have no bundled System.Native
// archive. Supply the same explicit unsupported contract as upstream
// pal_crossprocessmutex_unsupported.c (MIT, .NET Foundation). This does not
// implement a robust mutex; managed callers receive PAL EINVAL on use.
#include "platform/dn2cpp_unix_errno.h"
namespace { struct SharedMutex { bool dummy; }; }
extern "C"
{
int32_t SystemNative_LowLevelCrossProcessMutex_Size() { return sizeof(SharedMutex); }
int32_t SystemNative_LowLevelCrossProcessMutex_Init(SharedMutex*) { return dn2cpp_pal_error_from_platform(EINVAL); }
int32_t SystemNative_LowLevelCrossProcessMutex_Acquire(SharedMutex*, int32_t) { return dn2cpp_pal_error_from_platform(EINVAL); }
int32_t SystemNative_LowLevelCrossProcessMutex_Release(SharedMutex*) { return dn2cpp_pal_error_from_platform(EINVAL); }
int32_t SystemNative_LowLevelCrossProcessMutex_Destroy(SharedMutex*) { return dn2cpp_pal_error_from_platform(EINVAL); }
void SystemNative_LowLevelCrossProcessMutex_GetOwnerProcessAndThreadId(SharedMutex*, uint32_t*, uint64_t*) { }
void SystemNative_LowLevelCrossProcessMutex_SetOwnerProcessAndThreadId(SharedMutex*, uint32_t, uint64_t) { }
uint8_t SystemNative_LowLevelCrossProcessMutex_IsAbandoned(SharedMutex*) { return 0; }
void SystemNative_LowLevelCrossProcessMutex_SetAbandoned(SharedMutex*, uint8_t) { }
}
#endif

#endif // Linux non-Android
