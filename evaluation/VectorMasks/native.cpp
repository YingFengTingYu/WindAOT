// Compile this file as C++11 with the runtime/core and third_party/highway
// include directories. Run once with DN2CPP_USE_HIGHWAY defined and once without.
#include <dn2cpp.h>
#include <dn2cpp_vectors.h>
#include <cstdio>

static int failures, checks;

template<class T, class U, int N>
static void check(uint64_t pattern, U payload)
{
    static_assert(sizeof(T) == sizeof(U) && std::is_unsigned<U>::value, "lane bits");
    const int lanes = N / sizeof(T);
    const uint64_t expected = pattern & (UINT64_MAX >> (64 - lanes));
    const uint64_t sign = UINT64_C(1) << (8 * sizeof(T) - 1);
    Dn2CppVec<N> v;
    int count = 0, first = -1, last = -1;
    for (int i = 0; i < lanes; ++i) {
        const bool set = ((expected >> i) & 1) != 0;
        const U raw = static_cast<U>((payload & (sign - 1)) | (set ? sign : 0));
        std::memcpy(v.b + i * sizeof(U), &raw, sizeof(U));
        if (set) {
            ++count;
            if (first == -1) first = i;
            last = i;
        }
    }
    ++checks;
    const uint64_t actual = dn2cpp_vec_extract_msb<T>(v);
    if (actual != expected || dn2cpp_vec_count_matches<T>(v) != count ||
        dn2cpp_vec_index_of_first_match<T>(v) != first || dn2cpp_vec_index_of_last_match<T>(v) != last) {
        if (++failures <= 4)
            std::printf("vector=%d lanes=%d expected=%llx actual=%llx\n", N, lanes,
                static_cast<unsigned long long>(expected), static_cast<unsigned long long>(actual));
    }
}

template<class T, class U, int N>
static void vectors()
{
    // The all-clear and all-set patterns exercise both signs of every
    // payload. Float and double include zero, subnormal, infinity and NaN.
    const uint64_t payloads[] = {0, 1, UINT64_MAX, UINT32_C(0x7f800000), UINT32_C(0x7fc12345),
        UINT64_C(0x7ff0000000000000), UINT64_C(0x7ff8123456789abc)};
    for (uint64_t p : payloads) {
        check<T, U, N>(0, static_cast<U>(p));
        check<T, U, N>(UINT64_MAX, static_cast<U>(p));
        check<T, U, N>(UINT64_C(0x8000aa55333c5aa5), static_cast<U>(p));
    }
    for (int i = 0; i < static_cast<int>(N / sizeof(T)); ++i)
        check<T, U, N>(UINT64_C(1) << i, static_cast<U>(i + 3));
}

template<class T, class U>
static void widths()
{
    vectors<T, U, 8>();
    vectors<T, U, 16>();
    vectors<T, U, 32>();
    vectors<T, U, 64>();
}

template<class From, class To, int N>
static void narrow()
{
    Dn2CppVec<N> lo = {}, hi = {};
    const int count = N / sizeof(From);
    const From large = std::numeric_limits<From>::has_infinity
        ? std::numeric_limits<From>::infinity() : std::numeric_limits<From>::max();
    const From small = std::numeric_limits<From>::has_infinity
        ? From(0) - std::numeric_limits<From>::infinity() : std::numeric_limits<From>::lowest();
    for (int i = 0; i < count; ++i) {
        dn2cpp_vec_set<From>(lo, i, i & 1 ? static_cast<From>(i) : small);
        dn2cpp_vec_set<From>(hi, i, i & 1 ? static_cast<From>(count + i) : large);
    }
    const auto plain = dn2cpp_vec_narrow<From, To, N>(lo, hi);
    const auto clamped = dn2cpp_vec_narrow<From, To, N, true>(lo, hi);
    for (int i = 0; i < count * 2; ++i) {
        const From x = i < count ? dn2cpp_vec_get<From>(lo, i) : dn2cpp_vec_get<From>(hi, i - count);
        To expected = static_cast<To>(x);
        if (std::is_integral<From>::value) {
            if (x < static_cast<From>(std::numeric_limits<To>::lowest())) expected = std::numeric_limits<To>::lowest();
            if (x > static_cast<From>(std::numeric_limits<To>::max())) expected = std::numeric_limits<To>::max();
        }
        ++checks;
        if (dn2cpp_vec_get<To>(plain, i) != static_cast<To>(x) || dn2cpp_vec_get<To>(clamped, i) != expected)
            ++failures;
    }
}

template<class From, class To>
static void narrow_widths()
{
    narrow<From, To, 8>();
    narrow<From, To, 16>();
    narrow<From, To, 32>();
    narrow<From, To, 64>();
}

int main()
{
    narrow_widths<int16_t, int8_t>();
    narrow_widths<uint16_t, uint8_t>();
    narrow_widths<int32_t, int16_t>();
    narrow_widths<uint32_t, uint16_t>();
    narrow_widths<int64_t, int32_t>();
    narrow_widths<uint64_t, uint32_t>();
    narrow_widths<double, float>();
    widths<int8_t, uint8_t>();   widths<uint8_t, uint8_t>();
    widths<int16_t, uint16_t>(); widths<uint16_t, uint16_t>();
    widths<int32_t, uint32_t>(); widths<uint32_t, uint32_t>();
    widths<int64_t, uint64_t>(); widths<uint64_t, uint64_t>();
    widths<float, uint32_t>();   widths<double, uint64_t>();
    widths<char16_t, uint16_t>();
    widths<intptr_t, uintptr_t>(); widths<uintptr_t, uintptr_t>();
    std::printf("vector checks=%d failures=%d\n", checks, failures);
    return failures != 0;
}
