// A portable Main has no UIKit event loop. Own one window and keep UIKit on
// the process main thread. SDK projects use their own registrar and delegates.
#import <UIKit/UIKit.h>
#include <errno.h>
#include <stdio.h>
#include <unistd.h>

extern int __managed__Main(int argc, char **argv);
static int managedArgc;
static char **managedArgv;

@interface WindConsole : UIViewController {
    NSMutableString *output;
    BOOL refreshScheduled;
}
@property(nonatomic, strong) UITextView *terminal;
@end

@implementation WindConsole
- (void)loadView
{
    self.terminal = [[UITextView alloc] initWithFrame:CGRectZero];
    self.terminal.editable = NO;
    self.terminal.alwaysBounceVertical = YES;
#if __IPHONE_OS_VERSION_MAX_ALLOWED >= 70000
    if ([self.terminal respondsToSelector:@selector(setTextContainerInset:)])
        self.terminal.textContainerInset = UIEdgeInsetsMake(16, 12, 16, 12);
#endif
    self.terminal.font = [UIFont fontWithName:@"Menlo-Regular" size:14];
    self.view = self.terminal;
    self.title = [[NSBundle mainBundle] objectForInfoDictionaryKey:@"CFBundleDisplayName"]
        ?: [[NSBundle mainBundle] objectForInfoDictionaryKey:@"CFBundleName"];
#if __IPHONE_OS_VERSION_MAX_ALLOWED >= 130000
    if (@available(iOS 13.0, *)) {
        self.terminal.textColor = UIColor.labelColor;
        self.terminal.backgroundColor = UIColor.systemBackgroundColor;
    }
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
    dispatch_async(dispatch_get_main_queue(), ^{
        NSString *snapshot;
        @synchronized (self) {
            snapshot = [NSString stringWithString:output];
            refreshScheduled = NO;
        }
        self.terminal.text = snapshot;
        if (snapshot.length)
            [self.terminal scrollRangeToVisible:NSMakeRange(snapshot.length - 1, 1)];
    });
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
    dispatch_async(dispatch_get_global_queue(DISPATCH_QUEUE_PRIORITY_DEFAULT, 0), ^{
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
                }
            }
        }
        close(reader);
        close(original);
    });
}

- (void)start
{
    output = [NSMutableString new];
    [self capture:stdout];
    [self capture:stderr];
    dispatch_async(dispatch_get_global_queue(DISPATCH_QUEUE_PRIORITY_DEFAULT, 0), ^{
        @autoreleasepool {
            int code = __managed__Main(managedArgc, managedArgv);
            fflush(NULL);
            fprintf(stderr, "\n[WindAOT] Main returned %d\n", code);
            dispatch_async(dispatch_get_main_queue(), ^{
                self.navigationItem.prompt = [NSString stringWithFormat:@"Exit code %d", code];
            });
        }
    });
}
@end

static void showConsole(UIWindow *window)
{
    static UINavigationController *host;
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        WindConsole *console = [WindConsole new];
        host = [[UINavigationController alloc] initWithRootViewController:console];
        [console start];
    });
    window.rootViewController = host;
    [window makeKeyAndVisible];
}

#if __IPHONE_OS_VERSION_MAX_ALLOWED >= 130000
API_AVAILABLE(ios(13.0))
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
- (BOOL)application:(UIApplication *)application didFinishLaunchingWithOptions:(NSDictionary *)options
{
#if __IPHONE_OS_VERSION_MAX_ALLOWED >= 130000
    if (@available(iOS 13.0, *)) return YES;
#endif
    self.window = [[UIWindow alloc] initWithFrame:[UIScreen mainScreen].bounds];
    showConsole(self.window);
    return YES;
}
@end

int main(int argc, char **argv)
{
    managedArgc = argc;
    managedArgv = argv;
    @autoreleasepool {
        return UIApplicationMain(argc, argv, nil, NSStringFromClass(WindConsoleDelegate.class));
    }
}
