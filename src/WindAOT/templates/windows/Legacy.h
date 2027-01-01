// Use the historical CRT and SDK with a C++11-capable code generator.
// Keep the compatibility definitions out of modern SDK builds.
#pragma once
#if !defined(DN2CPP_LEGACY_WINDOWS) || !defined(WIND_CRT_VERSION)
#error Use the matching historical VC and Windows SDK
#endif
#if defined(_M_ARM) && defined(__cplusplus) && WIND_CRT_VERSION == 1700
// VC11 yvals.h compares front-end versions, unlike VC12 which tags its
// own STL ABI. This one mixed toolchain deliberately uses v143 codegen
// with VC11 headers and binaries. Keep the real _MSC_VER, CRT linkage
// and iterator-mode checks, and identify this combination in the objects.
#if _MSC_VER < 1930 || _MSC_VER >= 1950 || !defined(_DLL) || defined(_DEBUG)
#error The VC11 ARM bridge requires a v143 compiler with the release DLL CRT
#endif
#define _ALLOW_MSC_VER_MISMATCH
#include <yvals.h>
#undef _ALLOW_MSC_VER_MISMATCH
#pragma detect_mismatch("WindAOTArmToolchain", "v143-VC11-MD")
#endif
#if defined(_M_IX86) || defined(_M_X64)
// Expose clang's per-function ISA intrinsics without raising the minimum
// instruction set of the translation unit.
#pragma push_macro("__BMI__")
#ifndef __BMI__
#define __BMI__ 1
#endif
#include <immintrin.h>
#if defined(_M_X64) && defined(__clang__)
// In MS compatibility mode immintrin.h filters out intrinsics that are
// only enabled by a function target attribute in the generated ISA helpers.
#include <pmmintrin.h>
#include <tmmintrin.h>
#include <smmintrin.h>
#include <avxintrin.h>
#include <avx2intrin.h>
#include <avx512fintrin.h>
#include <avx512vlintrin.h>
#include <avx512bwintrin.h>
#include <avx512dqintrin.h>
#include <avx512vlbwintrin.h>
#include <avx512vldqintrin.h>
#include <bmi2intrin.h>
#endif
#include <bmiintrin.h>
#include <lzcntintrin.h>
#include <popcntintrin.h>
#pragma pop_macro("__BMI__")
#endif
#if defined(_M_IX86)
// Historical winnt.h defines inline bodies for names reserved by clang.
#define _InterlockedAnd64 WindInterlockedAnd64
#define _InterlockedOr64 WindInterlockedOr64
#define _InterlockedXor64 WindInterlockedXor64
#define _InterlockedIncrement64 WindInterlockedIncrement64
#define _InterlockedDecrement64 WindInterlockedDecrement64
#define _InterlockedExchange64 WindInterlockedExchange64
#define _InterlockedExchangeAdd64 WindInterlockedExchangeAdd64
#endif
#include <windows.h>
#if defined(_M_IX86)
#undef _InterlockedAnd64
#undef _InterlockedOr64
#undef _InterlockedXor64
#undef _InterlockedIncrement64
#undef _InterlockedDecrement64
#undef _InterlockedExchange64
#undef _InterlockedExchangeAdd64
#endif

#ifdef __cplusplus
#include <type_traits>
#if defined(_M_IX86) && defined(__clang__)
// VC11/12 xatomic uses ESI as the address register for cmpxchg8b.
// When inlined into a realigned frame, clang-cl can use that same ESI
// as the frame base for the other operands, overwriting adjacent globals.
// Keep the SDK's atomic primitives in their own frames. Pre-include their
// dependencies so the attribute does not extend to the rest of the STL.
#include <xatomic0.h>
#include <stddef.h>
#include <stdlib.h>
#include <string.h>
#include <intrin.h>
#include <xutility>
#pragma clang attribute push(__attribute__((noinline)), apply_to = function)
#include <xatomic.h>
#pragma clang attribute pop
#endif
#if defined(_M_ARM) && !defined(__clang__)
// Old stddef.h computes offsets through a null pointer. Use the compiler
// constant expression in the metadata row layouts.
#include <stddef.h>
#undef offsetof
#define offsetof(type, member) __builtin_offsetof(type, member)
#endif
#if WIND_CRT_VERSION < 1800
// v110 deduces T&& for a conditional expression over two declval<T>()s.
// The representation type of chrono::duration must be a value.
namespace std {
template<typename T> struct _Common_type<true, T, T> { typedef T type; };
}
#endif
#include <cstdio>
#include <cstdarg>
#include <cstdlib>
#include <process.h>
#include <cmath>
#if WIND_CRT_VERSION < 1800
#include <float.h>
#include <limits>
#if defined(_M_ARM) && !defined(FLT_EVAL_METHOD)
#define FLT_EVAL_METHOD 0
#endif
#ifndef INFINITY
#define INFINITY (std::numeric_limits<float>::infinity())
#endif
// Both callers supply a validated decimal buffer and consume it in full.
inline float strtof(char* text, decltype(nullptr))
{
    _CRT_FLOAT value = {};
    (void)::_atoflt(&value, text);
    return value.f;
}
#endif
namespace std {
#if WIND_CRT_VERSION < 1800
using ::vsnprintf;
inline bool isnan(double x) { return ::_isnan(x) != 0; }
inline bool isfinite(double x) { return ::_finite(x) != 0; }
inline bool isinf(double x) { return !isfinite(x) && !isnan(x); }
inline bool signbit(double x) { return ::_copysign(1, x) < 0; }
inline double copysign(double x, double y) { return ::_copysign(x, y); }
inline double nextafter(double x, double y) { return ::_nextafter(x, y); }
inline double scalbn(double x, int n) { return ldexp(x, n); }
inline double log2(double x)
{
    if (x <= 0 || !isfinite(x)) return log(x);
    int exponent;
    const double fraction = frexp(x, &exponent) * 2.0;
    return exponent - 1 + log(fraction) * 1.4426950408889634074;
}
inline double cbrt(double x)
{
    if (x == 0 || !isfinite(x)) return x;
    int exponent;
    double fraction = frexp(fabs(x), &exponent);
    fraction = ldexp(fraction, exponent % 3);
    double root = pow(fraction, 1.0 / 3.0);
    root += (fraction / (root * root) - root) / 3;
    return copysign(ldexp(root, exponent / 3), x);
}
// Preserve the roundoff term needed by the runtime's compensated
// products. The high/low split is done on bounded significands.
inline double fma(double a, double b, double c)
{
    const double product = a * b;
    if (!isfinite(product) || !isfinite(c) || a == 0 || b == 0)
        return product + c;
    int ea, eb;
    double x = frexp(a, &ea), y = frexp(b, &eb);
    double sx = 134217729.0 * x, sy = 134217729.0 * y;
    double hx = sx - (sx - x), hy = sy - (sy - y);
    double lx = x - hx, ly = y - hy;
    double error = ((hx * hy - x * y + hx * ly) + lx * hy) + lx * ly;
    double sum = product + c, z = sum - product;
    if (!isfinite(sum)) return sum;
    return sum + (ldexp(error, ea + eb) + ((product - (sum - z)) + (c - z)));
}
inline float fma(float a, float b, float c) { return float(double(a) * b + c); }
inline double trunc(double x) { return x < 0 ? ceil(x) : floor(x); }
// VC11 lacks C99 remainder. Reduce by twice the divisor to retain
// quotient parity, including exact half-way cases and subnormal divisors.
inline double remainder(double x, double y)
{
    if (!isfinite(x) || !isfinite(y) || y == 0) return fmod(x, y);
    const double d = fabs(y);
    double r = d <= DBL_MAX / 2 ? fmod(fabs(x), 2 * d) : fabs(x);
    if (r == 0 || r == d) return copysign(0.0, x);
    if (r > d - r) {
        r -= d;
        if (r >= d - r) r -= d;
    }
    return x < 0 ? -r : r;
}
inline float remainder(float x, float y) { return float(remainder(double(x), double(y))); }
inline double round(double x)
{
    double n = trunc(x);
    return fabs(x - n) >= 0.5 ? n + (x < 0 ? -1.0 : 1.0) : n;
}
inline double nearbyint(double x)
{
    double n = trunc(x), fraction = fabs(x - n);
    if (fraction > 0.5 || (fraction == 0.5 && fmod(n, 2.0) != 0))
        n += x < 0 ? -1.0 : 1.0;
    return n;
}
#endif
inline int wind_vsnprintf(char* out, size_t capacity, const char* format, va_list args)
{
    if (capacity != 0) {
        int n = ::_vsnprintf_s(out, capacity, _TRUNCATE, format, args);
        if (n >= 0) return n;
    }
    return ::_vscprintf(format, args);
}

inline int snprintf(char* out, size_t capacity, const char* format, ...)
{
    va_list args;
    va_start(args, format);
    int n = wind_vsnprintf(out, capacity, format, args);
    va_end(args);
    return n;
}

[[noreturn]] inline void _Exit(int code) { ::_exit(code); }
}
using std::snprintf;
#endif
