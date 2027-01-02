// The watchOS 2 and tvOS 9 SDKs predate clock_gettime. Supply the two monotonic
// minipal functions used by the pinned System.Native/pal_time.c.
#include <mach/mach_time.h>
#include <minipal/time.h>

int64_t minipal_hires_ticks(void)
{
    mach_timebase_info_data_t scale;
    if (mach_timebase_info(&scale) != KERN_SUCCESS || scale.denom == 0)
        return 0;

    // Scale to nanoseconds without multiplying the full uptime by numer.
    uint64_t ticks = mach_absolute_time();
    return (int64_t)((ticks / scale.denom) * scale.numer +
                     (ticks % scale.denom) * scale.numer / scale.denom);
}

int64_t minipal_lowres_ticks(void)
{
    return minipal_hires_ticks() / 1000000;
}
