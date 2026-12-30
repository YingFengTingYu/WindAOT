#include <cstdint>

#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#define PLATFORM __stdcall
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#define PLATFORM
#endif

// Only the declared low byte or word belongs to the result.
static uint8_t add8(uint8_t a, uint8_t b) { return static_cast<uint8_t>(a + b); }
static int8_t half8(int8_t a) { return static_cast<int8_t>(a / 2); }
static uint16_t PLATFORM add16(uint16_t a, uint16_t b) { return static_cast<uint16_t>(a + b); }
static int16_t PLATFORM half16(int16_t a) { return static_cast<int16_t>(a / 2); }
static uint8_t tag(uint8_t a, int16_t b) { return static_cast<uint8_t>(a - b); }
static int16_t delta(int16_t a, uint8_t b) { return static_cast<int16_t>(a + b); }
static int64_t wide(int64_t a, uint64_t b) { return a + static_cast<int64_t>(b >> 32); }

EXPORT intptr_t lookup(int32_t id)
{
    switch (id)
    {
        case 0: return reinterpret_cast<intptr_t>(&add8);
        case 1: return reinterpret_cast<intptr_t>(&half8);
        case 2: return reinterpret_cast<intptr_t>(&add16);
        case 3: return reinterpret_cast<intptr_t>(&half16);
        case 4: return reinterpret_cast<intptr_t>(&tag);
        case 5: return reinterpret_cast<intptr_t>(&delta);
        case 6: return reinterpret_cast<intptr_t>(&wide);
        default: return 0;
    }
}
