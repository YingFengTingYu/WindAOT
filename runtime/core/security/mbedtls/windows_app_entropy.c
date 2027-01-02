// Pre-UWP application partitions do not expose BCryptGenRandom. Use the
// same OS source as RandomNumberGenerator, with no fallback on failure.
#include <windows.h>
#include <stdint.h>
#include <mbedtls/entropy.h>

#if !defined(MBEDTLS_NO_PLATFORM_ENTROPY) || !defined(MBEDTLS_ENTROPY_HARDWARE_ALT)
#error "The app entropy callback must replace the platform poller."
#endif

uint32_t WINAPI windaot_BCryptGenRandom(intptr_t, void*, int32_t, int32_t);

int mbedtls_hardware_poll(void* context, unsigned char* output, size_t length, size_t* written)
{
    (void)context;
    if (!written) return MBEDTLS_ERR_ENTROPY_SOURCE_FAILED;
    *written = 0;
    if (!length) return 0;
    if (!output || length > INT32_MAX || windaot_BCryptGenRandom(0, output, (int32_t)length, 2) != 0)
        return MBEDTLS_ERR_ENTROPY_SOURCE_FAILED;
    *written = length;
    return 0;
}
