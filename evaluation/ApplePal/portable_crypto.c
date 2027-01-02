// Standalone comparison with Primitives.cs. Link only the security target
// built by WindAOT. No AppleCryptoNative_* overrides or application keys.
#include <mbedtls/aes.h>
#include <mbedtls/ccm.h>
#include <mbedtls/chachapoly.h>
#include <mbedtls/gcm.h>
#include <mbedtls/hkdf.h>
#include <mbedtls/md.h>
#include <mbedtls/nist_kw.h>
#include <mbedtls/pkcs5.h>
#include <mbedtls/sha256.h>
#include <stdio.h>
#include <string.h>

static int equal_hex(const unsigned char *data, size_t length, const char *hex)
{
    const char *digits = "0123456789ABCDEF";
    if (strlen(hex) != length * 2) return 0;
    for (size_t i = 0; i < length; ++i)
        if (hex[2 * i] != digits[data[i] >> 4] || hex[2 * i + 1] != digits[data[i] & 15])
            return 0;
    return 1;
}

static int check_gcm(void)
{
    mbedtls_gcm_context ctx;
    const unsigned char zeros[16] = {0};
    unsigned char key[16] = {0}, iv[12] = {0}, input[16] = {0}, output[16], tag[16], back[16];
    mbedtls_gcm_init(&ctx);
    memset(back, 1, sizeof(back));
    int ok = mbedtls_gcm_setkey(&ctx, MBEDTLS_CIPHER_ID_AES, key, 128) == 0 &&
        mbedtls_gcm_crypt_and_tag(&ctx, MBEDTLS_GCM_ENCRYPT, 16, iv, 12, NULL, 0, input, output, 16, tag) == 0 &&
        equal_hex(output, 16, "0388DACE60B6A392F328C2B971B2FE78") &&
        equal_hex(tag, 16, "AB6E47D42CEC13BDF53A67B21257BDDF") &&
        mbedtls_gcm_auth_decrypt(&ctx, 16, iv, 12, NULL, 0, tag, 16, output, back) == 0 &&
        memcmp(back, input, 16) == 0;
    if (ok)
    {
        // A fresh IV and nonzero plaintext distinguish clearing from returning the plaintext.
        iv[0] = 1;
        memset(input, 0x42, sizeof(input));
        ok = mbedtls_gcm_crypt_and_tag(&ctx, MBEDTLS_GCM_ENCRYPT, 16, iv, 12, NULL, 0, input, output, 16, tag) == 0 &&
            mbedtls_gcm_auth_decrypt(&ctx, 16, iv, 12, NULL, 0, tag, 16, output, back) == 0 &&
            memcmp(back, input, sizeof(back)) == 0;
    }
    if (ok)
    {
        tag[0] ^= 1;
        memset(back, 1, sizeof(back));
        ok = mbedtls_gcm_auth_decrypt(&ctx, 16, iv, 12, NULL, 0, tag, 16, output, back)
                == MBEDTLS_ERR_GCM_AUTH_FAILED && memcmp(back, zeros, sizeof(back)) == 0;
    }
    mbedtls_gcm_free(&ctx);
    return ok;
}

int main(void)
{
    // Run the vendored self-tests under the exact TLS configuration.
    if (mbedtls_sha256_self_test(0) || mbedtls_pkcs5_self_test(0) || mbedtls_aes_self_test(0) ||
        mbedtls_gcm_self_test(0) || mbedtls_ccm_self_test(0) || mbedtls_nist_kw_self_test(0) ||
        mbedtls_chachapoly_self_test(0)) return 1;
    puts("PASS Mbed TLS SHA-256 PKCS5 AES GCM CCM KW ChaChaPoly self-tests");

    const mbedtls_md_info_t *sha = mbedtls_md_info_from_type(MBEDTLS_MD_SHA256);
    unsigned char key[22], salt[13], info[10], result[42];
    memset(key, 0x0b, sizeof(key));
    for (size_t i = 0; i < sizeof(salt); ++i) salt[i] = (unsigned char)i;
    for (size_t i = 0; i < sizeof(info); ++i) info[i] = (unsigned char)(0xf0 + i);
    if (!sha || mbedtls_md_hmac(sha, key, 20, (const unsigned char *)"Hi There", 8, result) ||
        !equal_hex(result, 32, "B0344C61D8DB38535CA8AFCEAF0BF12B881DC200C9833DA726E9376C2E32CFF7")) return 2;
    if (mbedtls_pkcs5_pbkdf2_hmac_ext(MBEDTLS_MD_SHA256, (const unsigned char *)"password", 8,
            (const unsigned char *)"salt", 4, 2, 32, result) ||
        !equal_hex(result, 32, "AE4D0C95AF6B46D32D0ADFF928F06DD02A303F8EF3C251DFD6E2D85A95474C43")) return 3;
    if (mbedtls_hkdf(sha, salt, sizeof(salt), key, sizeof(key), info, sizeof(info), result, sizeof(result)) ||
        !equal_hex(result, sizeof(result), "3CB25F25FAACD57A90434F64D0362F2A2D2D0A90CF1A5A4C5DB02D56ECC4C5BF34007208D5B887185865"))
        return 4;
    if (!check_gcm()) return 5;
    puts("PASS Mbed TLS HMAC PBKDF2 HKDF GCM vectors and failed-decrypt clearing");
    return 0;
}
