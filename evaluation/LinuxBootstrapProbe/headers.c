#include <features.h>
#include <immintrin.h>
#include <stdarg.h>

#if !defined(__GLIBC__) || !defined(__x86_64__)
#error Expected x86-64 glibc headers
#endif

int c_headers(void)
{
    return __GLIBC__ * 1000 + __GLIBC_MINOR__;
}
