if (Environment.GetEnvironmentVariable("PROBE_HEADLESS") == "1")
{
    HttpApp.Request().GetAwaiter().GetResult();
    Console.WriteLine($"PASS HTTP headless native={HttpApp.Native}");
    return;
}
UIApplication.Main(args, null, typeof(HttpApp));

[Register("HttpApp")]
sealed class HttpApp : UIApplicationDelegate
{
    public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession session,
        UISceneConnectionOptions options) => new UISceneConfiguration("HTTP", session.Role);

    public static bool Native => AppContext.TryGetSwitch("System.Net.Http.UseNativeHttpHandler", out bool native)
        ? native : throw new InvalidOperationException("Missing HTTP handler switch");

    public static async Task<string> Request()
    {
        if (!AppContext.TryGetSwitch("Probe.RuntimeOnly", out bool runtimeOnly) || !runtimeOnly)
            throw new InvalidOperationException("Missing runtime-only setting");
        if (!int.TryParse(Environment.GetEnvironmentVariable("PROBE_PORT"), out int port))
            throw new InvalidOperationException("Missing probe port");
        // Keep the workload's handler selection. No UI work in this helper.
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        string text = await client.GetStringAsync($"http://127.0.0.1:{port}/probe").ConfigureAwait(false);
        if (text != "Apple HTTP · 雪") throw new InvalidDataException(text);
        return text;
    }
}

[Register("HttpScene")]
sealed class HttpScene : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions options)
    {
        if (scene is not UIWindowScene windowScene) return;
        Window = new UIWindow(windowScene);
        var label = new UILabel(Window.Bounds) { Text = "Connecting…", TextAlignment = UITextAlignment.Center };
        Window.RootViewController = new UIViewController { View = label };
        Window.MakeKeyAndVisible();
        Fetch(label);
    }

    // macios installs the UIKit synchronization context during startup. Let
    // UIApplication run the main loop while the request is pending.
    static async void Fetch(UILabel label)
    {
        try
        {
            var caller = Thread.CurrentThread;
            string text = await HttpApp.Request();
            if (!NSThread.IsMain || caller != Thread.CurrentThread)
                throw new InvalidOperationException("HTTP continuation left the UI thread");
            label.Text = text;
            Console.WriteLine($"PASS HTTP native={HttpApp.Native}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            throw;
        }
    }
}
