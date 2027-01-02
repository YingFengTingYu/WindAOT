#include "dn2cpp_windows_timezone.h"

#include "dn2cpp_xp.h"
#include <cstddef>

#ifdef DN2CPP_WIN32_XP
extern "C" DWORD WINAPI dn2cpp_win_GetDynamicTimeZoneInformation(void* output)
{
    using Query = DWORD (WINAPI*)(void*);
    DN2CPP_LOCAL_STATIC(auto, query, dn2cpp_xp::kernel<Query>("GetDynamicTimeZoneInformation"));
    if (query) return query(output);
    TIME_ZONE_INFORMATION rule{};
    DWORD status = ::GetTimeZoneInformation(&rule);
    if (status != TIME_ZONE_ID_INVALID)
    {
        // The legacy rule is the common prefix. XP supplies no dynamic
        // registry key, so CoreLib can match the zone by its rule and name.
        static_assert(offsetof(DYNAMIC_TIME_ZONE_INFORMATION, TimeZoneKeyName) == sizeof(rule), "zone layout");
        ::ZeroMemory(output, sizeof(DYNAMIC_TIME_ZONE_INFORMATION));
        ::CopyMemory(output, &rule, sizeof(rule));
    }
    return status;
}
#endif

bool dn2cpp_windows_zone_rule(int year, Dn2CppWindowsZoneRule* out)
{
    DYNAMIC_TIME_ZONE_INFORMATION dynamic{};
    TIME_ZONE_INFORMATION rule{};
#if _WIN32_WINNT <= 0x0600 && !defined(DN2CPP_WINDOWS_APP)
    // XP has only the active recurring rule. Vista RTM also lacks the
    // per-year query. Prefer the full rules if this image runs on SP1+.
    using Current = DWORD (WINAPI*)(DYNAMIC_TIME_ZONE_INFORMATION*);
    using ForYear = BOOL (WINAPI*)(USHORT, DYNAMIC_TIME_ZONE_INFORMATION*, TIME_ZONE_INFORMATION*);
    DN2CPP_LOCAL_STATIC(auto, current, reinterpret_cast<Current>(
        ::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), "GetDynamicTimeZoneInformation")));
    DN2CPP_LOCAL_STATIC(auto, forYear, reinterpret_cast<ForYear>(
        ::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), "GetTimeZoneInformationForYear")));
    if (!current || !forYear)
    {
        if (::GetTimeZoneInformation(&rule) == TIME_ZONE_ID_INVALID)
            return false;
    }
    else if (current(&dynamic) == TIME_ZONE_ID_INVALID ||
             !forYear(static_cast<USHORT>(year), &dynamic, &rule))
        return false;
#else
    if (::GetDynamicTimeZoneInformation(&dynamic) == TIME_ZONE_ID_INVALID ||
        !::GetTimeZoneInformationForYear(static_cast<USHORT>(year), &dynamic, &rule))
        return false;
#endif
    out->standardMinutes = -(rule.Bias + rule.StandardBias);
    out->daylightMinutes = -(rule.Bias + rule.DaylightBias);
    auto transition = [](const SYSTEMTIME& value) {
        return Dn2CppWindowsZoneTransition{value.wMonth, value.wYear == 0 ? value.wDay : 0,
            value.wDayOfWeek, value.wDay, value.wHour, value.wMinute,
            value.wSecond, value.wMilliseconds};
    };
    out->daylightStart = transition(rule.DaylightDate);
    out->standardStart = transition(rule.StandardDate);
    if (dynamic.DynamicDaylightTimeDisabled)
        out->daylightStart.month = out->standardStart.month = 0;
    return true;
}
