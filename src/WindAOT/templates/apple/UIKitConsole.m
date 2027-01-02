// A portable Main has no UIKit event loop. Own one window and keep UIKit on
// the process main thread. SDK projects use their own registrar and delegates.
#import <UIKit/UIKit.h>
#include <errno.h>
#include <stdio.h>
#include <unistd.h>

// visionOS and Catalyst always create windows from a UIWindowScene. Use
// the real tvOS SDK version, not the iOS compatibility macros it defines.
#if TARGET_OS_VISION || TARGET_OS_XR || TARGET_OS_MACCATALYST
#define WIND_SCENE_ONLY 1
#elif TARGET_OS_TV
#define WIND_SCENE_ONLY (__TV_OS_VERSION_MIN_REQUIRED >= 130000)
#else
#define WIND_SCENE_ONLY (__IPHONE_OS_VERSION_MIN_REQUIRED >= 130000)
#endif
#define WIND_HAS_SCENES (WIND_SCENE_ONLY || (TARGET_OS_TV ? __TV_OS_VERSION_MAX_ALLOWED : __IPHONE_OS_VERSION_MAX_ALLOWED) >= 130000)

extern int __managed__Main(int argc, char **argv);
static int managedArgc;
static char **managedArgv;

@interface WindConsole : UIViewController {
    NSMutableString *output;
    BOOL refreshScheduled;
}
@end

@implementation WindConsole
- (void)loadView
{
    UITextView *terminal = [[UITextView alloc] initWithFrame:CGRectZero];
#if !TARGET_OS_TV
    terminal.editable = NO;
#endif
    terminal.alwaysBounceVertical = YES;
#if __IPHONE_OS_VERSION_MIN_REQUIRED >= 70000
    terminal.textContainerInset = UIEdgeInsetsMake(16, 12, 16, 12);
#endif
    terminal.font = [UIFont fontWithName:@"Menlo-Regular" size:14];
    self.title = [[NSBundle mainBundle] objectForInfoDictionaryKey:@"CFBundleDisplayName"]
        ?: [[NSBundle mainBundle] objectForInfoDictionaryKey:@"CFBundleName"];
#if WIND_HAS_SCENES
    if (@available(iOS 13.0, tvOS 13.0, *)) {
        terminal.textColor = UIColor.labelColor;
#if TARGET_OS_TV
        terminal.backgroundColor = UIColor.clearColor;
#else
        terminal.backgroundColor = UIColor.systemBackgroundColor;
#endif
    }
#endif
    self.view = terminal;
#if !__has_feature(objc_arc)
    [terminal release];
#endif
}

// Readers can outpace the layout engine. Keep one bounded buffer and
// schedule at most one outstanding refresh on the main thread.
- (void)appendText:(NSString *)text
{
    @synchronized (self) {
        [output appendString:text];
        if (output.length > 65536) {
            NSRange cut = [output rangeOfComposedCharacterSequencesForRange:NSMakeRange(0, output.length - 65536)];
            [output deleteCharactersInRange:cut];
        }
        if (refreshScheduled) return;
        refreshScheduled = YES;
    }
    [self performSelectorOnMainThread:@selector(refresh:) withObject:nil waitUntilDone:NO];
}

- (void)refresh:(id)unused
{
    NSString *snapshot;
    @synchronized (self) {
        snapshot = [NSString stringWithString:output];
        refreshScheduled = NO;
    }
    UITextView *terminal = (UITextView *)self.view;
    terminal.text = snapshot;
    if (snapshot.length)
        [terminal scrollRangeToVisible:NSMakeRange(snapshot.length - 1, 1)];
}

// Tee each stream separately. The original descriptors receive the original
// bytes even when the input contains incomplete UTF-8 or the display rolls.
- (void)capture:(FILE *)stream
{
    int fd = fileno(stream);
    int original = dup(fd);
    if (original < 0) return;
    int descriptors[2];
    if (pipe(descriptors) != 0) {
        close(original);
        return;
    }
    int reader = descriptors[0];
    fflush(stream);
    if (dup2(descriptors[1], fd) < 0) {
        close(original);
        close(reader);
        close(descriptors[1]);
        return;
    }
    close(descriptors[1]);
    setvbuf(stream, NULL, _IONBF, 0);
    // Use dedicated threads for blocking reads. These selectors also
    // work on pre-GCD systems and do not consume global queue workers.
    NSArray *handles = [NSArray arrayWithObjects:[NSNumber numberWithInt:reader],
                        [NSNumber numberWithInt:original], nil];
    [NSThread detachNewThreadSelector:@selector(readStream:) toTarget:self withObject:handles];
}

- (void)readStream:(NSArray *)handles
{
    @autoreleasepool {
        int reader = [[handles objectAtIndex:0] intValue];
        int original = [[handles objectAtIndex:1] intValue];
        NSMutableData *pending = [NSMutableData data];
        unsigned char bytes[4096];
        for (;;) {
            ssize_t count = read(reader, bytes, sizeof(bytes));
            if (count < 0 && errno == EINTR) continue;
            if (count <= 0) break;
            @autoreleasepool {
                ssize_t sent = 0;
                while (sent < count) {
                    ssize_t n = write(original, bytes + sent, (size_t)(count - sent));
                    if (n < 0 && errno == EINTR) continue;
                    if (n <= 0) break;
                    sent += n;
                }
                [pending appendBytes:bytes length:(NSUInteger)count];
                // A UTF-8 character may straddle reads. Preserve its suffix.
                NSUInteger end = pending.length;
                NSString *text = nil;
                while (end > 0 && pending.length - end <= 3) {
                    text = [[NSString alloc] initWithBytes:pending.bytes length:end encoding:NSUTF8StringEncoding];
                    if (text) break;
                    --end;
                }
                if (!text && pending.length > 3) {
                    text = [[NSString alloc] initWithData:pending encoding:NSISOLatin1StringEncoding];
                    end = pending.length;
                }
                if (text) {
                    [pending replaceBytesInRange:NSMakeRange(0, end) withBytes:NULL length:0];
                    [self appendText:text];
#if !__has_feature(objc_arc)
                    [text release];
#endif
                }
            }
        }
        close(reader);
        close(original);
    }
}

- (void)showResult:(NSNumber *)code
{
#if TARGET_OS_TV
    self.title = [NSString stringWithFormat:@"%@ · Exit code %d", self.title, code.intValue];
#else
    self.navigationItem.prompt = [NSString stringWithFormat:@"Exit code %d", code.intValue];
#endif
}

- (void)runManaged:(id)unused
{
    @autoreleasepool {
        int code = __managed__Main(managedArgc, managedArgv);
        fflush(NULL);
        fprintf(stderr, "\n[WindAOT] Main returned %d\n", code);
        [self performSelectorOnMainThread:@selector(showResult:)
              withObject:[NSNumber numberWithInt:code] waitUntilDone:NO];
    }
}

- (void)start
{
    output = [NSMutableString new];
    [self capture:stdout];
    [self capture:stderr];
    [NSThread detachNewThreadSelector:@selector(runManaged:) toTarget:self withObject:nil];
}

#if !__has_feature(objc_arc)
- (void)dealloc
{
    [output release];
    [super dealloc];
}
#endif
@end

static void showConsole(UIWindow *window)
{
    // Both delegate callbacks execute on the UIKit main thread.
    static UINavigationController *host;
    if (!host) {
        WindConsole *console = [WindConsole new];
        host = [[UINavigationController alloc] initWithRootViewController:console];
        [console start];
#if !__has_feature(objc_arc)
        [console release];
#endif
    }
#if __IPHONE_OS_VERSION_MIN_REQUIRED >= 40000
    window.rootViewController = host;
#else
    host.view.frame = window.bounds;
    [window addSubview:host.view];
#endif
    [window makeKeyAndVisible];
}

#if WIND_HAS_SCENES
API_AVAILABLE(ios(13.0), tvos(13.0))
@interface WindConsoleScene : UIResponder <UIWindowSceneDelegate>
@property(nonatomic, strong) UIWindow *window;
@end

@implementation WindConsoleScene
- (void)scene:(UIScene *)scene willConnectToSession:(UISceneSession *)session
      options:(UISceneConnectionOptions *)options
{
    if (![scene isKindOfClass:[UIWindowScene class]]) return;
    self.window = [[UIWindow alloc] initWithWindowScene:(UIWindowScene *)scene];
    showConsole(self.window);
}
@end
#endif

@interface WindConsoleDelegate : UIResponder <UIApplicationDelegate>
@property(nonatomic, strong) UIWindow *window;
@end

@implementation WindConsoleDelegate
#if !WIND_SCENE_ONLY
- (void)installConsole
{
    UIWindow *window = [[UIWindow alloc] initWithFrame:[UIScreen mainScreen].bounds];
    self.window = window;
    showConsole(window);
#if !__has_feature(objc_arc)
    [window release];
#endif
}

#if __IPHONE_OS_VERSION_MIN_REQUIRED < 30000
- (void)applicationDidFinishLaunching:(UIApplication *)application
{
    [self installConsole];
}
#endif

- (BOOL)application:(UIApplication *)application didFinishLaunchingWithOptions:(NSDictionary *)options
{
#if WIND_HAS_SCENES
    if (@available(iOS 13.0, tvOS 13.0, *)) return YES;
#endif
    [self installConsole];
    return YES;
}
#endif
@end

int main(int argc, char **argv)
{
    managedArgc = argc;
    managedArgv = argv;
    @autoreleasepool {
        return UIApplicationMain(argc, argv, nil, NSStringFromClass(WindConsoleDelegate.class));
    }
}
