#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <cstring>
#include <cwchar>

#define ENTRY extern "C" __declspec(dllexport)
using narrow = int32_t (__stdcall *)(const char*);
using wide = int32_t (__cdecl *)(const wchar_t*);

static int32_t __stdcall NativeText(const char* text)
{
    if (!text) return 101;
    return std::strcmp(text, "native") == 0 ? 31 : -1;
}

static int32_t __cdecl NativeWide(const wchar_t* text)
{
    return text && std::wcscmp(text, L"\x6c34") == 0 ? 32 : -1;
}

ENTRY narrow __stdcall GetText(int32_t enabled)
{
    SetLastError(827);
    return enabled ? NativeText : nullptr;
}

ENTRY wide __stdcall GetWide() { return NativeWide; }

ENTRY narrow __stdcall Identity(narrow cb) { return cb; }

ENTRY int32_t __stdcall Observe(narrow cb)
{
    if (!cb) return 3;
    const char local[] = "hello";
    return cb(local) + cb(nullptr);
}

ENTRY int32_t __stdcall ObserveWide(wide cb)
{
    const wchar_t local[] = L"\x6c34";
    return cb(local);
}

ENTRY int32_t __stdcall ObserveUtf8(narrow cb)
{
    const char local[] = "\xf0\x9f\x8c\xb0";
    return cb(local);
}

ENTRY int32_t __stdcall Exchange(narrow* slot)
{
    int32_t original = *slot ? (*slot)("hello") : 0;
    *slot = NativeText;
    return original;
}

ENTRY void __stdcall Reset(narrow* slot) { *slot = nullptr; }
ENTRY void __stdcall Fill(narrow* slot) { *slot = NativeText; }
ENTRY int32_t __stdcall IsNative(narrow cb) { return cb == NativeText ? 1 : 0; }
