// The managed entry owns any AppKit / UIKit lifecycle. Drain the main pool
// and terminate without racing C++ static destructors against GC workers.
#import <Foundation/Foundation.h>
#include <stdio.h>
#include <stdlib.h>

extern int __managed__Main(int argc, char **argv);

int main(int argc, char **argv)
{
    int result;
    @autoreleasepool {
        result = __managed__Main(argc, argv);
    }
    fflush(NULL);
    _Exit(result);
}
