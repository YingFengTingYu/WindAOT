#pragma once

#include <windows.h>
#include <algorithm>
#include <string>
#include <vector>

extern "C" const wchar_t* windaot_package_path(bool image);

// Store and Phone 8.x have neither GetFullPathNameW nor a process-wide
// current directory for apps. Normalize both managed and private CoreLib
// requests relative to Package.InstalledLocation. The OS enforces access.
inline DWORD dn2cpp_package_full_path(const wchar_t* input, std::wstring& result)
{
    if (!input || !*input) return ERROR_INVALID_NAME;
    std::wstring path(input);
    if (path.compare(0, 4, L"\\\\?\\") == 0 || path.compare(0, 4, L"\\??\\") == 0)
    {
        result.swap(path);
        return ERROR_SUCCESS;
    }
    std::replace(path.begin(), path.end(), L'/', L'\\');
    bool unc = path.compare(0, 2, L"\\\\") == 0;
    bool drive = path.size() >= 2 && path[1] == L':';
    if (!unc && !(drive && path.size() >= 3 && path[2] == L'\\'))
    {
        const std::wstring base(windaot_package_path(false));
        if (base.empty()) return ERROR_PATH_NOT_FOUND;
        if (drive)
        {
            if (base.size() < 2 || base[1] != L':' || (path[0] | 32) != (base[0] | 32))
                return ERROR_INVALID_DRIVE;
            path.erase(0, 2);
        }
        if (!path.empty() && path[0] == L'\\')
            path = base.substr(0, 2) + path;
        else
            path = base + L"\\" + path;
        unc = path.compare(0, 2, L"\\\\") == 0;
    }
    result = path.substr(0, unc ? 2 : 3);
    std::vector<std::wstring> parts;
    for (size_t i = result.size(); i < path.size(); )
    {
        size_t end = path.find(L'\\', i);
        if (end == std::wstring::npos) end = path.size();
        std::wstring part = path.substr(i, end - i);
        if (part == L"..")
        {
            if (parts.size() > (unc ? 2u : 0u)) parts.pop_back();
        }
        else if (!part.empty() && part != L".")
            parts.push_back(part);
        i = end + 1;
    }
    for (const auto& part : parts)
    {
        if (result.back() != L'\\') result += L'\\';
        result += part;
    }
    if (path.back() == L'\\' && result.back() != L'\\') result += L'\\';
    return result.size() >= 32768 ? ERROR_FILENAME_EXCED_RANGE : ERROR_SUCCESS;
}
