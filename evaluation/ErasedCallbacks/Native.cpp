#include <stdint.h>
using text = int32_t (__stdcall *)(const char*);
using number = int32_t (__cdecl *)(int32_t);

struct Entry { int32_t tag; text fn; };

extern "C" __declspec(dllexport) int32_t __stdcall Run(text fn)
{
    const char local[] = "hello";
    return fn ? fn(local) : -1;
}

extern "C" __declspec(dllexport) int32_t __stdcall Field(Entry entry)
{
    return entry.tag + Run(entry.fn);
}

extern "C" __declspec(dllexport) int32_t __stdcall Scalar(number fn)
{
    return fn ? fn(23) : -1;
}

extern "C" __declspec(dllexport) intptr_t __stdcall Address(text fn)
{
    return reinterpret_cast<intptr_t>(fn);
}
