// A portable Main has no UIKit event loop. Own one window and keep UIKit on
// the process main thread. SDK projects use their own registrar and delegates.
#import <UIKit/UIKit.h>
#include <stdio.h>
#include <unistd.h>

extern int __managed__Main(int argc, char **argv);
static int managedArgc;
static char **managedArgv;

@interface WindConsole : UIViewController
@property(nonatomic, strong) UITextView *terminal;
@end

@implementation WindConsole
- (void)loadView
{
    self.terminal = [[UITextView alloc] initWithFrame:CGRectZero];
    self.terminal.editable = NO;
    self.terminal.alwaysBounceVertical = YES;
    self.terminal.textContainerInset = UIEdgeInsetsMake(16, 12, 16, 12);
    self.terminal.font = [UIFont fontWithName:@"Menlo-Regular" size:14];
    self.view = self.terminal;
    self.title = [[NSBundle mainBundle] objectForInfoDictionaryKey:@"CFBundleDisplayName"]
        ?: [[NSBundle mainBundle] objectForInfoDictionaryKey:@"CFBundleName"];
    if (@available(iOS 13.0, *)) {
        self.terminal.textColor = UIColor.labelColor;
        self.terminal.backgroundColor = UIColor.systemBackgroundColor;
    }
}

- (void)appendText:(NSString *)text
{
    UITextView *view = self.terminal;
    NSMutableString *buffer = [view.text mutableCopy];
    [buffer appendString:text];
    if (buffer.length > 65536) {
        // Keep the display bounded. The original console still sees every byte.
        NSRange cut = [buffer rangeOfComposedCharacterSequencesForRange:NSMakeRange(0, buffer.length - 65536)];
        [buffer deleteCharactersInRange:cut];
    }
    view.text = buffer;
    if (view.text.length)
        [view scrollRangeToVisible:NSMakeRange(view.text.length - 1, 1)];
}

- (void)start
{
    int descriptors[2];
    int original = dup(STDOUT_FILENO);
    if (pipe(descriptors) == 0) {
        int reader = descriptors[0];
        dup2(descriptors[1], STDOUT_FILENO);
        dup2(descriptors[1], STDERR_FILENO);
        close(descriptors[1]);
        setvbuf(stdout, NULL, _IONBF, 0);
        dispatch_async(dispatch_get_global_queue(DISPATCH_QUEUE_PRIORITY_DEFAULT, 0), ^{
            NSMutableData *pending = [NSMutableData data];
            unsigned char bytes[4096];
            for (;;) {
                ssize_t count = read(reader, bytes, sizeof(bytes));
                if (count < 0 && errno == EINTR) continue;
                if (count <= 0) break;
                @autoreleasepool {
                    if (original >= 0) {
                        ssize_t sent = 0;
                        while (sent < count) {
                            ssize_t n = write(original, bytes + sent, (size_t)(count - sent));
                            if (n < 0 && errno == EINTR) continue;
                            if (n <= 0) break;
                            sent += n;
                        }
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
                        dispatch_async(dispatch_get_main_queue(), ^{ [self appendText:text]; });
                    }
                }
            }
            close(reader);
            if (original >= 0) close(original);
        });
    } else if (original >= 0) close(original);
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
