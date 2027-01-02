#import <Foundation/Foundation.h>
#include <CoreGraphics/CGBase.h>
#include <TargetConditionals.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

// Check the actual native ABI and collector, independently of the requested
// target in windaot.json and the process environment.
extern int GC_is_incremental_mode(void);

// Check the SDK types even for a device slice that cannot run on this Mac.
_Static_assert(sizeof(long) == sizeof(void *), "Unexpected Darwin C long width");
_Static_assert(sizeof(CGFloat) == sizeof(void *), "Unexpected CGFloat width");
#if defined(__aarch64__) && defined(__ILP32__)
_Static_assert(sizeof(void *) == 4 && TARGET_OS_WATCH && !TARGET_OS_SIMULATOR,
               "Expected the watchOS arm64_32 device ABI");
#endif

int WindApplePlatform(void)
{
#if TARGET_OS_MACCATALYST
    return 6;
#elif TARGET_OS_WATCH
    return TARGET_OS_SIMULATOR ? 9 : 4;
#elif TARGET_OS_TV
    return TARGET_OS_SIMULATOR ? 8 : 3;
#elif TARGET_OS_VISION || TARGET_OS_XR
    return TARGET_OS_SIMULATOR ? 12 : 11;
#elif TARGET_OS_IPHONE
    return TARGET_OS_SIMULATOR ? 7 : 2;
#else
    return 1;
#endif
}

intptr_t WindAppleWord(intptr_t input)
{
    return (intptr_t)((uintptr_t)input ^ sizeof(void *));
}

int WindAppleGC(void)
{
    return GC_is_incremental_mode() != 0;
}

char *WindAppleResource(void)
{
    @autoreleasepool {
        NSString *file = [[NSBundle mainBundle] pathForResource:@"Probe" ofType:@"txt" inDirectory:@"Assets"];
        return file ? strdup(file.fileSystemRepresentation) : NULL;
    }
}

void WindAppleFree(char *value) { free(value); }
