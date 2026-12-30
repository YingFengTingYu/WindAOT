// Compile this DLL with the target SDK. No managed layout is shared with it.
#include <stdint.h>
#include <stddef.h>
#ifdef WIND_ARM_APP
#include <windows.h>
#endif

struct Record {
    uint8_t tag;
    int64_t value;
    void* address;
    long delta;
    double factor;
};

struct Pair { float x, y; };
using Callback = int64_t (__cdecl *)(int32_t, double, int64_t, float);
static_assert(sizeof(long) == 4 && offsetof(Record, value) == 8 &&
              offsetof(Record, address) == 16, "Windows record ABI");
#if defined(_M_ARM)
static_assert(_M_ARM == 7 && _M_ARMT == 7 && _M_ARM_FP >= 30 && _M_ARM_FP < 40, "ARMNT baseline");
static_assert(sizeof(void*) == 4 && alignof(Record) == 8 && sizeof(Record) == 32 &&
              offsetof(Record, delta) == 20 && offsetof(Record, factor) == 24, "ARM32 layout");
#endif

// Ensure consistent undecorated export names on the 32-bit x86 control.
#if defined(_M_IX86)
#pragma comment(linker, "/export:wa_layout=_wa_layout")
#pragma comment(linker, "/export:wa_mixed=_wa_mixed@40")
#pragma comment(linker, "/export:wa_return_pair=_wa_return_pair")
#pragma comment(linker, "/export:wa_invoke=_wa_invoke")
#endif
#define API extern "C" __declspec(dllexport)
#ifdef WIND_ARM_APP
API uint32_t __stdcall wa_thread_id() { return GetCurrentThreadId(); }
#endif
API int __cdecl wa_layout(Record* item, int size, int delta, int factor) {
    if (!item || size != sizeof(Record) || delta != offsetof(Record, delta) ||
        factor != offsetof(Record, factor)) return -1;
    if (item->tag != 0x82 || item->value != -INT64_C(0x123456789) ||
        item->address != item || item->delta != -17 || item->factor != 2.25) return -2;
    item->delta = 29;
    return static_cast<int>(sizeof(void*));
}

API double __stdcall wa_mixed(int a, int64_t b, double c, float d, int e, double f, int g) {
    if (a != 7 || b != INT64_C(0x1234567887654321) || c != 2.5 || d != 3.75f ||
        e != -99 || f != -5.25 || g != 1234) return -1.0;
    return c + d + f + static_cast<double>(a + e + g);
}

// A homogeneous float aggregate exercises the VFP argument and return convention.
API Pair __cdecl wa_return_pair(Pair p, float f) {
    Pair answer = { p.y + f, p.x - f };
    return answer;
}

API int64_t __cdecl wa_invoke(Callback callback) {
    if (!callback) return 0;
#if defined(_M_ARM)
    if (!(reinterpret_cast<uintptr_t>(callback) & 1)) return -1;
#endif
    return callback(71, 11.25, INT64_C(0x100000007), -2.5f);
}
