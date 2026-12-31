#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>

using visit = int32_t (__stdcall *)(intptr_t, intptr_t);

extern "C" __declspec(dllexport) intptr_t __stdcall Echo(intptr_t value)
{
    return value;
}

extern "C" __declspec(dllexport) int32_t __stdcall Observe(intptr_t left, intptr_t right, visit check)
{
    int32_t result = check(left, right);
    result += check(right, left);
    SetLastError(531);
    return result;
}

extern "C" __declspec(dllexport) void __stdcall Write(intptr_t value, intptr_t* slot)
{
    *slot = value;
}
