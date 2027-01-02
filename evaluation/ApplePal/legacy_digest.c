// Compile separately from tools/Bcl/Apple/legacy_digest.c to check the
// swiftcall boundary. These declarations match .NET 11 pal_swiftbindings.swift.
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#if !__has_attribute(swiftcall)
#error "This test requires swiftcall support."
#endif
#pragma clang diagnostic error "-Wignored-attributes"
#define SWIFT __attribute__((swiftcall))

SWIFT int32_t AppleCryptoNative_DigestOneShot(int32_t, void*, int32_t, uint8_t*, int32_t, int32_t*);
SWIFT void* AppleCryptoNative_DigestCreate(int32_t, int32_t*);
SWIFT int32_t AppleCryptoNative_DigestUpdate(void*, void*, int32_t);
SWIFT void* AppleCryptoNative_DigestClone(void*);
SWIFT int32_t AppleCryptoNative_DigestCurrent(void*, uint8_t*, int32_t);
SWIFT int32_t AppleCryptoNative_DigestFinal(void*, uint8_t*, int32_t);
SWIFT int32_t AppleCryptoNative_DigestReset(void*);
SWIFT void AppleCryptoNative_DigestFree(void*);

#define CHECK(test) do { if (!(test)) { fprintf(stderr, "FAIL line %d: %s\n", __LINE__, #test); return 1; } } while (0)

static int matches(const uint8_t* bytes, const char* hex)
{
    const char* digits = "0123456789abcdef";
    for (; *hex; ++bytes, hex += 2)
        if (digits[*bytes >> 4] != hex[0] || digits[*bytes & 15] != hex[1]) return 0;
    return 1;
}

static int check_algorithm(int32_t algorithm, const char* abc, const char* empty)
{
    char message[] = "abc";
    uint8_t output[65], sentinel[65], prefix[64];
    int32_t size = -1;
    int32_t n = (int32_t)strlen(abc) / 2;
    memset(sentinel, 0xa5, sizeof(sentinel));
    memcpy(output, sentinel, sizeof(output));
    CHECK(AppleCryptoNative_DigestOneShot(algorithm, message, 3, output, n - 1, &size) == -1);
    CHECK(size == n && !memcmp(output, sentinel, sizeof(output)));
    CHECK(AppleCryptoNative_DigestOneShot(algorithm, message, 3, output, sizeof(output), &size) == 1);
    CHECK(size == n && matches(output, abc) && output[n] == 0xa5);
    CHECK(AppleCryptoNative_DigestOneShot(algorithm, NULL, 0, output, n, &size) == 1);
    CHECK(size == n && matches(output, empty));
    CHECK(AppleCryptoNative_DigestOneShot(algorithm, message, 1, prefix, n, &size) == 1);

    size = -1;
    void* ctx = AppleCryptoNative_DigestCreate(algorithm, &size);
    CHECK(ctx && size == n);
    CHECK(AppleCryptoNative_DigestUpdate(ctx, NULL, 0) == 1);
    CHECK(AppleCryptoNative_DigestUpdate(ctx, NULL, 1) == -1);
    CHECK(AppleCryptoNative_DigestUpdate(ctx, message, -1) == -1);
    CHECK(AppleCryptoNative_DigestUpdate(ctx, message, 1) == 1);
    void* copy = AppleCryptoNative_DigestClone(ctx);
    CHECK(copy && copy != ctx);
    memcpy(output, sentinel, sizeof(output));
    CHECK(AppleCryptoNative_DigestCurrent(ctx, output, n - 1) == -1);
    CHECK(AppleCryptoNative_DigestFinal(ctx, output, n - 1) == -1);
    CHECK(AppleCryptoNative_DigestCurrent(ctx, NULL, n) == -1);
    CHECK(AppleCryptoNative_DigestFinal(ctx, output, -1) == -1);
    CHECK(!memcmp(output, sentinel, sizeof(output)));
    CHECK(AppleCryptoNative_DigestCurrent(ctx, output, n) == 1 && !memcmp(prefix, output, n));
    CHECK(AppleCryptoNative_DigestUpdate(ctx, message + 1, 2) == 1);
    CHECK(AppleCryptoNative_DigestFinal(ctx, output, n) == 1 && matches(output, abc));
    CHECK(AppleCryptoNative_DigestFinal(ctx, output, n) == 1 && matches(output, empty));
    AppleCryptoNative_DigestFree(ctx);

    CHECK(AppleCryptoNative_DigestCurrent(copy, output, n) == 1 && !memcmp(prefix, output, n));
    CHECK(AppleCryptoNative_DigestReset(copy) == 1);
    CHECK(AppleCryptoNative_DigestCurrent(copy, output, n) == 1 && matches(output, empty));
    CHECK(AppleCryptoNative_DigestUpdate(copy, message, 3) == 1);
    CHECK(AppleCryptoNative_DigestFinal(copy, output, sizeof(output)) == 1);
    CHECK(matches(output, abc) && output[n] == 0xa5);
    AppleCryptoNative_DigestFree(copy);
    return 0;
}

int main(void)
{
    int32_t size = -1;
    uint8_t output[64];
    CHECK(!AppleCryptoNative_DigestCreate(0, &size) && size == 0);
    CHECK(!AppleCryptoNative_DigestCreate(-1, &size));
    CHECK(!AppleCryptoNative_DigestCreate(3, NULL));
    CHECK(!AppleCryptoNative_DigestClone(NULL));
    CHECK(AppleCryptoNative_DigestUpdate(NULL, NULL, 0) == 1);
    CHECK(AppleCryptoNative_DigestUpdate(NULL, "a", 1) == -1);
    CHECK(AppleCryptoNative_DigestCurrent(NULL, output, 64) == -1);
    CHECK(AppleCryptoNative_DigestFinal(NULL, output, 64) == -1);
    CHECK(AppleCryptoNative_DigestReset(NULL) == -1);
    AppleCryptoNative_DigestFree(NULL);
    CHECK(AppleCryptoNative_DigestOneShot(0, NULL, 0, output, 64, &size) == -1 && !size);
    CHECK(AppleCryptoNative_DigestOneShot(6, NULL, 0, output, 64, &size) == -1);
    CHECK(AppleCryptoNative_DigestOneShot(3, NULL, 1, output, 64, &size) == -1);
    CHECK(AppleCryptoNative_DigestOneShot(3, "a", -1, output, 64, &size) == -1);
    CHECK(AppleCryptoNative_DigestOneShot(3, "a", 1, output, -1, &size) == -1);
    CHECK(AppleCryptoNative_DigestOneShot(3, "a", 1, NULL, 64, &size) == -1);
    CHECK(AppleCryptoNative_DigestOneShot(3, "a", 1, output, 64, NULL) == -1);

    // Published "abc" and empty-message digests in PAL_HashAlgorithm order.
    CHECK(check_algorithm(1, "900150983cd24fb0d6963f7d28e17f72",
                             "d41d8cd98f00b204e9800998ecf8427e") == 0);
    CHECK(check_algorithm(2, "a9993e364706816aba3e25717850c26c9cd0d89d",
                             "da39a3ee5e6b4b0d3255bfef95601890afd80709") == 0);
    CHECK(check_algorithm(3, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                             "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855") == 0);
    CHECK(check_algorithm(4, "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed"
                             "8086072ba1e7cc2358baeca134c825a7",
                             "38b060a751ac96384cd9327eb1b1e36a21fdb71114be07434c0cc7bf63f6e1da"
                             "274edebfe76f65fbd51ad2f14898b95b") == 0);
    CHECK(check_algorithm(5, "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a"
                             "2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
                             "cf83e1357eefb8bdf1542850d66d8007d620e4050b5715dc83f4a921d36ce9ce"
                             "47d0d13c5d85f2b0ff8318d2877eec2f63b931bd47417a81a538327af927da3e") == 0);
    puts("PASS Apple swiftcall digests, snapshots, clone, reset and invalid inputs");
    return 0;
}
