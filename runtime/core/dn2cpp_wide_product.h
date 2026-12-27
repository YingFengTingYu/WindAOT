#pragma once

#include <cstdint>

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
