#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <stdint.h>
#include <cstring>

#pragma comment(lib, "ole32.lib")
#define ENTRY extern "C" __declspec(dllexport)

template<class T> static T* make(size_t count)
{
    return static_cast<T*>(CoTaskMemAlloc(sizeof(T) * count));
}

ENTRY int32_t __stdcall Bytes(uint8_t** data, uint8_t* count)
{
    *count = 131;
    *data = make<uint8_t>(*count);
    if (!*data) return 0;
    for (int i = 0; i < *count; ++i) (*data)[i] = static_cast<uint8_t>(i + 5);
    SetLastError(813);
    return 7;
}

ENTRY void __stdcall Fixed(int32_t** data)
{
    *data = make<int32_t>(3);
    if (*data) {
        (*data)[0] = -89;
        (*data)[1] = 61;
        (*data)[2] = 205;
    }
}

ENTRY void __stdcall Plus(int16_t count, int32_t** data)
{
    if (count == 2) Fixed(data);
}

ENTRY int32_t __stdcall Inspect(int32_t** data, int32_t count)
{
    if (!*data || count != 3 || (*data)[0] != 11 || (*data)[2] != 13) return -1;
    (*data)[1] = -24;
    return 9;
}

ENTRY int32_t __stdcall Grow(int32_t** data, int32_t* count)
{
    if (!*data || *count != 2 || (*data)[0] != -3 || (*data)[1] != 4) return -1;
    int32_t* grown = static_cast<int32_t*>(CoTaskMemRealloc(*data, 4 * sizeof(int32_t)));
    if (!grown) return -2;
    *count = 4;
    *data = grown;
    grown[2] = 5;
    grown[3] = 6;
    return 10;
}

struct Point { int32_t x; int32_t y; };

ENTRY void __stdcall Points(Point** data, intptr_t size)
{
    *data = size == 2 ? make<Point>(2) : nullptr;
    if (*data) {
        (*data)[0] = { 21, -34 };
        (*data)[1] = { 55, 89 };
    }
}

ENTRY void __stdcall None(uint8_t** data, int32_t* count)
{
    *data = nullptr;
    *count = 0;
}

ENTRY void __stdcall Count(uint8_t** data, int64_t count)
{
    *data = make<uint8_t>(1);
    if (*data) **data = static_cast<uint8_t>(count);
}
