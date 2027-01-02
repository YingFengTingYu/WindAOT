// Mbed TLS platform entropy callback for Win32 desktop XP targets.
// Use the same ephemeral CryptoAPI provider as the legacy BCL RNG.
#include <windows.h>
#include <wincrypt.h>
#include <mbedtls/entropy.h>

#if !defined(MBEDTLS_NO_PLATFORM_ENTROPY) || !defined(MBEDTLS_ENTROPY_HARDWARE_ALT)
#error "The XP entropy callback must replace the platform poller."
#endif

int mbedtls_hardware_poll(void* context, unsigned char* output, size_t length, size_t* written)
{
    HCRYPTPROV provider;
    size_t remaining = length;
    (void)context;
    if (!written) return MBEDTLS_ERR_ENTROPY_SOURCE_FAILED;
    *written = 0;
    if (!length) return 0;
    if (!output || !CryptAcquireContextW(&provider, NULL, NULL, PROV_RSA_FULL,
                                         CRYPT_VERIFYCONTEXT | CRYPT_SILENT))
        return MBEDTLS_ERR_ENTROPY_SOURCE_FAILED;
    while (remaining) {
        DWORD chunk = remaining > MAXDWORD ? MAXDWORD : (DWORD)remaining;
        if (!CryptGenRandom(provider, chunk, output)) break;
        output += chunk;
        remaining -= chunk;
    }
    if (!CryptReleaseContext(provider, 0) || remaining)
        return MBEDTLS_ERR_ENTROPY_SOURCE_FAILED;
    *written = length;
    return 0;
}
