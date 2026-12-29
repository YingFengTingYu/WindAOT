#pragma once

// Android API 16 has posix_memalign but no public malloc_usable_size.
// Both NativeMemory entry points own the same kind of aligned block.
// Keep a private prefix so realloc never inspects Bionic allocator internals.
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>

struct Dn2CppAndroidAlignedBlock
{
    void* base;
    size_t size;
};

inline void* dn2cpp_android_aligned_alloc(size_t alignment, size_t size)
{
    if (alignment < sizeof(void*) || (alignment & (alignment - 1)) != 0)
        return nullptr;
    // Both sizes are powers of two. Reserving the larger keeps the payload aligned.
    static_assert(sizeof(Dn2CppAndroidAlignedBlock) == 2 * sizeof(void*), "aligned allocation prefix");
    const size_t prefix = alignment < sizeof(Dn2CppAndroidAlignedBlock)
        ? sizeof(Dn2CppAndroidAlignedBlock) : alignment;
    if (size > SIZE_MAX - prefix)
        return nullptr;
    if (size == 0)
        size = 1;
    void* base = nullptr;
    if (::posix_memalign(&base, alignment, size + prefix) != 0)
        return nullptr;
    unsigned char* payload = static_cast<unsigned char*>(base) + prefix;
    const Dn2CppAndroidAlignedBlock block{base, size};
    std::memcpy(payload - sizeof(block), &block, sizeof(block));
    return payload;
}

inline Dn2CppAndroidAlignedBlock dn2cpp_android_aligned_block(void* payload)
{
    Dn2CppAndroidAlignedBlock block;
    std::memcpy(&block, static_cast<unsigned char*>(payload) - sizeof(block), sizeof(block));
    return block;
}
