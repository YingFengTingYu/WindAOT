// Pass the absolute path to a DN2CPP_SHARED build of RegisteredWaits.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>
#include <cwchar>

int wmain(int argc, wchar_t** argv)
{
    const bool idle = argc == 3 && std::wcscmp(argv[2], L"--idle") == 0;
    if (argc != 2 && !idle) return 10;
    if (idle && !SetEnvironmentVariableW(L"DOTNET_ThreadPool_ThreadTimeoutMs", L"32")) return 17;
    HMODULE module = LoadLibraryW(argv[1]);
    if (!module) return 11;
    auto entry = reinterpret_cast<int(__cdecl*)()>(GetProcAddress(module, "main"));
    auto stop = reinterpret_cast<int(__cdecl*)(int)>(GetProcAddress(module, "dn2cpp_runtime_quiesce"));
    if (!entry || !stop) return 12;
    int firstCount = 0;
    for (int i = 0; i < 2; ++i)
    {
        // Let CoreLib retire each idle wait thread, then register again
        // without quiescing. Neither handles nor later joins should pile up.
        int waves = idle && i == 1 ? 20 : 1;
        DWORD baseline = 0, handles = 0;
        for (int wave = 0; wave < waves; ++wave)
        {
            if (entry() != 0) return 13;
            if (!idle) continue;
            Sleep(200);
            if (!GetProcessHandleCount(GetCurrentProcess(), &handles)) return 18;
            if (wave == 0) baseline = handles;
        }
        if (idle) std::printf("%d waves, handles %lu to %lu\n", waves, baseline, handles);
        int count = stop(5000);
        std::printf("Quiescence %d joined %d threads\n", i + 1, count);
        if (count < 2) return 14;
        if (stop(5000) != 0) return 15;
        if (i == 0) firstCount = count;
        if (idle && (handles > baseline + 4 || count > firstCount + 4)) return 19;
    }
    if (!FreeLibrary(module)) return 16;
    std::puts("Unload succeeded");
    return 0;
}
