#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <stdint.h>
#include <cstring>
#include <cwchar>
#pragma comment(lib, "ole32.lib")

#define ENTRY extern "C" __declspec(dllexport)
using make_text = int32_t (__stdcall *)(char**, wchar_t**);
using make_empty = void (__stdcall *)(char**);
using produce = int32_t (__stdcall *)(char**);
using inspect = int32_t (__stdcall *)(int32_t*, intptr_t);
using update = int32_t (__cdecl *)(uint16_t, uint16_t*);
using fixed_input = int32_t (__stdcall *)(uint8_t*);

ENTRY int32_t __stdcall Receive(make_text callback)
{
    char* utf8 = nullptr;
    wchar_t* wide = nullptr;
    int32_t result = callback(&utf8, &wide);
    bool valid = utf8 && wide && std::strcmp(utf8, "\xf0\x9f\x8c\xb0") == 0
        && std::wcscmp(wide, L"\x6c34") == 0;
    CoTaskMemFree(utf8);
    CoTaskMemFree(wide);
    return valid ? result : -1;
}

ENTRY int32_t __stdcall ReceiveEmpty(make_empty callback)
{
    char* value = nullptr;
    callback(&value);
    if (!value) return 1;
    int32_t result = *value == 0 ? 2 : -1;
    CoTaskMemFree(value);
    return result;
}

static int32_t __stdcall Produce(char** value)
{
    *value = static_cast<char*>(CoTaskMemAlloc(6));
    if (!*value) return -1;
    std::memcpy(*value, "hello", 6);
    return 3;
}

ENTRY produce __stdcall GetProducer() { return Produce; }

ENTRY int32_t __stdcall Counted(inspect callback)
{
    int32_t data[] = { 3, -5, 8, 13 };
    int32_t result = callback(data, 4);
    return data[0] == 3 ? result : -1;
}

ENTRY int32_t __stdcall Change(update callback)
{
    uint16_t data[] = { 7, 11, 13, 17 };
    int32_t result = callback(2, data);
    if (result != 19) return result;
    if (data[0] != 131) return -2;
    if (data[2] != 65534) return -3;
    if (data[3] != 17) return -4;
    return result;
}

ENTRY int32_t __stdcall Constant(fixed_input callback)
{
    uint8_t data[] = { 21, 34, 55, 89, 144 };
    return callback(data);
}
