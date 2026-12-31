// Pass the absolute path to a DN2CPP_SHARED build of RegisteredWaits.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>

int wmain(int argc, wchar_t** argv)
{
    if (argc != 2) return 10;
    HMODULE module = LoadLibraryW(argv[1]);
    if (!module) return 11;
    auto entry = reinterpret_cast<int(__cdecl*)()>(GetProcAddress(module, "main"));
    auto stop = reinterpret_cast<int(__cdecl*)(int)>(GetProcAddress(module, "dn2cpp_runtime_quiesce"));
    if (!entry || !stop) return 12;
    for (int i = 0; i < 2; ++i)
    {
        if (entry() != 0) return 13;
        int count = stop(5000);
        std::printf("Quiescence %d joined %d threads\n", i + 1, count);
        if (count < 2) return 14;
        if (stop(5000) != 0) return 15;
    }
    if (!FreeLibrary(module)) return 16;
    std::puts("Unload succeeded");
    return 0;
}
