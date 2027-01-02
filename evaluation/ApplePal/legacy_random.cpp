// Exercise the exact adapter with both a real minimal PAL and a failing one.
#include <cstdint>
#include <cstdio>
#include <cstring>

extern "C" int32_t AppleCryptoNative_GetRandomBytes(uint8_t*, int32_t, int32_t*);

static int calls;
extern "C" int32_t fail_random(uint8_t*, int32_t)
{
    ++calls;
    return -1;
}

#define SystemNative_GetCryptographicallySecureRandomBytes fail_random
#define AppleCryptoNative_GetRandomBytes fail_adapter
#include "../../runtime/core/platform/posix/dn2cpp_apple_crypto_random.cpp"
#undef AppleCryptoNative_GetRandomBytes
#undef SystemNative_GetCryptographicallySecureRandomBytes

int main()
{
    uint8_t a[32] = {}, b[32] = {};
    int32_t status = 99;
    if (fail_adapter(nullptr, 1, &status) != -1 || fail_adapter(a, -1, &status) != -1 ||
        fail_adapter(a, 1, nullptr) != -1 || calls) return 1;
    if (fail_adapter(a, sizeof(a), &status) != 0 || status == 0 || calls != 1) return 2;
    if (AppleCryptoNative_GetRandomBytes(a, sizeof(a), &status) != 1 || status != 0 ||
        AppleCryptoNative_GetRandomBytes(b, sizeof(b), &status) != 1 || status != 0 ||
        !std::memcmp(a, b, sizeof(a))) return 3;
    std::puts("PASS Apple random adapter, system bytes and failure propagation");
}
