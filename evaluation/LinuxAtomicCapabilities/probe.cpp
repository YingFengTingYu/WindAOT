// Linux PAL preflight. int and pointer slots are used by signal handlers
// and the GC. A positive run-time query alone cannot satisfy that contract.
#include "../../runtime/core/dn2cpp_atomic_word.h"
#include <cstdint>
#include <cstdio>

int main()
{
    Dn2CppAtomicWord<int> number(1);
    Dn2CppAtomicWord<void*> pointer(nullptr);
    std::atomic<uint64_t> wide(UINT64_C(0x100000000));
    std::printf("pointer=%zu/%zu atomic_pointer=%zu/%zu macro_int=%d macro_ptr=%d "
                "int_lock_free=%d ptr_lock_free=%d wide_lock_free=%d\n",
                sizeof(void*), alignof(void*), sizeof(pointer), alignof(decltype(pointer)),
                ATOMIC_INT_LOCK_FREE, ATOMIC_POINTER_LOCK_FREE, number.is_lock_free(),
                pointer.is_lock_free(), wide.is_lock_free());
    if (sizeof(pointer) != sizeof(void*) || alignof(decltype(pointer)) != alignof(void*) ||
        sizeof(number) != sizeof(int) || alignof(decltype(number)) != alignof(int))
        return 1;
    if (!Dn2CppWordLockFree<int>::value || !Dn2CppWordLockFree<void*>::value ||
        !number.is_lock_free() || !pointer.is_lock_free())
        return 2;
    if (number.fetch_add(3) != 1 || number.load() != 4 || pointer.exchange(&wide) ||
        pointer.load() != &wide)
        return 3;
    uint64_t expected = UINT64_C(0x100000001);
    if (wide.fetch_add(1) != expected - 1 || !wide.compare_exchange_strong(expected, 5) ||
        wide.exchange(7) != 5 || wide.load() != 7)
        return 4;
    // The compiler may inline every word and doubleword operation above,
    // yet still need a runtime library for these two widths.
    std::atomic<uint8_t> byte(0x80);
    std::atomic<uint16_t> half(0x8000);
    if (byte.fetch_or(1) != 0x80 || byte.exchange(0) != 0x81 || byte.load() ||
        half.fetch_or(1) != 0x8000 || half.exchange(0) != 0x8001 || half.load())
        return 5;
    return 0;
}
