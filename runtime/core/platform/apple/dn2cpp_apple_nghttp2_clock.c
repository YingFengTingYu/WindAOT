// Keep nghttp2's token bucket monotonic on targets without clock_gettime.
#include "dn2cpp_apple_monotonic.h"
#include "nghttp2_time.h"

uint64_t nghttp2_time_now_sec(void)
{
    return dn2cpp_apple_monotonic_ns() / 1000000000;
}
