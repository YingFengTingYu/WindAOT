// C++11 native preflight for Linux ABIs which may require libatomic.
// This checks both object representation and reported lock-free capability.
// A positive is_lock_free result is not a license to use arbitrary locks in a
// signal handler or a substitute for testing GC/finalization and races.
#include <atomic>
#include <cstdint>
#include <cstdio>

int main()
{
    std::atomic<int> i(1);
    std::atomic<void*> p(nullptr);
    std::atomic<uint64_t> w(9);
    std::printf("sizeof_ptr=%zu sizeof_atomic_ptr=%zu align_ptr=%zu align_atomic_ptr=%zu "
                "macro_INT=%d macro_PTR=%d int_lock_free=%d ptr_lock_free=%d uint64_lock_free=%d\n",
        sizeof(void*), sizeof(p), alignof(void*), alignof(decltype(p)),
        ATOMIC_INT_LOCK_FREE, ATOMIC_POINTER_LOCK_FREE,
        i.is_lock_free(), p.is_lock_free(), w.is_lock_free());
    return 0;
}
