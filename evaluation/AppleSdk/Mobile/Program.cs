using CoreGraphics;
using ObjCRuntime;

#if MACCATALYST || TVOS
var target = AppContext.GetData("WindAOT.Test.AppleTarget") as string;
var runtime = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
Console.WriteLine($"Apple SDK target {target} runtime {runtime}");
#endif

UIApplication.Main(args, null, typeof(PaletteDelegate));

[Register("PaletteDelegate")]
sealed class PaletteDelegate : UIApplicationDelegate
{
    public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession session,
        UISceneConnectionOptions options) => new UISceneConfiguration("Palette", session.Role);
}

[Register("PaletteScene")]
sealed class PaletteScene : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }
    private UILabel label = null!;
    private Palette palette = null!;

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions options)
    {
        if (scene is not UIWindowScene windowScene) return;
        Window = new UIWindow(windowScene);
        var controller = new UIViewController();
        var view = controller.View!;
        var size = Window.Bounds.Size;
        var placement = UIViewAutoresizing.FlexibleTopMargin | UIViewAutoresizing.FlexibleBottomMargin |
                        UIViewAutoresizing.FlexibleLeftMargin | UIViewAutoresizing.FlexibleRightMargin;
        label = new UILabel(new CGRect(size.Width / 2 - 140, size.Height / 2 - 65, 280, 54)) {
            TextAlignment = UITextAlignment.Center, Font = UIFont.BoldSystemFontOfSize(36),
            TextColor = UIColor.White, AutoresizingMask = placement
        };
        var button = new UIButton(UIButtonType.System) {
            Frame = new CGRect(size.Width / 2 - 80, size.Height / 2 + 16, 160, 44),
            BackgroundColor = UIColor.White, AutoresizingMask = placement
        };
        button.SetTitle("Next color", UIControlState.Normal);
        button.SetTitleColor(UIColor.Black, UIControlState.Normal);
#if TVOS
        const UIControlEvent select = UIControlEvent.PrimaryActionTriggered;
#else
        const UIControlEvent select = UIControlEvent.TouchUpInside;
#endif
        button.AddTarget(this, new Selector("advance:"), select);
        view.AddSubview(label);
        view.AddSubview(button);
        Window.RootViewController = controller;
        Window.MakeKeyAndVisible();
        palette = new Palette(this);
        button.SendActionForControlEvents(select);
    }

    [Export("advance:")]
    public void Advance(NSObject sender)
    {
        label.Text = palette.Advance();
        Window!.RootViewController!.View!.BackgroundColor = palette.Index switch
        {
            0 => UIColor.FromRGB(34, 98, 145),
            1 => UIColor.FromRGB(33, 109, 79),
            _ => UIColor.FromRGB(160, 82, 27)
        };
    }
}
