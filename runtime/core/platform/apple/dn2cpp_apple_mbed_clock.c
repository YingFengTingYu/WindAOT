// Mbed TLS uses a monotonic millisecond clock for protocol timers. Keep
// this separate from its wall clock for X.509 certificate validity.
#include "dn2cpp_apple_monotonic.h"
#include <mbedtls/platform_time.h>

mbedtls_ms_time_t mbedtls_ms_time(void)
{
    return (mbedtls_ms_time_t)(dn2cpp_apple_monotonic_ns() / 1000000);
}
