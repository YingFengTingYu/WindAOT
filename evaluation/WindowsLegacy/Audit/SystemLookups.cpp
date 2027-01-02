// API-set resolution can depend on the importer. Ask the guest loader
// for the owner of Kernel32 forwarders without calling the target API.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>
#include <cstring>
#include <cwchar>

int main()
{
    FILE* file;
    if (fopen_s(&file, "forwarders.txt", "rb")) return 1;
    HMODULE kernel = GetModuleHandleW(L"kernel32.dll");
    if (!kernel) return 2;
    std::printf("forwarders\t1\tx%d\n", sizeof(void*) == 8 ? 64 : 86);
    unsigned count = 0;
    char key[256];
    while (std::fgets(key, sizeof(key), file))
    {
        key[std::strcspn(key, "\r\n")] = 0;
        const char* name = key + 13;
        if (std::strncmp(key, "kernel32.dll!", 13) || !*name ||
            name[std::strspn(name, "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_")])
            return 3;
        ++count;
        FARPROC address = GetProcAddress(kernel, name);
        if (!address)
        {
            DWORD error = GetLastError();
            std::printf("%s\t-\t%lu\n", key, error);
            continue;
        }
        HMODULE owner = nullptr;
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(address), &owner))
            return 4;
        wchar_t path[MAX_PATH];
        DWORD length = GetModuleFileNameW(owner, path, MAX_PATH);
        if (!length || length >= MAX_PATH) return 5;
        auto leaf = std::wcsrchr(path, L'\\');
        if (!leaf || !leaf[1]) return 6;
        // A different export or an anonymous target cannot be matched
        // to the offline name table using this probe.
        if (GetProcAddress(owner, name) != address)
            std::printf("%s\t-\t%lu\n", key, static_cast<DWORD>(ERROR_INVALID_NAME));
        else
            std::printf("%s\t%ls\t0\n", key, leaf + 1);
    }
    if (!count || std::ferror(file)) return 7;
    std::fclose(file);
    std::printf("end\t%u\n", count);
    return std::fflush(stdout) || std::ferror(stdout) ? 8 : 0;
}
