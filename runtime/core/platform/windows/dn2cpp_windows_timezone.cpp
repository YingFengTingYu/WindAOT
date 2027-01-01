#include "dn2cpp_windows_timezone.h"

#include <windows.h>

bool dn2cpp_windows_zone_rule(int year, Dn2CppWindowsZoneRule* out)
{
    DYNAMIC_TIME_ZONE_INFORMATION dynamic{};
    TIME_ZONE_INFORMATION rule{};
#if _WIN32_WINNT <= 0x0600 && !defined(DN2CPP_WINDOWS_APP)
    // XP has only the active recurring rule. Vista RTM also lacks the
    // per-year query. Prefer the full rules if this image runs on SP1+.
    using Current = DWORD (WINAPI*)(DYNAMIC_TIME_ZONE_INFORMATION*);
    using ForYear = BOOL (WINAPI*)(USHORT, DYNAMIC_TIME_ZONE_INFORMATION*, TIME_ZONE_INFORMATION*);
    static auto current = reinterpret_cast<Current>(
        ::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), "GetDynamicTimeZoneInformation"));
    static auto forYear = reinterpret_cast<ForYear>(
        ::GetProcAddress(::GetModuleHandleW(L"kernel32.dll"), "GetTimeZoneInformationForYear"));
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
