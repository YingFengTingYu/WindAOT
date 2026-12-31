#include <windows.h>
#include <cstdio>
#include <cstdint>
#include <thread>

int main()
{
    const wchar_t name[] = L"WindowsNativeLibrary.dll";
    HMODULE image = LoadLibraryW(name);
    if (!image || GetProcAddress(image, "main") || GetProcAddress(image, "__managed__Main"))
        return 1;
    typedef int (__stdcall *Visit)(wchar_t*);
    typedef int (__stdcall *Count)();
    Visit visit = reinterpret_cast<Visit>(GetProcAddress(image, "Visit"));
    if (!visit) return 2;

    wchar_t left = 0x96ea, right = 0x96ea;
    int a = 0, b = 0;
    std::thread first([&]() { a = visit(&left); });
    std::thread second([&]() { b = visit(&right); });
    first.join();
    second.join();
    if (left != 0x96e8 || right != 0x96e8 || !((a == 1 && b == 2) || (a == 2 && b == 1)))
        return 3;

    if (!FreeLibrary(image) || GetModuleHandleW(name) != image) return 4;
    HMODULE again = LoadLibraryW(name);
    if (again != image) return 5;
    Count count = reinterpret_cast<Count>(GetProcAddress(again, "VisitCount"));
    if (!count || count() != 2) return 6;
    typedef wchar_t (__stdcall *Echo)(uint8_t, int8_t, uint16_t, int16_t, bool, wchar_t);
    Echo echo = reinterpret_cast<Echo>(GetProcAddress(again, "Echo"));
    if (!echo || echo(240, -9, 51000, -1800, true, 0x96ea) != 0x96ea ||
        echo(240, -9, 51000, -1800, false, 0x96ea) != 0) return 8;
    if (!FreeLibrary(again)) return 7;
    std::puts("Two native callers, one managed image");
    return 100;
}
