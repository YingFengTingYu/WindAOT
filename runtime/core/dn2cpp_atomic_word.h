#pragma once

#include <atomic>
#include <type_traits>

// VC 11/12's atomic<T*> stores through void*, discarding const when T
// is qualified. Preserve the pointee qualification at the runtime boundary.
#if defined(DN2CPP_LEGACY_WINDOWS)
template<class T>
class Dn2CppAtomicConstPtr
{
    std::atomic<T*> ptr;
public:
    Dn2CppAtomicConstPtr() : ptr(nullptr) {}
    explicit Dn2CppAtomicConstPtr(const T* value) : ptr(const_cast<T*>(value)) {}
    const T* load(std::memory_order order) const { return ptr.load(order); }
    void store(const T* value, std::memory_order order) { ptr.store(const_cast<T*>(value), order); }
    bool compare_exchange_strong(const T*& expected, const T* value,
                                 std::memory_order success = std::memory_order_seq_cst,
                                 std::memory_order failure = std::memory_order_seq_cst)
    {
        T* prior = const_cast<T*>(expected);
        bool result = ptr.compare_exchange_strong(prior, const_cast<T*>(value), success, failure);
        expected = prior;
        return result;
    }
    bool compare_exchange_weak(const T*& expected, const T* value,
                               std::memory_order success, std::memory_order failure)
    {
        T* prior = const_cast<T*>(expected);
        bool result = ptr.compare_exchange_weak(prior, const_cast<T*>(value), success, failure);
        expected = prior;
        return result;
    }
};
#else
template<class T> using Dn2CppAtomicConstPtr = std::atomic<const T*>;
#endif

// Only for slots whose contract requires an always lock-free scalar.
// ARMv5 GCC reports "sometimes" even for aligned words. The verified
// Bionic r16b and Linux glibc/musl EABI GCC toolchains lower their ARMv5 __sync
// routines to Linux's kuser_cmpxchg and kuser_memory_barrier, which the
// target libc also relies on. Unlike a generic libatomic fallback, neither may
// take a lock held by a suspended thread or an interrupted signal handler.
#if defined(__linux__) && (defined(__BIONIC__) || defined(__GLIBC__) || defined(DN2CPP_LINUX_MUSL)) && defined(__arm__) \
    && (defined(__ARM_ARCH_5TE__) || defined(__ARM_ARCH_5TEJ__)) && defined(__ARM_EABI__) \
    && defined(__ARMEL__) && defined(__GNUC__) && !defined(__ARM_PCS_VFP)
template<class T>
struct Dn2CppWordLockFree : std::integral_constant<bool,
    (std::is_pointer<T>::value || std::is_same<T, int>::value || std::is_same<T, unsigned>::value)
    && sizeof(T) == 4 && alignof(T) == 4> {};

template<class T>
class Dn2CppAtomicWord
{
    static_assert(Dn2CppWordLockFree<T>::value, "ARMv5 requires a naturally aligned 32-bit word");
    T value_;

public:
    Dn2CppAtomicWord() noexcept = default;
    constexpr Dn2CppAtomicWord(T value) noexcept : value_(value) {}
    Dn2CppAtomicWord(const Dn2CppAtomicWord&) = delete;
    Dn2CppAtomicWord& operator=(const Dn2CppAtomicWord&) = delete;
    constexpr bool is_lock_free() const noexcept { return true; }

    // Single-copy aligned word accesses. The low register constraint also
    // works in Thumb-1. Never split the slot or turn a load into a write.
    T load(std::memory_order order = std::memory_order_seq_cst) const noexcept
    {
        T value;
        if (order == std::memory_order_seq_cst)
            __sync_synchronize();
        __asm__ __volatile__("ldr %0, [%1]" : "=l"(value) : "l"(&value_) : "memory");
        if (order != std::memory_order_relaxed)
            __sync_synchronize();
        return value;
    }

    void store(T value, std::memory_order order = std::memory_order_seq_cst) noexcept
    {
        if (order != std::memory_order_relaxed)
            __sync_synchronize();
        __asm__ __volatile__("str %0, [%1]" : : "l"(value), "l"(&value_) : "memory");
        if (order == std::memory_order_seq_cst)
            __sync_synchronize();
    }

    operator T() const noexcept { return load(); }
    T operator=(T value) noexcept { store(value); return value; }

    // The __sync fetch operations are full barriers. Test-and-set is only
    // acquire, so precede it with a release barrier even for relaxed callers.
    T exchange(T value, std::memory_order = std::memory_order_seq_cst) noexcept
    {
        __sync_synchronize();
        return __sync_lock_test_and_set(&value_, value);
    }
    T fetch_add(T value, std::memory_order = std::memory_order_seq_cst) noexcept
    {
        return __sync_fetch_and_add(&value_, value);
    }
    T fetch_sub(T value, std::memory_order = std::memory_order_seq_cst) noexcept
    {
        return __sync_fetch_and_sub(&value_, value);
    }
    T fetch_or(T value, std::memory_order = std::memory_order_seq_cst) noexcept
    {
        return __sync_fetch_and_or(&value_, value);
    }
};
#else
#if defined(DN2CPP_LEGACY_WINDOWS)
template<class T> struct Dn2CppAtomicStorage { using type = std::atomic<T>; };
template<class T> struct Dn2CppAtomicStorage<const T*> { using type = Dn2CppAtomicConstPtr<T>; };
template<class T> using Dn2CppAtomicWord = typename Dn2CppAtomicStorage<T>::type;
#else
template<class T>
using Dn2CppAtomicWord = std::atomic<T>;
#endif

template<class T>
struct Dn2CppWordLockFree : std::integral_constant<bool,
    std::is_pointer<T>::value ? ATOMIC_POINTER_LOCK_FREE == 2 :
    (std::is_same<T, int>::value || std::is_same<T, unsigned>::value) && ATOMIC_INT_LOCK_FREE == 2> {};
#endif
