namespace WindAOT;

internal static partial class RuntimeText
{
    // Value-type storage can be packed and is ordered by the target ABI. Never
    // reinterpret it as an aligned compiler integer or as a host-order struct.
    internal const string WideMath = """
        struct WideWords { uint64_t lo, hi; };
        template<class T> static inline WideWords wide_words(const T& value) {
            static_assert(sizeof(T) == 16, "Expected a 128-bit value");
            const byte* p = value.bytes;
            return {load<uint64_t>(p + (target_little_endian ? 0 : 8)),
                    load<uint64_t>(p + (target_little_endian ? 8 : 0))};
        }
        template<class T> static inline T wide_value(WideWords value) {
            static_assert(sizeof(T) == 16, "Expected a 128-bit value");
            T result;
            store<uint64_t>(addr(result) + (target_little_endian ? 0 : 8), value.lo);
            store<uint64_t>(addr(result) + (target_little_endian ? 8 : 0), value.hi);
            return result;
        }
        static inline WideWords wide_signed(uint64_t bits) {
            return {bits, 0 - (bits >> 63)};
        }
        static inline WideWords wide_add(WideWords x, WideWords y) {
            const uint64_t lo = x.lo + y.lo;
            return {lo, x.hi + y.hi + (lo < x.lo)};
        }
        static inline WideWords wide_sub(WideWords x, WideWords y) {
            return {x.lo - y.lo, x.hi - y.hi - (x.lo < y.lo)};
        }
        static inline WideWords wide_neg(WideWords x) {
            return {0 - x.lo, 0 - x.hi - (x.lo != 0)};
        }
        static inline WideWords wide_mul(WideWords x, WideWords y) {
            uint64_t lo;
            const uint64_t hi = big_mul(x.lo, y.lo, addr(lo), false);
            return {lo, hi + x.hi * y.lo + x.lo * y.hi};
        }
        static inline WideWords wide_shl(WideWords x, uint32_t n) {
            n &= 127;
            if (!n) return x;
            if (n >= 64) return {0, x.lo << (n - 64)};
            return {x.lo << n, (x.hi << n) | (x.lo >> (64 - n))};
        }
        static inline WideWords wide_shr(WideWords x, uint32_t n, bool sign) {
            n &= 127;
            if (!n) return x;
            const uint64_t upper = sign ? arithmetic_shift(x.hi, n) : x.hi >> (n & 63);
            if (n >= 64) return {upper, sign ? 0 - (x.hi >> 63) : 0};
            return {(x.lo >> n) | (x.hi << (64 - n)), upper};
        }
        static inline bool wide_less(WideWords x, WideWords y) {
            return x.hi == y.hi ? x.lo < y.lo : x.hi < y.hi;
        }
        static inline uint32_t wide_clz(WideWords x) {
            return x.hi ? leading_zeroes(x.hi) : 64u + leading_zeroes(x.lo);
        }
        // Both inputs are magnitudes, and the divisor is nonzero.
        static inline WideWords wide_unsigned_div(WideWords x, WideWords y, bool rem) {
            if (!(x.hi | y.hi)) return {rem ? x.lo % y.lo : x.lo / y.lo, 0};
        #if defined(WA_INT128_MATH)
            const __uint128_t a = (__uint128_t(x.hi) << 64) | x.lo;
            const __uint128_t b = (__uint128_t(y.hi) << 64) | y.lo;
            const __uint128_t value = rem ? a % b : a / b;
            return {uint64_t(value), uint64_t(value >> 64)};
        #else
        #if defined(WA_X64_MATH) && _MSC_VER >= 1920 && !defined(__clang__)
            if (!y.hi) {
                // Reduce the upper half first. _udiv128 requires a 64-bit quotient.
                uint64_t qhi = 0, r;
                if (x.hi >= y.lo) { qhi = x.hi / y.lo; x.hi %= y.lo; }
                const uint64_t qlo = _udiv128(x.hi, x.lo, y.lo, &r);
                if (rem) return {r, 0};
                return {qlo, qhi};
            }
        #endif
            WideWords quotient = {0, 0};
            if (wide_less(x, y)) return rem ? x : quotient;
            // Align the two leading bits. Only visit possible quotient bits.
            uint32_t shift = wide_clz(y) - wide_clz(x);
            y = wide_shl(y, shift);
            for (;;) {
                if (!wide_less(x, y)) {
                    x = wide_sub(x, y);
                    if (shift < 64) quotient.lo |= uint64_t(1) << shift;
                    else quotient.hi |= uint64_t(1) << (shift - 64);
                }
                if (shift == 0) break;
                --shift;
                y = wide_shr(y, 1, false);
            }
            return rem ? x : quotient;
        #endif
        }
        static inline WideWords wide_div(WideWords x, WideWords y, bool sign, bool rem) {
            if (!(y.lo | y.hi)) { raise(E_DivideByZeroException); return {}; }
            if (sign && x.hi == (uint64_t(1) << 63) && !x.lo && (y.hi & y.lo) == UINT64_MAX) {
                raise(E_OverflowException); return {};
            }
            const bool neg_x = sign && (x.hi >> 63), neg_y = sign && (y.hi >> 63);
            WideWords value = wide_unsigned_div(neg_x ? wide_neg(x) : x, neg_y ? wide_neg(y) : y, rem);
            return (rem ? neg_x : neg_x != neg_y) ? wide_neg(value) : value;
        }
        """;
}
