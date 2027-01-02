// Shared by the 8.x BCL and the optional Mbed TLS platform entropy hook.
#include <windows.h>
#include <stdint.h>
#include <cstring>
#if defined(WIND_PHONE80)
#include <cstdlib>
#else
#include "LegacyCryptoWinRT.h"
#endif

extern "C" uint32_t WINAPI windaot_BCryptGenRandom(intptr_t algorithm, void* out, int32_t n, int32_t flags)
{
    if (algorithm || flags != 2 /* BCRYPT_USE_SYSTEM_PREFERRED_RNG */) return 0xc00000bb;
    if (n < 0 || (n && !out)) return 0xc000000d;
    if (!n) return 0;
#if defined(WIND_PHONE80)
    // WP80 exposes rand_s through its system VC11 CRT on x86 and ARM.
    // BCryptGenRandom is in the RestrictedAPI section of AllowList.xml.
    BYTE* p = static_cast<BYTE*>(out);
    for (int32_t left = n; left > 0; ) {
        unsigned int word = 0;
        if (rand_s(&word)) {
            SecureZeroMemory(&word, sizeof(word));
            SecureZeroMemory(out, n);
            return 0xc0000001;
        }
        int32_t count = left < 4 ? left : 4;
        memcpy(p, &word, count);
        SecureZeroMemory(&word, sizeof(word));
        p += count;
        left -= count;
    }
    return 0;
#else
    using namespace wind_crypto;
    Apartment apartment;
    ComPtr<ICryptographicBufferStatics> factory;
    ComPtr<IBuffer> data;
    if (!apartment.ready() || !buffers(factory) || FAILED(factory->GenerateRandom(n, &data)) ||
        !copyBytes(factory.Get(), data.Get(), out, n)) return 0xc0000001;
    return 0;
#endif
}
