#pragma once

#include <mach/mach_time.h>
#include <stdint.h>

// Older Darwin targets predate clock_gettime. Scale to nanoseconds before
// converting to each caller's unit, without multiplying the full uptime.
static inline uint64_t dn2cpp_apple_monotonic_ns(void)
{
    mach_timebase_info_data_t scale;
    if (mach_timebase_info(&scale) != KERN_SUCCESS || !scale.denom) return 0;
    uint64_t ticks = mach_absolute_time();
    return (ticks / scale.denom) * scale.numer +
           (ticks % scale.denom) * scale.numer / scale.denom;
}
