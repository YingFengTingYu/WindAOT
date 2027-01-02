// Earlier Darwin releases predate clock_gettime. Supply the two monotonic
// minipal functions used by the pinned System.Native/pal_time.c.
#include "../../../runtime/core/platform/apple/dn2cpp_apple_monotonic.h"
#include <minipal/time.h>

int64_t minipal_hires_ticks(void)
{
    return (int64_t)dn2cpp_apple_monotonic_ns();
}

int64_t minipal_lowres_ticks(void)
{
    return minipal_hires_ticks() / 1000000;
}
