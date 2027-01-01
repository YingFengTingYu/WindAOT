#import <Foundation/Foundation.h>
#import <CoreText/CoreText.h>
#include <cstdlib>
#include <cstring>

extern "C" char* ReadBundlePath()
{
    @autoreleasepool {
        NSBundle* bundle = [NSBundle mainBundle];
        NSDictionary* config = [bundle objectForInfoDictionaryKey:@"WindParameters"];
        if (![[config objectForKey:@"Flag"] boolValue] ||
            ![[config objectForKey:@"String"] isEqualToString:@"Wind @HOME@ ${HOME} & 雪"])
            return nullptr;
        CTFontRef font = CTFontCreateWithName(CFSTR("Helvetica"), 12, nullptr);
        if (!font) return nullptr;
        CFRelease(font);
        NSString* file = [bundle pathForResource:@"Read Me" ofType:@"txt" inDirectory:@"Assets"];
        return file ? strdup([file fileSystemRepresentation]) : nullptr;
    }
}

extern "C" void ReleaseBundlePath(char* path) { free(path); }
