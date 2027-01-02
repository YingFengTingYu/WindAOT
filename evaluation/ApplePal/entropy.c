// Link the production archive. Only the second poller sees a simulated failure.
#include <Security/SecRandom.h>
// The curl-only archive has no managed PAL or threading extensions.
#ifndef WIND_CURL_ONLY
#define MBEDTLS_USER_CONFIG_FILE "windaot_mbed_config.h"
#endif
#define MBEDTLS_NO_PLATFORM_ENTROPY
#define MBEDTLS_ENTROPY_HARDWARE_ALT
#include <mbedtls/entropy.h>
#include <stdio.h>
#include <string.h>

int mbedtls_hardware_poll(void*, unsigned char*, size_t, size_t*);

static int fail_random(SecRandomRef generator, size_t length, void* output)
{
    (void)generator;
    (void)length;
    (void)output;
    return -1;
}

#define SecRandomCopyBytes fail_random
#define mbedtls_hardware_poll failed_poll
#include "../../runtime/core/platform/apple/dn2cpp_apple_entropy.c"
#undef mbedtls_hardware_poll
#undef SecRandomCopyBytes

int main(void)
{
    unsigned char a[32], b[32];
    size_t written = 99;
    if (mbedtls_hardware_poll(NULL, NULL, 0, &written) || written) return 1;
    if (mbedtls_hardware_poll(NULL, NULL, 1, &written) != MBEDTLS_ERR_ENTROPY_SOURCE_FAILED ||
        written || mbedtls_hardware_poll(NULL, a, sizeof(a), NULL) != MBEDTLS_ERR_ENTROPY_SOURCE_FAILED)
        return 2;
    written = 99;
    if (failed_poll(NULL, a, sizeof(a), &written) != MBEDTLS_ERR_ENTROPY_SOURCE_FAILED || written)
        return 3;
    if (mbedtls_hardware_poll(NULL, a, sizeof(a), &written) || written != sizeof(a)) return 4;
    mbedtls_entropy_context entropy;
    mbedtls_entropy_init(&entropy);
    int rc = mbedtls_entropy_func(&entropy, b, sizeof(b));
    mbedtls_entropy_free(&entropy);
    if (rc || !memcmp(a, b, sizeof(a))) return 5;
    puts("PASS Apple system entropy and failure propagation");
    return 0;
}
