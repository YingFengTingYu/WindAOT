#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>

using visit = int32_t (__stdcall *)(intptr_t);

extern "C" __declspec(dllexport) void __stdcall Fill(intptr_t* slot, intptr_t next)
{
    *slot = next;
    SetLastError(473);
}

extern "C" __declspec(dllexport) intptr_t __stdcall Exchange(intptr_t* slot, intptr_t next)
{
    intptr_t previous = *slot;
    *slot = next;
    return previous;
}

extern "C" __declspec(dllexport) int32_t __stdcall Visit(intptr_t* slot, intptr_t next, visit check)
{
    int32_t result = check(*slot);
    *slot = next;
    SetLastError(474);
    return result;
}

extern "C" __declspec(dllexport) void __stdcall Split(intptr_t* a, intptr_t* b)
{
    *a = 41;
    *b = 42;
}
