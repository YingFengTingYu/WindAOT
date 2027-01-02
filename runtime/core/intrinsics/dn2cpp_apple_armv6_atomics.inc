// Darwin ARMv6 lays out managed 64-bit fields on four-byte boundaries.
// Clang emits __atomic helpers for these operations that early iOS lacks.
// Use one lock for all long, ulong and double accesses, including aligned
// ones. Pointer-sized GC and signal-handler operations stay lock-free.
// Also compiled by the CMake link probe.
#include <stdint.h>
#include <cstring>
#include <pthread.h>

namespace {
pthread_mutex_t apple_armv6_i8_mutex = PTHREAD_MUTEX_INITIALIZER;

struct AppleArmv6I8Lock
{
    AppleArmv6I8Lock() noexcept
    {
        if (pthread_mutex_lock(&apple_armv6_i8_mutex) != 0) __builtin_trap();
        __atomic_thread_fence(__ATOMIC_SEQ_CST);
    }
    ~AppleArmv6I8Lock()
    {
        __atomic_thread_fence(__ATOMIC_SEQ_CST);
        if (pthread_mutex_unlock(&apple_armv6_i8_mutex) != 0) __builtin_trap();
    }
    AppleArmv6I8Lock(const AppleArmv6I8Lock&) = delete;
    AppleArmv6I8Lock& operator=(const AppleArmv6I8Lock&) = delete;

    // Locations can also point into a double. Access the object representation.
    uint64_t load(const void* p) const noexcept
    {
        uint64_t bits;
        std::memcpy(&bits, p, sizeof bits);
        return bits;
    }
    void store(void* p, uint64_t bits) const noexcept
    {
        std::memcpy(p, &bits, sizeof bits);
    }
};
}

static inline uint64_t dn2cpp_atomic_load_u8(const uint64_t* p)
{
    return AppleArmv6I8Lock().load(p);
}

static inline void dn2cpp_atomic_store_u8(uint64_t* p, uint64_t v)
{
    AppleArmv6I8Lock().store(p, v);
}

static inline int64_t dn2cpp_atomic_cmpxchg_i8(int64_t* loc, int64_t expected, int64_t value)
{
    AppleArmv6I8Lock lock;
    const auto old = lock.load(loc);
    if (old == static_cast<uint64_t>(expected)) lock.store(loc, value);
    return static_cast<int64_t>(old);
}

static inline int64_t dn2cpp_atomic_exchange_i8(int64_t* loc, int64_t value)
{
    AppleArmv6I8Lock lock;
    const auto old = lock.load(loc);
    lock.store(loc, value);
    return static_cast<int64_t>(old);
}

static inline int64_t dn2cpp_atomic_add_i8(int64_t* loc, int64_t value)
{
    AppleArmv6I8Lock lock;
    const auto sum = lock.load(loc) + static_cast<uint64_t>(value);
    lock.store(loc, sum);
    return static_cast<int64_t>(sum);
}

static inline int64_t dn2cpp_atomic_or_i8(int64_t* loc, int64_t value)
{
    AppleArmv6I8Lock lock;
    const auto old = lock.load(loc);
    lock.store(loc, old | static_cast<uint64_t>(value));
    return static_cast<int64_t>(old);
}

static inline int64_t dn2cpp_atomic_and_i8(int64_t* loc, int64_t value)
{
    AppleArmv6I8Lock lock;
    const auto old = lock.load(loc);
    lock.store(loc, old & static_cast<uint64_t>(value));
    return static_cast<int64_t>(old);
}
