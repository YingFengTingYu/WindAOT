// Mbed TLS uses a monotonic millisecond clock for protocol timers. Keep
// this separate from its wall clock for X.509 certificate validity.
#include <mach/mach_time.h>
#include <mbedtls/platform_time.h>

mbedtls_ms_time_t mbedtls_ms_time(void)
{
    mach_timebase_info_data_t scale;
    if (mach_timebase_info(&scale) != KERN_SUCCESS || !scale.denom) return 0;

    // Avoid multiplying a full uptime tick count by the numerator.
    uint64_t ticks = mach_absolute_time();
    uint64_t ns = (ticks / scale.denom) * scale.numer +
                  (ticks % scale.denom) * scale.numer / scale.denom;
    return (mbedtls_ms_time_t)(ns / 1000000);
}
