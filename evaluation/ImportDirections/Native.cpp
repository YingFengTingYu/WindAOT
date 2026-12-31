#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <cstring>
#include <cwchar>

#define ENTRY extern "C" __declspec(dllexport)
ENTRY int32_t __stdcall EditWide(wchar_t* value)
{
    if (!value || std::wcscmp(value, L"small")) return 0;
    value[0] = L'S';
    return 1;
}

ENTRY int32_t __stdcall EditNarrow(char* value)
{
    if (!value || std::strcmp(value, "small")) return 0;
    value[0] = 'S';
    return 1;
}

ENTRY void __stdcall FillWide(wchar_t* value) { std::memcpy(value, L"abc", sizeof(L"abc")); }
ENTRY void __stdcall FillNarrow(char* value) { std::memcpy(value, "xyz", sizeof("xyz")); }

ENTRY void __stdcall Dirty(int32_t code) { SetLastError(static_cast<DWORD>(code)); }

ENTRY int32_t __cdecl Exchange(int32_t code)
{
    DWORD previous = GetLastError();
    SetLastError(static_cast<DWORD>(code));
    return static_cast<int32_t>(previous);
}

using ExchangeFn = int32_t (__cdecl*)(int32_t);
ENTRY ExchangeFn __stdcall Address() { return &Exchange; }
