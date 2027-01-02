// Exercise the XP implementation even on hosts with the native API.
#define WIN32_LEAN_AND_MEAN
#include "../../runtime/core/platform/windows/dn2cpp_xp_files.h"
#include <cstdio>
#include <cwchar>

int main()
{
    static wchar_t name[32768];
    DWORD length = GetModuleFileNameW(nullptr, name, 32768);
    if (!length || length >= 32768) return 1;
    HANDLE file = CreateFileW(name, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return 2;
    auto query = [file](wchar_t* output, DWORD size, DWORD flags) {
        return dn2cpp_xp::final_path(file, output, size, flags);
    };
    DWORD required = query(nullptr, 0, 0);
    if (required < 6 || required >= 32768) return 3;
    name[required - 1] = 1;
    if (query(name, required - 1, 0) != required || name[required - 1] != 1) return 4;
    if (query(name, required, 0) + 1 != required || std::wcslen(name) + 1 != required ||
        std::wcsncmp(name, L"\\\\?\\", 4)) return 5;
    std::puts("Final path size, truncation and terminator passed");
    if (query(name, required, 2 /* VOLUME_NAME_NT */) || GetLastError() != ERROR_NOT_SUPPORTED)
        return 6;
    if (query(nullptr, 1, 0) || GetLastError() != ERROR_INVALID_PARAMETER) return 7;
    std::puts("XP unsupported format and invalid buffer passed");
    CloseHandle(file);
    if (dn2cpp_xp::final_path(INVALID_HANDLE_VALUE, name, required, 0) ||
        GetLastError() != ERROR_INVALID_HANDLE) return 8;
    std::puts("Invalid file handle rejected");
    return 0;
}
