#pragma once

#include <cstddef>
#include <cstdint>
#include <cstring>

// The implementation CoreLib may come from a machine of the opposite byte order.
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__
#define DN2CPP_BIG_ENDIAN 1
#else
#define DN2CPP_BIG_ENDIAN 0
#endif

// The spans on each side of this copy are disjoint. An RVA field is always LE,
// even when the same blob is consumed at two different element widths.
inline void dn2cpp_copy_ordered(void* dst, const void* src, size_t count, size_t width, bool little = true)
{
    if (width == 1 || little == !DN2CPP_BIG_ENDIAN)
    {
        std::memcpy(dst, src, count * width);
        return;
    }
    auto out = static_cast<uint8_t*>(dst);
    auto in = static_cast<const uint8_t*>(src);
    for (size_t i = 0; i < count; ++i, in += width, out += width)
        for (size_t j = 0; j < width; ++j)
            out[j] = in[width - 1 - j];
}

// CreateSpan may return a view which escapes the method. Keep one converted
// table per blob and element type, independent of the original byte view.
template<class T, size_t Bytes, const uint8_t* Blob>
inline const T* dn2cpp_rva_span()
{
    if (DN2CPP_BIG_ENDIAN && sizeof(T) > 1)
    {
        struct Table
        {
            T entries[Bytes / sizeof(T)];
            Table() { dn2cpp_copy_ordered(entries, Blob, Bytes / sizeof(T), sizeof(T)); }
        };
        static const Table table;
        return table.entries;
    }
    return reinterpret_cast<const T*>(Blob);
}
