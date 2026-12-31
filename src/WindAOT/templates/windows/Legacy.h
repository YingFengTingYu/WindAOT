// clang-cl accepts the project's C++11 dialect and targets the actual 8.x
// CRT. Keep the compatibility definitions out of modern SDK builds.
#pragma once
#if !defined(__clang__) || !defined(DN2CPP_LEGACY_WINDOWS)
#error Use the matching historical VC and Windows SDK with clang-cl
#endif
#if defined(_M_IX86) || defined(_M_X64)
#include <immintrin.h>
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
#if _MSC_VER < 1800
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
namespace std {
#if _MSC_VER < 1800
inline double trunc(double x) { return x < 0 ? ceil(x) : floor(x); }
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
#endif
