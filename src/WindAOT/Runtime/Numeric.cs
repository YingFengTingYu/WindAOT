namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string Numeric = """
        template<class U> static inline typename std::make_signed<U>::type signed_bits(U bits) {
            return load<typename std::make_signed<U>::type>(&bits);
        }
        static inline float float32(uint32_t bits) { return load<float>(&bits); }
        static inline double float64(uint64_t bits) { return load<double>(&bits); }
        template<class U> static uint32_t leading_zeroes(U x) {
            uint32_t n = 0;
            if (!x) return uint32_t(sizeof(U) * 8);
            for (U mask = U(1) << (sizeof(U) * 8 - 1); !(x & mask); mask >>= 1) ++n;
            return n;
        }
        template<class U> static uint32_t trailing_zeroes(U x) {
            if (!x) return uint32_t(sizeof(U) * 8);
            uint32_t n = 0;
            while (!(x & 1)) { x >>= 1; ++n; }
            return n;
        }
        template<class U> static uint32_t popcount(U x) {
            uint32_t n = 0;
            while (x) { x &= U(x - 1); ++n; }
            return n;
        }
        template<class U> static U rotate(U x, uint32_t n) {
            const uint32_t mask = sizeof(U) * 8 - 1;
            return (x << (n & mask)) | (x >> ((0u - n) & mask));
        }
        template<class U> static U power_of_two(U x) {
            if (!x) return U(0);
            x--;
            for (unsigned i = 1; i < sizeof(U) * 8; i *= 2) x |= x >> i;
            return x + 1;
        }
        static inline uint64_t big_mul(uint64_t x, uint64_t y, byte* low, bool sign) {
            // The out slot can be unaligned. Only pass aligned locals to compiler intrinsics.
        #if defined(WA_X64_MATH)
            if (sign) {
                int64_t high;
                int64_t product = _mul128(signed_bits(x), signed_bits(y), &high);
                store<uint64_t>(low, uint64_t(product));
                return uint64_t(high);
            }
            uint64_t high;
            uint64_t product = _umul128(x, y, &high);
            store<uint64_t>(low, product);
            return high;
        #elif defined(WA_INT128_MATH)
            const __uint128_t product = sign
                ? __uint128_t(__int128_t(signed_bits(x)) * signed_bits(y))
                : __uint128_t(x) * y;
            store<uint64_t>(low, uint64_t(product));
            return uint64_t(product >> 64);
        #else
            // Four 32-bit limbs. All intermediate sums fit in an unsigned 64-bit word.
            uint64_t a = x >> 32, b = uint32_t(x), c = y >> 32, d = uint32_t(y);
            uint64_t bd = b * d;
            uint64_t ad = a * d + (bd >> 32);
            uint64_t bc = b * c + uint32_t(ad);
            store<uint64_t>(low, (bc << 32) | uint32_t(bd));
            uint64_t high = a * c + (ad >> 32) + (bc >> 32);
            if (sign) { if (x >> 63) high -= y; if (y >> 63) high -= x; }
            return high;
        #endif
        }
        template<class F> static F round_mode(F n, uint32_t mode) {
            switch (mode) {
                case 0: return std::nearbyint(n);
                case 1: return std::round(n);
                case 2: return std::trunc(n);
                case 3: return std::floor(n);
                case 4: return std::ceil(n);
                default: raise(E_ArgumentException); return 0;
            }
        }
        template<class U> static inline U arithmetic_shift(U x, unsigned n) {
            n &= sizeof(U) * 8 - 1;
            if (!n) return x;
            U fill = U(0) - (x >> (sizeof(U) * 8 - 1));
            return U((x >> n) | (fill << (sizeof(U) * 8 - n)));
        }
        template<class U> static inline U divide(U a, U b, bool is_unsigned, bool remainder) {
            if (!b) { raise(E_DivideByZeroException); return U(0); }
            if (is_unsigned) return remainder ? U(a % b) : U(a / b);
            if (a == (U(1) << (sizeof(U) * 8 - 1)) && b == ~U(0)) {
                raise(E_OverflowException); return U(0);
            }
            return U(remainder ? signed_bits(a) % signed_bits(b) : signed_bits(a) / signed_bits(b));
        }
        template<class U> static inline U checked_add(U a, U b, bool uns) {
            const U sum = U(a + b);
            if (uns ? sum < a : signed_bits(U((sum ^ a) & (sum ^ b))) < 0) raise(E_OverflowException);
            return sum;
        }
        template<class U> static inline U checked_sub(U a, U b, bool uns) {
            const U diff = U(a - b);
            if (uns ? a < b : signed_bits(U((diff ^ a) & (a ^ b))) < 0) raise(E_OverflowException);
            return diff;
        }
        template<class U> static inline U checked_mul(U a, U b, bool uns) {
            const U sign = U(1) << (sizeof(U) * 8 - 1);
            const U x = !uns && (a & sign) ? U(0) - a : a;
            const U y = !uns && (b & sign) ? U(0) - b : b;
            const U max = uns ? ~U(0) : ((a ^ b) & sign) ? sign : sign - 1;
            if (y && x > max / y) raise(E_OverflowException);
            return U(a * b);
        }
        template<class U, class F> static inline U float_to_int(F x, bool uns, bool checked_value) {
            if (std::isnan(x)) { if (checked_value) raise(E_OverflowException); return 0; }
            const long double y = std::trunc(static_cast<long double>(x));
            const long double bound = std::ldexp(1.0L, int(sizeof(U) * 8) - (uns ? 0 : 1));
            const U sign = U(U(1) << (sizeof(U) * 8 - 1));
            if (y < (uns ? 0 : -bound)) {
                if (checked_value) raise(E_OverflowException);
                return uns ? U(0) : sign;
            }
            if (y >= bound) {
                if (checked_value) raise(E_OverflowException);
                return uns ? U(~U(0)) : U(sign - 1);
            }
            return y < 0 ? U(U(0) - U(-y)) : U(y);
        }
        """;
}
