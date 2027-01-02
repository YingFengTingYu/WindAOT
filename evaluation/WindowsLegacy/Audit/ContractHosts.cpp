// Optional, active loader evidence. This is deliberately separate from
// ExportCatalog. Only query Windows API-set names in the system search
// partition. No exported function from a queried contract is called.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>
#include <cstring>
#include <cwchar>

int main()
{
    FILE* file;
    if (fopen_s(&file, "contracts.txt", "rb")) return 1;
    char name[192];
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX);
    std::printf("contracts\t1\tx%d\n", sizeof(void*) == 8 ? 64 : 86);
    unsigned count = 0;
    while (std::fgets(name, sizeof(name), file))
    {
        name[std::strcspn(name, "\r\n")] = 0;
        if ((std::strncmp(name, "api-ms-win-", 11) && std::strncmp(name, "ext-ms-win-", 11)) ||
            std::strlen(name) < 16 || std::strcmp(name + std::strspn(name, "abcdefghijklmnopqrstuvwxyz0123456789-"), ".dll"))
            return 2;
        auto module = LoadLibraryExA(name, nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        ++count;
        if (!module)
        {
            DWORD error = GetLastError();
            std::printf("%s\t-\t%lu\n", name, error);
            continue;
        }
        wchar_t path[MAX_PATH];
        DWORD length = GetModuleFileNameW(module, path, MAX_PATH);
        if (!length || length >= MAX_PATH) return 3;
        auto leaf = std::wcsrchr(path, L'\\');
        if (!leaf || !leaf[1]) return 4;
        std::printf("%s\t%ls\t0\n", name, leaf + 1);
        FreeLibrary(module);
    }
    if (!count || std::ferror(file)) return 5;
    std::fclose(file);
    std::printf("end\t%u\n", count);
    return std::fflush(stdout) || std::ferror(stdout) ? 6 : 0;
}
