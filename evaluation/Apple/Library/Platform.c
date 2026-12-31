#include <TargetConditionals.h>
#include <errno.h>

void AppleSetError(int code) { errno = code; }

#ifdef WIND_ARCHIVE_UPDATED
int AppleArchiveUpdated(void) { return 1; }
#endif

int ApplePlatform(void)
{
#if TARGET_OS_OSX
    return 1;
#elif TARGET_OS_IOS && TARGET_OS_SIMULATOR
    return 7;
#elif TARGET_OS_IOS
    return 2;
#else
#error Unsupported test platform
#endif
}
