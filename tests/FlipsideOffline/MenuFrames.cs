using System.Diagnostics;
using System.Reflection;
using Flipside.Client;
using Flipside.Game;
using WindEngine;
using WindEngine.App;
using WindEngine.App.Storage;
using WindEngine.Graphics.Rendering;
using WindEngine.Input;
using WindEngine.UI.Core;
using WindEngine.UI.Geometry;

// The supplied PlayerChecks deliberately exercises the real-time path. Its menu
// background can hold an old frame when the producer is busy. Here we only wait
// for a completed pose before ticking. No renderer or simulation state is edited.
internal static class MenuFrames
{
    private static object Field(object owner, string name) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    internal static void Run(string output)
    {
        Capture(output, 550, 400, "zh-CN");
        Capture(output, 960, 540, "en");
    }

    // Independent of LayoutChecks.Run. Capture both the exact pixel that its
    // assertion samples and the entire image. Leave the original assertion intact.
    internal static void Editor(string output)
    {
        Capture(output, 550, 400, "en", true);
        Capture(output, 960, 540, "zh-CN", true);
        Capture(output, 1008, 432, "en", true);
        Capture(output, 841, 587, "zh-CN", true, new UiThickness(21, 47, 83, 28));
        Capture(output, 405, 899, "en", true, new UiThickness(15, 61, 35, 24));
        Capture(output, 390, 844, "zh-CN", true, new UiThickness(11, 52, 31, 37));
    }

    private static void Capture(string output, int width, int height, string language, bool editor = false, UiThickness insets = default)
    {
        var folder = Path.Combine(output, $"{width}x{height}");
        Directory.CreateDirectory(folder);
        var driver = TestGraphics.Create(new TestDisplay(width, height));
        var input = new TestInput();
        var storage = GameStorage.InDirectory(Path.Combine(folder, "profile"));
        using var app = new FlipsideApp(new AppHostServices(driver, input, new UserDataRegistry(storage.UserData), _ => { })
        {
            SystemLanguageProvider = () => language,
            Storage = storage
        });
        app.Resize(width, height, FlipsideApp.Width, FlipsideApp.Height, insets);
        app.Initialize();
        var demo = Field(app, "titleDemo");
        var gate = Field(demo, "gate");
        var poses = (Queue<TitleRaceFrame>)Field(demo, "pending");
        var step = TimeSpan.FromMilliseconds(40);
        int ticks = 0;

        void Tick()
        {
            var timer = Stopwatch.StartNew();
            while (true)
            {
                lock (gate)
                    if (poses.Count > 0) break;
                if (timer.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("No title pose arrived.");
                Thread.Sleep(1);
            }
            app.Tick(step);
            ++ticks;
        }

        double scale = Math.Min(width / 550d, height / 400d);
        int offsetX = width * 400 > height * 550 ? (int)((width - 550 * scale) / 2) : 0;
        int offsetY = height * 550 > width * 400 ? (int)((height - 400 * scale) / 2) : 0;
        InputPoint Physical(float x, float y) => new((float)(offsetX + x * scale), (float)(offsetY + y * scale));

        void Click(string? action, string screen, bool save = true)
        {
            float x = 275, y = 200;
            if (action != null)
            {
                var center = LayoutChecks.FindMenuNode(app, action).Bounds.Center;
                x = center.X;
                y = center.Y;
            }
            var at = Physical(x, y);
            input.Enqueue(InputEvent.Mouse(new(at, InputButtonState.Pressed, InputButtonState.Released, 0)));
            input.Enqueue(InputEvent.Mouse(new(at, InputButtonState.Released, InputButtonState.Released, 0)));
            for (int i = 0; i < 26; ++i) Tick();
            string actual = (string)Field(app, "screen");
            if (screen != actual || !ReferenceEquals(demo, Field(app, "titleDemo")))
                throw new InvalidOperationException($"Expected {screen} at tick {ticks}, found {actual}.");
            if (!save) return;
            var frame = (TitleRaceFrame)Field(demo, "current");
            Console.WriteLine($"{width} {screen} tick={ticks} camera={frame.TargetX},{frame.TargetY}");
            var rgba = new byte[width * height * 4];
            driver.CopyFrameRgba(rgba);
            using var stream = File.Create(Path.Combine(folder, screen + ".rgba"));
            stream.Write(rgba, 0, rgba.Length);
        }

        Tick();
        Click(null, "title", !editor);
        if (editor)
        {
            Click("settings", "settings");
            Click("touch-layout", "touch-layout");
            var button = LayoutChecks.FindMenuNode(app, "touch-preview").Bounds;
            var sample = Physical(button.Left + 5, button.Top + 5);
            int x = (int)sample.X, y = (int)sample.Y;
            uint pixel = (uint)driver.ReadFrame()[y * width + x];
            Console.WriteLine($"{width}x{height} touch-preview ({x},{y}) 0x{pixel:X8}");
            return;
        }
        Click("help", "help");
        Click("back", "title", false);
        Click("credits", "credits");
        Click("back", "title", false);
        Click("scores", "scores");
        Click("back", "title", false);
        Click("play", "mode");
        Click("double", "double");
    }
}
