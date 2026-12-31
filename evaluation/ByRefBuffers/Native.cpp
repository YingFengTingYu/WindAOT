#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <stdint.h>
#include <cstring>

#pragma comment(lib, "ole32.lib")

#define ENTRY extern "C" __declspec(dllexport)

ENTRY int32_t __stdcall ChangeWide(wchar_t** slot)
{
    if (!slot || !*slot || (*slot)[0] != L'A' || (*slot)[1] != 0x6c34 || (*slot)[2] != 0)
        return -1;
    const wchar_t replacement[] = L"B\x4e2d!";
    void* changed = CoTaskMemRealloc(*slot, sizeof(replacement));
    if (!changed) return -2;
    *slot = static_cast<wchar_t*>(changed);
    std::memcpy(*slot, replacement, sizeof(replacement));
    SetLastError(715);
    return 17;
}

ENTRY int32_t __stdcall ChangeNarrow(char** slot)
{
    if (!slot || !*slot || std::strcmp(*slot, "begin") != 0) return -1;
    (*slot)[0] = 'B';
    return 19;
}

ENTRY int32_t __stdcall ChangeUtf8(char** slot)
{
    if (!slot || !*slot || std::strcmp(*slot, "\xe4\xb8\xad") != 0) return -1;
    CoTaskMemFree(*slot);
    const char result[] = "\xf0\x9f\x8c\xb0";
    *slot = static_cast<char*>(CoTaskMemAlloc(sizeof(result)));
    if (!*slot) return -2;
    std::memcpy(*slot, result, sizeof(result));
    return 21;
}

ENTRY int32_t __stdcall Empty(wchar_t** slot)
{
    if (!slot) return -1;
    if (!*slot) {
        *slot = static_cast<wchar_t*>(CoTaskMemAlloc(sizeof(wchar_t)));
        if (!*slot) return -2;
        **slot = 0;
        return 1;
    }
    if (**slot != 0) return -3;
    CoTaskMemFree(*slot);
    *slot = nullptr;
    return 2;
}

ENTRY void __stdcall Populate(wchar_t** left, char** right)
{
    *left = static_cast<wchar_t*>(CoTaskMemAlloc(2 * sizeof(wchar_t)));
    *right = static_cast<char*>(CoTaskMemAlloc(2));
    if (*left && *right) {
        (*left)[0] = L'W';
        (*left)[1] = 0;
        (*right)[0] = 'N';
        (*right)[1] = 0;
    }
}
