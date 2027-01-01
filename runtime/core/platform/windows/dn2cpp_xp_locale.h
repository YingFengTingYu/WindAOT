#pragma once

#include "dn2cpp_xp.h"
#include <string>
#include <vector>

#ifdef DN2CPP_WIN32_XP
namespace dn2cpp_xp
{
// XP exposes LCIDs, not locale names. Build names from the OS's ISO
// fields, never the localized language/country display strings.
inline std::wstring locale_name(LCID id)
{
    wchar_t lang[16], country[16];
    if (!::GetLocaleInfoW(id, LOCALE_SISO639LANGNAME, lang, 16) ||
        !::GetLocaleInfoW(id, LOCALE_SISO3166CTRYNAME, country, 16))
        return {};
    std::wstring name(lang);
    if (*country) name.append(L"-").append(country);
    return name;
}

inline int default_name(wchar_t* buffer, int capacity)
{
    using Query = int (WINAPI*)(wchar_t*, int);
    static auto query = kernel<Query>("GetUserDefaultLocaleName");
    if (query) return query(buffer, capacity);
    std::wstring name = locale_name(::GetUserDefaultLCID());
    if (name.empty() || name.size() >= static_cast<size_t>(capacity)) return 0;
    std::char_traits<wchar_t>::copy(buffer, name.c_str(), name.size() + 1);
    return static_cast<int>(name.size() + 1);
}

inline std::vector<std::wstring>& locale_names()
{
    static std::vector<std::wstring> names;
    return names;
}

inline BOOL CALLBACK add_locale(LPWSTR value)
{
    auto name = locale_name(static_cast<LCID>(wcstoul(value, nullptr, 16)));
    if (!name.empty()) locale_names().push_back(name);
    return TRUE;
}

inline bool supports(const std::wstring& name)
{
    using Query = int (WINAPI*)(LPCWSTR, LCTYPE, LPWSTR, int);
    static auto query = kernel<Query>("GetLocaleInfoEx");
    if (query)
    {
        wchar_t locale[LOCALE_NAME_MAX_LENGTH];
        return query(name.c_str(), 0x5c /* LOCALE_SNAME */, locale, LOCALE_NAME_MAX_LENGTH) != 0;
    }
    // EnumSystemLocalesW has no context argument. C++11 once-only
    // initialization publishes the completed list to concurrent readers.
    static const BOOL ok = ::EnumSystemLocalesW(add_locale, LCID_SUPPORTED);
    if (!ok) return false;
    for (const auto& candidate : locale_names())
    {
        if (candidate == name || (candidate.size() > name.size() && candidate[name.size()] == L'-' &&
            candidate.compare(0, name.size(), name) == 0)) return true;
        if ((name == L"zh-Hans" && candidate == L"zh-CN") ||
            (name == L"zh-Hant" && candidate == L"zh-TW")) return true;
    }
    return false;
}
}
#endif
