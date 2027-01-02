#pragma once
#include "../security_pal.h"

#ifdef __cplusplus
extern "C" {
#endif

// Private ABI for the 8.x portable RSA/ECDsa adapters. All fields are unsigned,
// big-endian and fixed-width. For RSA, N and E are each bits/8 octets, followed
// for a private key by D and the five half-width fields P, Q, DP, DQ and InverseQ.
// NIST curves use an uncompressed point and an optional scalar. The width
// of each coordinate and of the scalar is ceil(bits/8) octets.
// Empty input requests generation. Failed imports never replace a live key.
WA_SECURITY int32_t wa_key_create(int32_t bits, const uint8_t* fields, int32_t count, void** result);
WA_SECURITY void wa_key_destroy(void* key);
WA_SECURITY int32_t wa_key_export(void* key, uint8_t* fields, int32_t count);
// signature is an output when sign == 1 and an input otherwise.
WA_SECURITY int32_t wa_key_signature(void* key, int32_t sign, int32_t pss,
    const uint8_t* hash, int32_t size, uint8_t* signature, int32_t length);
// Return the byte count (including zero) or a negative wa_security_result.
// The adapter supplies a separate modulus-sized or larger scratch buffer.
// Zero selects PKCS#1 v1.5. Otherwise oaep_hash_size specifies SHA-1/2.
WA_SECURITY int32_t wa_key_rsa_crypt(void* key, int32_t decrypt, int32_t oaep_hash_size,
    const uint8_t* input, int32_t count, uint8_t* output, int32_t capacity);

#ifdef __cplusplus
}
#endif
