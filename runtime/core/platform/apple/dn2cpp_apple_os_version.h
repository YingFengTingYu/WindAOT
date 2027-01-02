#pragma once

#include <stdint.h>

// -[NSProcessInfo operatingSystemVersion] was added in iOS 8 and OS X 10.10.
// Clang encodes a 10.9 deployment as 1090 and a 10.10 deployment as 101000.
#if (defined(__ENVIRONMENT_IPHONE_OS_VERSION_MIN_REQUIRED__) && __ENVIRONMENT_IPHONE_OS_VERSION_MIN_REQUIRED__ < 80000) || \
    (defined(__ENVIRONMENT_MAC_OS_X_VERSION_MIN_REQUIRED__) && __ENVIRONMENT_MAC_OS_X_VERSION_MIN_REQUIRED__ < 101000)
#define DN2CPP_APPLE_LEGACY_OS_VERSION 1
#endif

#ifdef DN2CPP_APPLE_LEGACY_OS_VERSION
bool dn2cpp_apple_legacy_os_version(void* result, intptr_t receiver, intptr_t selector);
#endif

template<class Version>
inline Version dn2cpp_objc_os_version(Version (*send)(intptr_t, intptr_t), intptr_t receiver, intptr_t selector)
{
    static_assert(sizeof(Version) == 3 * sizeof(intptr_t), "Unexpected NSOperatingSystemVersion layout");
#ifdef DN2CPP_APPLE_LEGACY_OS_VERSION
    Version result{};
    if (dn2cpp_apple_legacy_os_version(&result, receiver, selector)) return result;
#endif
    return send(receiver, selector);
}

inline void dn2cpp_objc_os_version(void (*send)(void*, intptr_t, intptr_t), void* result,
                                    intptr_t receiver, intptr_t selector)
{
#ifdef DN2CPP_APPLE_LEGACY_OS_VERSION
    if (dn2cpp_apple_legacy_os_version(result, receiver, selector)) return;
#endif
    send(result, receiver, selector);
}
