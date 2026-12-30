#include <stdint.h>
#ifdef _WIN32
#define API extern "C" __declspec(dllexport) int32_t __stdcall
#else
#define API extern "C" int32_t
#endif

API exchange_wide(uint16_t* unit, int32_t replacement)
{
    if (!unit) return -1;
    uint16_t original = *unit;
    *unit = static_cast<uint16_t>(replacement);
    return original;
}

API same_unit(uint16_t* a, uint16_t* b)
{
    if (!a || a != b) return -1;
    *a = 0xD834;
    return *b;
}

API write_wide(uint16_t* result)
{
    if (!result) return -1;
    *result = 0xFFFE;
    return 1;
}

API exchange_narrow(uint8_t* unit, int32_t replacement)
{
    if (!unit) return -1;
    uint8_t original = *unit;
    *unit = static_cast<uint8_t>(replacement);
    return original;
}

API write_narrow(uint8_t* result)
{
    if (!result) return -1;
    *result = 'w';
    return 1;
}

struct Pair { int32_t count; float weight; };
static Pair storage = { 13, 5.5f };
#ifdef _WIN32
extern "C" __declspec(dllexport) Pair* __stdcall pair_address()
#else
extern "C" Pair* pair_address()
#endif
{
    return &storage;
}

#ifdef _WIN32
API exchange_auto(uint16_t* unit, int32_t replacement) { return exchange_wide(unit, replacement); }
#else
API exchange_auto(uint8_t* unit, int32_t replacement) { return exchange_narrow(unit, replacement); }
#endif
