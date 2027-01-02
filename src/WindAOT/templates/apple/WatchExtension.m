// watchOS 2-8 loads application code from a WatchKit extension. WatchKit
// owns the main run loop. The extension is linked with NSExtensionMain.
#import <WatchKit/WatchKit.h>
#include <stdio.h>

extern int __managed__Main(int argc, char **argv);

@interface WindWatchController : WKInterfaceController
@property(nonatomic, weak) IBOutlet WKInterfaceLabel *result;
@end

@implementation WindWatchController
- (void)awakeWithContext:(id)context
{
    [super awakeWithContext:context];
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        NSThread *thread = [[NSThread alloc] initWithTarget:self selector:@selector(runMain) object:nil];
        thread.name = @"WindAOT.Main";
        thread.stackSize = 2 * 1024 * 1024;
        [thread start];
    });
}

- (void)runMain
{
    @autoreleasepool {
        char *args[] = { (char *)[NSBundle mainBundle].executablePath.fileSystemRepresentation, NULL };
        int result = __managed__Main(1, args);
        fflush(NULL);
        fprintf(stderr, "[WindAOT] Main returned %d\n", result);
        dispatch_async(dispatch_get_main_queue(), ^{
            [self.result setText:[NSString stringWithFormat:@"Exit code %d", result]];
        });
    }
}
@end
