#pragma once

#include <cstdint>
#include <cstring>

// Four 32-bit partial products. The middle column needs the carry from
// the low column and up to two carry bits of its own.
struct Dn2CppWideProduct
{
    uint64_t low, high;
};

static inline Dn2CppWideProduct dn2cpp_unsigned_product(uint64_t a, uint64_t b)
{
    uint64_t a0 = (uint32_t)a, a1 = a >> 32, b0 = (uint32_t)b, b1 = b >> 32;
    uint64_t p00 = a0 * b0, p01 = a0 * b1, p10 = a1 * b0, p11 = a1 * b1;
    uint64_t mid = (p00 >> 32) + (uint32_t)p01 + (uint32_t)p10;
    return { (mid << 32) | (uint32_t)p00, p11 + (p01 >> 32) + (p10 >> 32) + (mid >> 32) };
}

static inline Dn2CppWideProduct dn2cpp_signed_product(int64_t a, int64_t b)
{
    // Sign extension contributes only to the upper word.
    auto product = dn2cpp_unsigned_product((uint64_t)a, (uint64_t)b);
    if (a < 0) product.high -= (uint64_t)b;
    if (b < 0) product.high -= (uint64_t)a;
    return product;
}

// NDK r16b Clang emits __mulodi4 for signed 64-bit multiplication on MIPS
// O32 and ARMv5. Their libgcc lacks it. The product fits if and only if
// its high word is the sign extension of its low word.
static inline bool dn2cpp_mul_overflow_i64(int64_t a, int64_t b, int64_t* result)
{
#if defined(DN2CPP_PORTABLE_WIDE) || (defined(_MSC_VER) && !defined(__clang__)) || \
    (defined(__ANDROID__) && defined(__clang__) && __clang_major__ <= 5 && \
     ((defined(__mips__) && defined(_ABIO32) && _MIPS_SIM == _ABIO32) || \
      (defined(__arm__) && __ARM_ARCH == 5)))
    const auto product = dn2cpp_signed_product(a, b);
    std::memcpy(result, &product.low, sizeof(product.low));
    return product.high != ((product.low >> 63) ? UINT64_MAX : 0);
#else
    return __builtin_mul_overflow(a, b, result);
#endif
}
