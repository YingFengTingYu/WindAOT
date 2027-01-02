#include "dn2cpp_xp_locale.h"
#include "../../dn2cpp_thread_local.h"
#include <cstring>

#if !defined(DN2CPP_WINDOWS_APP) && _WIN32_WINNT < 0x0601
namespace
{
int copy_name(const wchar_t* name, LPWSTR out, int capacity)
{
    int required = static_cast<int>(std::wcslen(name)) + 1;
    if (!capacity) return required;
    if (!out || capacity < required) { ::SetLastError(ERROR_INSUFFICIENT_BUFFER); return 0; }
    std::wmemmove(out, name, required);
    return required;
}

int WINAPI resolve_locale(LPCWSTR name, LPWSTR out, int capacity)
{
#ifdef DN2CPP_WIN32_XP
    bool neutral;
    LCID id = dn2cpp_xp::lookup(name, neutral);
    if (!id) return 0;
    std::wstring resolved = dn2cpp_xp::locale_name(id);
    if (resolved.empty()) return 0;
    return copy_name(resolved.c_str(), out, capacity);
#else
    LCID id = ::LocaleNameToLCID(name, 0);
    return id ? ::LCIDToLocaleName(id, out, capacity, 0) : 0;
#endif
}

int WINAPI locale_info(LPCWSTR name, LCTYPE type, LPWSTR out, int capacity)
{
    const LCTYPE isNeutral = 0x71 /* LOCALE_INEUTRAL */ | LOCALE_RETURN_NUMBER;
    using Query = int (WINAPI*)(LPCWSTR, LCTYPE, LPWSTR, int);
    DN2CPP_LOCAL_STATIC(auto, query, reinterpret_cast<Query>(::GetProcAddress(
        ::GetModuleHandleW(L"kernel32.dll"), "GetLocaleInfoEx")));
    if (query)
    {
        int result = query(name, type, out, capacity);
        if (result || type != isNeutral) return result;
    }
#ifdef DN2CPP_WIN32_XP
    bool neutral;
    LCID id = dn2cpp_xp::lookup(name, neutral);
    if (!id) return 0;
    if (type == 0x5c /* LOCALE_SNAME */)
        return neutral ? copy_name(name, out, capacity) : resolve_locale(name, out, capacity);
    if (type != isNeutral) return ::GetLocaleInfoW(id, type, out, capacity);
#else
    // Vista accepts specific locale names but has no LOCALE_INEUTRAL.
    if (type != isNeutral || !::LocaleNameToLCID(name, 0)) return 0;
    bool neutral = name && *name && !std::wcschr(name, L'-');
#endif
    if (!capacity) return 2;
    if (!out || capacity < 2) { ::SetLastError(ERROR_INSUFFICIENT_BUFFER); return 0; }
    DWORD number = neutral;
    std::memcpy(out, &number, sizeof(number));
    return 2;
}

// CAL_SMONTHDAY was added in Windows 7. Use the month and numeric day
// portion of this calendar's actual long date, including quoted suffixes.
int month_day(LCID id, CALID calendar, LPWSTR out, int capacity)
{
    wchar_t pattern[256];
    if (!::GetCalendarInfoW(id, calendar, CAL_SLONGDATE, pattern, 256, nullptr)) return 0;
    wchar_t* start = nullptr;
    for (wchar_t* p = pattern; *p;)
    {
        wchar_t* token = p;
        wchar_t field = *p++;
        if (field == L'\'')
        {
            while (*p && *p++ != L'\'') {}
            continue;
        }
        while (*p == field) ++p;
        if (field != L'M' && (field != L'd' || p - token > 2)) continue;
        if (!start) { start = token; continue; }
        if (field == *start) break;
        while (*p == L'\'')
        {
            ++p;
            while (*p && *p++ != L'\'') {}
        }
        *p = 0;
        return copy_name(start, out, capacity);
    }
    ::SetLastError(ERROR_INVALID_DATA);
    return 0;
}

int WINAPI calendar_info(LPCWSTR name, CALID calendar, LPCWSTR reserved, CALTYPE type,
    LPWSTR out, int capacity, LPDWORD number)
{
    if (reserved) { ::SetLastError(ERROR_INVALID_PARAMETER); return 0; }
#ifdef DN2CPP_WIN32_XP
    bool neutral;
    LCID id = dn2cpp_xp::lookup(name, neutral);
#else
    LCID id = ::LocaleNameToLCID(name, 0);
#endif
    if (!id) return 0;
    if (type == 0x38 /* CAL_SMONTHDAY */) return month_day(id, calendar, out, capacity);
    return ::GetCalendarInfoW(id, calendar, type, out, capacity, number);
}

#ifdef DN2CPP_WIN32_XP
// XP enumerators have no LPARAM. Enumeration is synchronous and a managed
// callback can start another enumeration on the same thread.
using DateCallback = BOOL (CALLBACK*)(LPWSTR, CALID, LPWSTR, LPARAM);
using TimeCallback = BOOL (CALLBACK*)(LPWSTR, LPARAM);
template<class T> struct Enumeration
{
    DN2CPP_THREAD_SLOT(Enumeration*, current)
    Enumeration* previous;
    T callback;
    LPARAM context;
    Enumeration(T fn, LPARAM arg) : previous(current()), callback(fn), context(arg) { current() = this; }
    ~Enumeration() { current() = previous; }
};

BOOL CALLBACK on_date(LPWSTR value, CALID id)
{
    auto* state = Enumeration<DateCallback>::current();
    return state->callback(value, id, nullptr, state->context);
}

BOOL CALLBACK on_time(LPWSTR value)
{
    auto* state = Enumeration<TimeCallback>::current();
    return state->callback(value, state->context);
}

BOOL WINAPI enum_dates(DateCallback fn, LPCWSTR name, CALID calendar, LPCWSTR reserved,
    CALTYPE type, LPARAM context)
{
    if (!fn || reserved) { ::SetLastError(ERROR_INVALID_PARAMETER); return FALSE; }
    bool neutral;
    LCID id = dn2cpp_xp::lookup(name, neutral);
    Enumeration<DateCallback> state(fn, context);
    return id && ::EnumCalendarInfoExW(on_date, id, calendar, type);
}

BOOL WINAPI enum_times(TimeCallback fn, LPCWSTR name, DWORD flags, LPARAM context)
{
    if (!fn) { ::SetLastError(ERROR_INVALID_PARAMETER); return FALSE; }
    bool neutral;
    LCID id = dn2cpp_xp::lookup(name, neutral);
    Enumeration<TimeCallback> state(fn, context);
    return id && ::EnumTimeFormatsW(on_time, id, flags);
}
#endif
}

void* dn2cpp_win_calendar_import(const char* name)
{
    DN2CPP_LOCAL_STATIC(HMODULE, kernel, ::GetModuleHandleW(L"kernel32.dll"));
    DN2CPP_LOCAL_STATIC(auto, resolve, ::GetProcAddress(kernel, "ResolveLocaleName"));
    if (!std::strcmp(name, "ResolveLocaleName"))
        return resolve ? reinterpret_cast<void*>(resolve) : reinterpret_cast<void*>(&resolve_locale);
    if (!std::strcmp(name, "GetLocaleInfoEx"))
        return resolve ? reinterpret_cast<void*>(::GetProcAddress(kernel, name)) : reinterpret_cast<void*>(&locale_info);
    if (!std::strcmp(name, "GetCalendarInfoEx"))
        return resolve ? reinterpret_cast<void*>(::GetProcAddress(kernel, name)) : reinterpret_cast<void*>(&calendar_info);
    bool dates = !std::strcmp(name, "EnumCalendarInfoExEx");
    if (!dates && std::strcmp(name, "EnumTimeFormatsEx")) return nullptr;
    auto fn = ::GetProcAddress(kernel, name);
#ifdef DN2CPP_WIN32_XP
    if (!fn) return dates ? reinterpret_cast<void*>(&enum_dates) : reinterpret_cast<void*>(&enum_times);
#endif
    return reinterpret_cast<void*>(fn);
}
#endif
