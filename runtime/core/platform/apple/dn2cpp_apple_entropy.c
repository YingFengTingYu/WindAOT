// Mbed TLS's Unix poller opens /dev/urandom. Use the same Security API on
// desktop and in an app sandbox, including SDKs predating getentropy.
#include <Security/SecRandom.h>
#include <mbedtls/entropy.h>

#if !defined(MBEDTLS_NO_PLATFORM_ENTROPY) || !defined(MBEDTLS_ENTROPY_HARDWARE_ALT)
#error "The Apple entropy callback must replace the platform poller."
#endif

int mbedtls_hardware_poll(void* context, unsigned char* output, size_t length, size_t* written)
{
    (void)context;
    if (!written) return MBEDTLS_ERR_ENTROPY_SOURCE_FAILED;
    *written = 0;
    if (length && (!output || SecRandomCopyBytes(kSecRandomDefault, length, output) != 0))
        return MBEDTLS_ERR_ENTROPY_SOURCE_FAILED;
    *written = length;
    return 0;
}
