#include <TargetConditionals.h>
#include <errno.h>

void AppleSetError(int code) { errno = code; }

#ifdef WIND_ARCHIVE_UPDATED
int AppleArchiveUpdated(void) { return 1; }
#endif

int ApplePlatform(void)
{
#if TARGET_OS_MACCATALYST
    return 6;
#elif TARGET_OS_VISION || TARGET_OS_XR
    return TARGET_OS_SIMULATOR ? 12 : 11;
#elif TARGET_OS_WATCH
    return TARGET_OS_SIMULATOR ? 9 : 4;
#elif TARGET_OS_TV
    return TARGET_OS_SIMULATOR ? 8 : 3;
#elif TARGET_OS_IOS
    return TARGET_OS_SIMULATOR ? 7 : 2;
#elif TARGET_OS_OSX
    return 1;
#else
#error Unsupported test platform
#endif
}
