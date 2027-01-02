/* Link against the XP desktop Mbed TLS archive. The production poller
   runs normally. A separately named copy below injects provider failures. */
#include <windows.h>
#include <wincrypt.h>
#define MBEDTLS_USER_CONFIG_FILE "windaot_mbed_config.h"
#define MBEDTLS_NO_PLATFORM_ENTROPY
#define MBEDTLS_ENTROPY_HARDWARE_ALT
#pragma warning(push)
#pragma warning(disable: 4200) /* Vendored PSA flexible array member under MSVC 19.16. */
#include <mbedtls/entropy.h>
#include <mbedtls/x509.h>
#pragma warning(pop)
#include <stdio.h>
#include <string.h>

int mbedtls_hardware_poll(void*, unsigned char*, size_t, size_t*);

static int releases;
static BOOL fail_random(HCRYPTPROV provider, DWORD count, BYTE* bytes)
{
    (void)provider;
    (void)count;
    (void)bytes;
    SetLastError(ERROR_GEN_FAILURE);
    return FALSE;
}

static BOOL release_provider(HCRYPTPROV provider, DWORD flags)
{
    ++releases;
    return CryptReleaseContext(provider, flags);
}

#define CryptGenRandom fail_random
#define CryptReleaseContext release_provider
#define mbedtls_hardware_poll failed_poll
#include "../../../runtime/core/platform/windows/dn2cpp_xp_entropy.c"
#undef mbedtls_hardware_poll
#undef CryptReleaseContext
#undef CryptGenRandom

int main(void)
{
    unsigned char first[32], second[32], address[16];
    static const unsigned char ipv4[] = { 192, 0, 2, 1 };
    static const unsigned char ipv6[] = { 0x20, 1, 0x0d, 0xb8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 };
    size_t written = 99;
    mbedtls_entropy_context entropy;
    int status;

    if (mbedtls_hardware_poll(NULL, NULL, 0, &written) || written) return 1;
    if (mbedtls_hardware_poll(NULL, NULL, 1, &written) != MBEDTLS_ERR_ENTROPY_SOURCE_FAILED || written)
        return 2;
    written = 99;
    if (failed_poll(NULL, first, sizeof(first), &written) != MBEDTLS_ERR_ENTROPY_SOURCE_FAILED
        || written || releases != 1) return 3;
    if (mbedtls_hardware_poll(NULL, first, sizeof(first), &written) || written != sizeof(first))
        return 4;
    mbedtls_entropy_init(&entropy);
    status = mbedtls_entropy_func(&entropy, second, sizeof(second));
    mbedtls_entropy_free(&entropy);
    if (status || !memcmp(first, second, sizeof(first))) return 5;
    puts("System entropy and provider failure checked");

    if (mbedtls_x509_crt_parse_cn_inet_pton("192.0.2.1", address) != sizeof(ipv4)
        || memcmp(address, ipv4, sizeof(ipv4))) return 6;
    if (mbedtls_x509_crt_parse_cn_inet_pton("2001:db8::1", address) != sizeof(ipv6)
        || memcmp(address, ipv6, sizeof(ipv6))) return 7;
    if (mbedtls_x509_crt_parse_cn_inet_pton("192.0.2.256", address)
        || mbedtls_x509_crt_parse_cn_inet_pton("2001::db8::1", address)) return 8;
    puts("X509 IPv4 and IPv6 literals checked");
    return 0;
}
