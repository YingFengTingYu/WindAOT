// Link against the actual nghttp2 archive from a --portable-http export
// targeting Darwin before clock_gettime. No network activity is required.
#include "nghttp2_time.h"
#include <mach/mach_time.h>
#include <stdio.h>
#include <unistd.h>

int main(void)
{
    mach_timebase_info_data_t scale;
    if (mach_timebase_info(&scale) != KERN_SUCCESS || !scale.denom) return 1;
    double seconds_per_tick = (double)scale.numer / scale.denom / 1e9;
    uint64_t before = (uint64_t)(mach_absolute_time() * seconds_per_tick);
    uint64_t start = nghttp2_time_now_sec();
    // A wall clock or a millisecond count would be far outside this window.
    if (start < before || start > (uint64_t)(mach_absolute_time() * seconds_per_tick)) return 2;
    sleep(1);
    uint64_t end = nghttp2_time_now_sec();
    if (end <= start || end > (uint64_t)(mach_absolute_time() * seconds_per_tick)) return 3;
    puts("PASS monotonic HTTP/2 clock in seconds");
    return 0;
}
