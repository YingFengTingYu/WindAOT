// Optional digest-only implementation of .NET 11 pal_swiftbindings.swift.
// pal_swiftbindings.h declares symbol addresses, not callable C prototypes.
#include <CommonCrypto/CommonDigest.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#if !defined(__APPLE__) || !defined(__clang__) || !__has_attribute(swiftcall)
#error "The Apple digest PAL requires Clang swiftcall support."
#endif
#pragma clang diagnostic error "-Wignored-attributes"
#define EXPORT __attribute__((swiftcall, visibility("default")))

// Keep the raw values of PAL_HashAlgorithm, including its unknown sentinel.
enum { Unknown = 0, Md5 = 1, Sha1 = 2, Sha256 = 3, Sha384 = 4, Sha512 = 5 };

typedef struct
{
    int32_t algorithm;
    union
    {
        CC_MD5_CTX md5;
        CC_SHA1_CTX sha1;
        CC_SHA256_CTX sha256;
        CC_SHA512_CTX sha512; // CommonDigest also uses this type for SHA-384.
    } state;
} Digest;

static int32_t digest_size(int32_t algorithm)
{
    switch (algorithm)
    {
        case Unknown: return 0;
        case Md5: return CC_MD5_DIGEST_LENGTH;
        case Sha1: return CC_SHA1_DIGEST_LENGTH;
        case Sha256: return CC_SHA256_DIGEST_LENGTH;
        case Sha384: return CC_SHA384_DIGEST_LENGTH;
        case Sha512: return CC_SHA512_DIGEST_LENGTH;
        default: return -1;
    }
}

// Older SDKs have no memset_s. A context can contain buffered input.
static void clear_digest(Digest* digest)
{
    volatile unsigned char* p = (volatile unsigned char*)digest;
    for (size_t i = 0; i < sizeof(*digest); ++i) p[i] = 0;
}

// The pinned PAL also supports the legacy MD5 identifier.
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
static int32_t initialize(Digest* d)
{
    int ok;
    switch (d->algorithm)
    {
        case Md5: ok = CC_MD5_Init(&d->state.md5); break;
        case Sha1: ok = CC_SHA1_Init(&d->state.sha1); break;
        case Sha256: ok = CC_SHA256_Init(&d->state.sha256); break;
        case Sha384: ok = CC_SHA384_Init(&d->state.sha512); break;
        case Sha512: ok = CC_SHA512_Init(&d->state.sha512); break;
        default: return -2;
    }
    return ok == 1 ? 1 : -1;
}

static int32_t append(Digest* d, void* input, int32_t length)
{
    if (length == 0) return 1;
    if (!d || !input || length < 0) return -1;
    CC_LONG count = (CC_LONG)length;
    int ok;
    switch (d->algorithm)
    {
        case Md5: ok = CC_MD5_Update(&d->state.md5, input, count); break;
        case Sha1: ok = CC_SHA1_Update(&d->state.sha1, input, count); break;
        case Sha256: ok = CC_SHA256_Update(&d->state.sha256, input, count); break;
        case Sha384: ok = CC_SHA384_Update(&d->state.sha512, input, count); break;
        case Sha512: ok = CC_SHA512_Update(&d->state.sha512, input, count); break;
        default: return -1;
    }
    return ok == 1 ? 1 : -1;
}

static int32_t finish(Digest* d, uint8_t* output)
{
    int ok;
    switch (d->algorithm)
    {
        case Md5: ok = CC_MD5_Final(output, &d->state.md5); break;
        case Sha1: ok = CC_SHA1_Final(output, &d->state.sha1); break;
        case Sha256: ok = CC_SHA256_Final(output, &d->state.sha256); break;
        case Sha384: ok = CC_SHA384_Final(output, &d->state.sha512); break;
        case Sha512: ok = CC_SHA512_Final(output, &d->state.sha512); break;
        default: return -1;
    }
    return ok == 1 ? 1 : -1;
}
#pragma clang diagnostic pop

EXPORT int32_t AppleCryptoNative_DigestOneShot(int32_t algorithm, void* input, int32_t length,
                                              uint8_t* output, int32_t capacity, int32_t* size)
{
    if (!output || !size || length < 0 || (length && !input)) return -1;
    int32_t required = digest_size(algorithm);
    if (required < 0) return -1;
    *size = required;
    if (!required || capacity < required) return -1;

    Digest d = { .algorithm = algorithm };
    int ok = initialize(&d) == 1 && append(&d, input, length) == 1 && finish(&d, output) == 1;
    clear_digest(&d);
    return ok ? 1 : -1;
}

EXPORT void* AppleCryptoNative_DigestCreate(int32_t algorithm, int32_t* size)
{
    int32_t required = digest_size(algorithm);
    if (!size || required < 0) return NULL;
    *size = required;
    if (!required) return NULL;
    Digest* d = calloc(1, sizeof(*d));
    if (!d) return NULL;
    d->algorithm = algorithm;
    if (initialize(d) != 1)
    {
        free(d);
        return NULL;
    }
    return d;
}

EXPORT int32_t AppleCryptoNative_DigestUpdate(void* ctx, void* input, int32_t length)
{
    return append(ctx, input, length);
}

EXPORT void* AppleCryptoNative_DigestClone(void* ctx)
{
    if (!ctx) return NULL;
    Digest* copy = malloc(sizeof(*copy));
    if (copy) memcpy(copy, ctx, sizeof(*copy));
    return copy;
}

EXPORT int32_t AppleCryptoNative_DigestCurrent(void* ctx, uint8_t* output, int32_t capacity)
{
    Digest* d = ctx;
    if (!d || !output) return -1;
    int32_t required = digest_size(d->algorithm);
    if (required <= 0 || capacity < required) return -1;
    // CommonDigest finalization consumes the context. A snapshot must not.
    Digest snapshot = *d;
    int32_t status = finish(&snapshot, output);
    clear_digest(&snapshot);
    return status;
}

EXPORT int32_t AppleCryptoNative_DigestReset(void* ctx)
{
    Digest* d = ctx;
    if (!d) return -1;
    int32_t algorithm = d->algorithm;
    clear_digest(d);
    d->algorithm = algorithm;
    return initialize(d);
}

EXPORT int32_t AppleCryptoNative_DigestFinal(void* ctx, uint8_t* output, int32_t capacity)
{
    if (AppleCryptoNative_DigestCurrent(ctx, output, capacity) != 1) return -1;
    return AppleCryptoNative_DigestReset(ctx);
}

EXPORT void AppleCryptoNative_DigestFree(void* ctx)
{
    if (ctx) clear_digest(ctx);
    free(ctx);
}
