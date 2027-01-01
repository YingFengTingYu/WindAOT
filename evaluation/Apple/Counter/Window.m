#import <AppKit/AppKit.h>

typedef int (*NextValue)(void);

@interface CounterController : NSObject <NSApplicationDelegate>
@property(nonatomic) NextValue next;
@property(nonatomic) BOOL verify;
@property(nonatomic) int result;
@end

@implementation CounterController {
    NSWindow *window;
    NSButton *button;
}

- (void)applicationDidFinishLaunching:(NSNotification *)notification {
    window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, 320, 140)
        styleMask:NSWindowStyleMaskTitled | NSWindowStyleMaskClosable
        backing:NSBackingStoreBuffered defer:NO];
    window.releasedWhenClosed = NO;
    window.title = @"WindAOT";
    button = [NSButton buttonWithTitle:@"Count 0" target:self action:@selector(increment:)];
    button.frame = NSMakeRect(60, 50, 200, 40);
    [window.contentView addSubview:button];
    [window center];
    [window makeKeyAndOrderFront:nil];
    if (self.verify) [self performSelector:@selector(checkButton) withObject:nil afterDelay:0.2];
}

- (void)increment:(NSButton *)sender {
    sender.title = [NSString stringWithFormat:@"Count %d", self.next()];
}

- (void)checkButton {
    [button performClick:nil];
    [button performClick:nil];
    self.result = window.isVisible && [button.title isEqualToString:@"Count 2"] ? 0 : 1;
    [NSApp stop:nil];
    // A timer can fire between events. Wake the loop so run returns.
    [NSApp postEvent:[NSEvent otherEventWithType:NSEventTypeApplicationDefined
        location:NSZeroPoint modifierFlags:0 timestamp:0 windowNumber:0 context:nil
        subtype:0 data1:0 data2:0] atStart:YES];
}

- (BOOL)applicationShouldTerminateAfterLastWindowClosed:(NSApplication *)sender { return YES; }

#if !__has_feature(objc_arc)
- (void)dealloc {
    [window release];
    [super dealloc];
}
#endif
@end

int RunCounter(NextValue next, int verify) {
    NSApplication *app = [NSApplication sharedApplication];
    [app setActivationPolicy:NSApplicationActivationPolicyRegular];
    CounterController *controller = [CounterController new];
    controller.next = next;
    controller.verify = verify != 0;
    app.delegate = controller;
    [app run];
    app.delegate = nil;
    int result = controller.result;
#if !__has_feature(objc_arc)
    [controller release];
#endif
    return result;
}
