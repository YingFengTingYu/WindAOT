// Optional Windows x64 test observer. All managed dependencies below are
// part of the external runner. The guest remains an ARMv7 native XAP.
using System.Runtime.Versioning;
using Microsoft.Xna.Framework;
using WPR.Backend.FNA;
using WPR.Xna.Rhi;
using WPR.Wp8Native;

[assembly: SupportedOSPlatform("windows10.0.17763")]

internal static class ProbeHost
{
    private static void Log(string line) => Console.WriteLine(line);

    // Host redraws and guest Present calls have different clocks. Sample
    // the composited pixels separately from the runner's guest frame count.
    private sealed class Monitor : DrawableGameComponent
    {
        private readonly Wp8NativeGame runner;
        private Color[] pixels = Array.Empty<Color>();
        private readonly HashSet<uint> colors = new();

        internal Monitor(Wp8NativeGame game) : base(game) => runner = game;

        public override void Draw(GameTime time)
        {
            var gpu = runner.GraphicsDevice;
            var pp = gpu.PresentationParameters;
            int w = pp.BackBufferWidth, h = pp.BackBufferHeight;
            if (pixels.Length != checked(w * h))
                pixels = new Color[w * h];
            gpu.GetBackBufferData(pixels);
            colors.Clear();
            for (int y = 0; y < h; y += 8)
                for (int x = 0; x < w; x += 8)
                    colors.Add(pixels[y * w + x].PackedValue);
            var mid = pixels[h / 2 * w + w / 2];
            Log($"Readback {w}x{h} unique={colors.Count} center={mid.R}/{mid.G}/{mid.B}/{mid.A}");
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return 4;
        if (args.Length != 2 || !File.Exists(args[0])) return 3;
        try
        {
            string exe = Path.GetFullPath(args[0]);
            string sandbox = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(sandbox);
            XnaBackend.SetTitleLocation(() => Path.GetDirectoryName(exe)!);
            XnaBackend.SetLogInfo(Log);
            XnaBackend.SetLogWarn(Log);
            GraphicsDriverSelection.Apply("D3D11");
            XnaBackend.SetPlatform(new FnaPlatformBackend("D3D11"));
            XnaBackend.SetGraphics(new FnaGraphicsBackend());
            XnaBackend.SetInput(new FnaInputBackend());
            XnaBackend.SetStorage(new FnaStorageBackend());
            using var game = new Wp8NativeGame(exe, sandbox, Log);
            game.GuestFailed += f => Log($"Runner event after {f.FramesPresented} frames: {f.Reason}");
            using var timeout = new System.Threading.Timer(_ =>
            {
                Log("Time budget reached. Requesting normal exit.");
                game.Exit();
            }, null, 18000, Timeout.Infinite);
            game.Components.Add(new Monitor(game));
            game.Run();
            Log("Outcome " + game.Outcome);
            Log("Guest failure " + game.FailureReported);
            return game.FailureReported ? 2 : 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}
