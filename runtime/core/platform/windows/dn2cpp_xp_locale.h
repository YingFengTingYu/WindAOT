#pragma once

#include "dn2cpp_xp.h"
#include <cwchar>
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
    DN2CPP_LOCAL_STATIC(auto, query, kernel<Query>("GetUserDefaultLocaleName"));
    if (query) return query(buffer, capacity);
    std::wstring name = locale_name(::GetUserDefaultLCID());
    if (name.empty() || name.size() >= static_cast<size_t>(capacity)) return 0;
    std::char_traits<wchar_t>::copy(buffer, name.c_str(), name.size() + 1);
    return static_cast<int>(name.size() + 1);
}

struct Locale
{
    LCID id;
    std::wstring name;
};

inline std::vector<Locale>& locales()
{
    DN2CPP_LOCAL_DEFAULT(std::vector<Locale>, names);
    return names;
}

inline BOOL CALLBACK add_locale(LPWSTR value)
{
    auto id = static_cast<LCID>(wcstoul(value, nullptr, 16));
    auto name = locale_name(id);
    if (!name.empty()) locales().push_back({id, name});
    return TRUE;
}

inline LCID lookup(const wchar_t* name, bool& neutral)
{
    neutral = false;
    if (!name) return ::GetUserDefaultLCID();
    if (!*name) return LOCALE_INVARIANT;
    // EnumSystemLocalesW has no context argument. C++11 once-only
    // initialization publishes the completed list to concurrent readers.
    DN2CPP_LOCAL_STATIC(const BOOL, ok, ::EnumSystemLocalesW(add_locale, LCID_SUPPORTED));
    if (!ok) return 0;
    size_t length = std::wcslen(name);
    LCID fallback = 0;
    for (const auto& entry : locales())
    {
        if (!_wcsicmp(entry.name.c_str(), name)) return entry.id;
        if ((entry.name.size() > length && entry.name[length] == L'-' &&
                !_wcsnicmp(entry.name.c_str(), name, length)) ||
            (!_wcsicmp(name, L"zh-Hans") && entry.name == L"zh-CN") ||
            (!_wcsicmp(name, L"zh-Hant") && entry.name == L"zh-TW"))
            if (!fallback || SUBLANGID(LANGIDFROMLCID(entry.id)) == SUBLANG_DEFAULT)
                fallback = entry.id;
    }
    neutral = fallback != 0;
    if (!fallback) ::SetLastError(ERROR_INVALID_PARAMETER);
    return fallback;
}

inline bool supports(const std::wstring& name)
{
    using Query = int (WINAPI*)(LPCWSTR, LCTYPE, LPWSTR, int);
    DN2CPP_LOCAL_STATIC(auto, query, kernel<Query>("GetLocaleInfoEx"));
    if (query)
    {
        wchar_t locale[LOCALE_NAME_MAX_LENGTH];
        return query(name.c_str(), 0x5c /* LOCALE_SNAME */, locale, LOCALE_NAME_MAX_LENGTH) != 0;
    }
    bool neutral;
    return lookup(name.c_str(), neutral) != 0;
}
}
#endif
