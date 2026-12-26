using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static partial class FlipsideAcceptance
{
    // Address only a WindEngine window belonging to our own short-lived child.
    // No foreground activation, cursor movement or global keyboard injection.
    private delegate bool Visit(nint window, nint ignored);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit callback, nint ignored);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool Post(nint window, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint milliseconds, out nuint result);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")] private static extern uint Scan(uint key, uint type);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int X, Y, W, H; }
    private static nint FindGameWindow(Process child)
    {
        nint found = 0;
        EnumWindows((w, _) => {
            if (GetWindowThreadProcessId(w, out uint id) == 0 || id != child.Id) return true;
            var name = new StringBuilder(256);
            if (GetClassName(w, name, name.Capacity) == 0 || !name.ToString().StartsWith("WindEngine_", StringComparison.Ordinal)) return true;
            found = w;
            return false;
        }, 0);
        return found;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    private sealed record ViewSize(string Stage, int Width, int Height, int? ResizeCalls, int? Draws);
    private sealed record PlayRun(string Player, long Milliseconds, string Preferences, int Version, int Flags, long? Draws,
        long? RaceFrames, long? Panes, long? LocalTicks, long? Starts, long? Screens, long? KeyDowns, long? MouseButtons,
        string[] Modules, ViewSize[]? Views);
    private sealed record PlayResult(string Backend, PlayRun[] Runs);

    private static PlayResult TestPlay(string work, string host, string dll, string exe, string backend, bool resize)
    {
        string root = Directory.CreateDirectory(Path.Combine(work, "userdata", $"交叉存档 {backend} {Guid.NewGuid():N}")).FullName;
        string left = Path.Combine(root, "first managed");
        string right = Path.Combine(root, "first native");

        PlayRun RunPlay(bool native, string data, bool resume)
        {
            Directory.CreateDirectory(data);
            string settings = Path.Combine(data, "userdata", "flipside.bin");
            string player = native ? "native" : "managed";
            string tag = $"{(resize ? "resize" : "play")}-{backend}-{player}-{(resume ? "read" : "new")}";
            var views = new List<ViewSize>();
            string log = Path.Combine(work, "logs", tag);
            if (File.Exists(settings) != resume) throw new InvalidDataException($"{tag} unexpected initial save state.");
            using var child = new Process();
            var start = child.StartInfo;
            start.FileName = native ? exe : host;
            start.WorkingDirectory = Path.GetDirectoryName(exe)!;
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.WindowStyle = ProcessWindowStyle.Hidden;
            start.RedirectStandardError = start.RedirectStandardOutput = true;
            const string Draw = "FlipsideApp::OnDraw", Update = "FlipsideApp::OnUpdate";
            const string Screen = "FlipsideApp::ShowScreen", Title = "FlipsideApp::OpenTitle";
            const string Controls = "FlipsideApp::ReadLocalControls", Race = "FlipsideApp::StartRace";
            const string Resize = "WindEngine.App.Application::Resize";
            string[] watched = [Draw, Update, Screen, Title, Controls, Race];
            if (resize) watched = [.. watched, Resize];
            LiveProfile? live = null;
            start.Environment.Remove("WINDAOT_WATCH");
            if (native)
            {
                start.Environment["WINDAOT_PROFILE"] = "1";
                var observer = new LiveProfile(Path.Combine(work, "generated", "windaot.json"),
                    watched);
                if (resize && !observer.Supported)
                    throw new InvalidDataException("Window resizing requires a build with live profiling.");
                if (observer.Supported)
                {
                    live = observer;
                    live.Enable(start);
                }
            }
            else start.ArgumentList.Add(dll);
            foreach (string arg in new[] { "--backend=" + backend, "--frames", "6000", "--data-root", data })
                start.ArgumentList.Add(arg);
            var timer = Stopwatch.StartNew();
            if (!child.Start()) throw new InvalidOperationException("Failed to start Flipside.");
            var errors = live?.ReadAsync(child.StandardError) ?? child.StandardError.ReadToEndAsync();
            var output = child.StandardOutput.ReadToEndAsync();
            string[] modules;
            try
            {
                nint window = 0;
                void Wait(int ms)
                {
                    if (child.WaitForExit(ms)) throw new Exception($"{tag} exited early at {timer.Elapsed} with {child.ExitCode}.");
                }
                while ((window = FindGameWindow(child)) == 0 && timer.Elapsed.TotalSeconds < 30) Wait(100);
                if (window == 0) throw new TimeoutException($"{tag} WindEngine window not found.");
                void Send(uint kind, int flag, int value)
                {
                    if (child.HasExited || GetWindowThreadProcessId(window, out uint pid) == 0 || pid != child.Id ||
                        !Post(window, kind, flag, value))
                        throw new InvalidOperationException($"{tag} lost the Flipside window.");
                }
                // A created HWND can still be blocked in OnInitialize. WM_NULL
                // is a synchronous barrier on the game's own window thread.
                void Pump()
                {
                    if (child.HasExited || GetWindowThreadProcessId(window, out uint pid) == 0 || pid != child.Id ||
                        SendMessageTimeout(window, 0, 0, 0, 0x21 /* BLOCK | ERRORONEXIT */, 60_000, out _) == 0)
                        throw new TimeoutException($"{tag} stopped processing window messages.");
                }
                void Key(int key, bool down)
                {
                    int scan = (int)Scan((uint)key, 0);
                    int bits = 1 | (scan << 16) | (key is 0x26 or 0x27 ? 1 << 24 : 0);
                    Send(down ? 0x100u : 0x101u, key, down ? bits : bits | unchecked((int)0xc0000000));
                }
                void Press(int key)
                {
                    Pump();
                    Key(key, true);
                    Wait(120);
                    Key(key, false);
                    Wait(180);
                }
                void Click(int x, int y)
                {
                    if (!GetClientRect(window, out var rect) || rect.W <= 0 || rect.H <= 0 ||
                        Math.Abs(rect.W * 400.0 / rect.H - 550) > 4)
                        throw new InvalidOperationException($"{tag} expected a 550:400 game viewport.");
                    // Use the same reference positions as the original PlayerChecks.
                    int point = (int)Math.Round(x * rect.W / 550.0) | ((int)Math.Round(y * rect.H / 400.0) << 16);
                    Send(0x200, 0, point);
                    Wait(150);
                    Send(0x201, 1, point);
                    Wait(110);
                    Send(0x202, 0, point);
                    Wait(80);
                    Pump();
                }
                int Count(string name) => live?.Count(name) ?? 0;
                void Until(string name, int target, int fallbackMs)
                {
                    if (live == null) { if (fallbackMs != 0) Wait(fallbackMs); return; }
                    var limit = timer.ElapsedMilliseconds + 60_000;
                    while (Count(name) < target)
                    {
                        Wait(40);
                        if (timer.ElapsedMilliseconds >= limit)
                            throw new TimeoutException($"{tag} waiting for {name} {target}, got {Count(name)}. " +
                                $"Draws={Count(Draw)}, updates={Count(Update)}, screens={Count(Screen)}, starts={Count(Race)}.");
                    }
                }
                void ChangeViewport(string stage, int width, int height)
                {
                    Pump();
                    if (child.HasExited || GetWindowThreadProcessId(window, out uint pid) == 0 || pid != child.Id)
                        throw new InvalidOperationException($"{tag} lost the Flipside window during {stage}.");
                    int before = Count(Resize);
                    nint savedDpi = SetThreadDpiAwarenessContext(-4); // Per-monitor v2 for physical client sizes.
                    try
                    {
                        if (!GetWindowRect(window, out var outer) || !GetClientRect(window, out var inner))
                            throw new InvalidOperationException($"{tag} cannot read window size.");
                        // Defer work to the owner thread. Keep position, z-order and focus unchanged.
                        const uint flags = 0x4000 | 0x0200 | 0x0010 | 0x0004 | 0x0002;
                        int w = width + (outer.W - outer.X) - inner.W;
                        int h = height + (outer.H - outer.Y) - inner.H;
                        if (!SetWindowPos(window, 0, 0, 0, w, h, flags))
                            throw new InvalidOperationException($"{tag} failed to request {width}x{height}.");
                        long deadline = timer.ElapsedMilliseconds + 15_000;
                        do
                        {
                            Wait(50);
                            if (!GetClientRect(window, out inner)) throw new InvalidOperationException($"{tag} lost the client area.");
                            if (inner.W == width && inner.H == height) break;
                            if (timer.ElapsedMilliseconds > deadline)
                                throw new TimeoutException($"{tag} expected {width}x{height}, observed {inner.W}x{inner.H}.");
                        } while (true);
                        Pump();
                        Until(Resize, before + 1, 0);
                        int previousDraw = Count(Draw);
                        Until(Draw, previousDraw + 12, 1200);
                        if (!GetClientRect(window, out inner) || inner.W != width || inner.H != height)
                            throw new InvalidDataException($"{tag} client size changed after {stage}.");
                        views.Add(new(stage, inner.W, inner.H, native ? Count(Resize) - before : null,
                            native ? Count(Draw) - previousDraw : null));
                        Console.WriteLine($"PASS {tag} {stage} {inner.W}x{inner.H}");
                    }
                    finally
                    {
                        if (savedDpi != 0) SetThreadDpiAwarenessContext(savedDpi);
                    }
                }
                void NextMenu(int x, int y)
                {
                    int before = Count(Screen);
                    Click(x, y);
                    Until(Screen, before + 1, 0);
                    // The screen changes halfway through the 23-update fade.
                    Until(Update, Count(Update) + 16, 2200);
                }
                Wait(1000);
                Pump();
                Until(Draw, 8, 1900);
                Press(0x20); // skip intro
                Pump();
                Until(Title, 1, 0);
                Until(Update, Count(Update) + 15, 1750);
                NextMenu(275, 235); // play
                NextMenu(390, 213); // two players
                int selection = Count(Screen);
                Click(103, 160); // track 1
                Until(Race, 1, 0);
                Until(Screen, selection + 1, 0);
                // Input can be polled several times per simulation tick. Wait
                // for the transition out of the asynchronous loader to finish.
                Until(Controls, 1, 0);
                Until(Update, Count(Update) + 32, 4500);
                Press(0x75); // F6 changes smoothing and persists preferences
                int expected = resume ? 7 : 3;
                // v2 stores 15 records and one unlocked track. v3 stores
                // all 16 records and reports all tracks unlocked.
                bool Expected(byte[] bytes) =>
                    (bytes is [2, 1, _, ..] && bytes.Length == 63 ||
                     bytes is [3, 16, _, ..] && bytes.Length == 67) &&
                    bytes[2] == expected && !bytes.Skip(3).Any(x => x != 0);
                for (int i = 0; i < 30; i++)
                {
                    Wait(200);
                    if (File.Exists(settings) && Expected(File.ReadAllBytes(settings))) break;
                }
                byte[] saved = File.Exists(settings) ? File.ReadAllBytes(settings) : [];
                if (!Expected(saved))
                    throw new InvalidDataException($"{tag} bad preferences after F6. Expected flags {expected}, got {Convert.ToHexString(saved)}.");
                if ((native || resize) && !resume)
                {
                    Key(0x27, true);
                    Key('A', true);
                    Until(Update, Count(Update) + 120, 4600);
                    Press('W');
                    Press(0x26);
                    Until(Update, Count(Update) + 30, 1100);
                    Key(0x27, false);
                    Key('A', false);
                    void TogglePause(int fallback)
                    {
                        int before = Count(Screen);
                        Press('P');
                        Until(Screen, before + 1, 0);
                        Until(Update, Count(Update) + 8, fallback);
                    }
                    if (resize) ChangeViewport("race", 800, 450);
                    TogglePause(650); // pause
                    if (resize) ChangeViewport("pause", 1050, 450);
                    TogglePause(850); // resume
                    if (resize) ChangeViewport("resume", 660, 480);
                    TogglePause(660);
                    int controls = Count(Controls);
                    Press('R'); // restart from pause
                    Until(Race, 2, 0);
                    Until(Controls, controls + 1, 0);
                    Until(Update, Count(Update) + 24, 3500);
                }
                modules = child.Modules.Cast<ProcessModule>().Select(m => m.ModuleName.ToLowerInvariant())
                    .Order(StringComparer.Ordinal).ToArray();
                string[] clr = ["mscoree.dll", "coreclr.dll", "clr.dll", "hostfxr.dll", "hostpolicy.dll", "clrjit.dll"];
                if (native ? modules.Intersect(clr).Any() : !modules.Contains("coreclr.dll"))
                    throw new InvalidOperationException($"{tag} unexpected CLR modules in process.");
                Send(0x10, 0, 0); // WM_CLOSE
                if (!child.WaitForExit(30_000)) throw new TimeoutException($"{tag} did not close.");
            }
            catch
            {
                // Let the child flush its profile on failed input/save assertions.
                // Only send WM_CLOSE to a window still owned by this process.
                if (!child.HasExited && FindGameWindow(child) is var owned && owned != 0 &&
                    GetWindowThreadProcessId(owned, out uint pid) != 0 && pid == child.Id && Post(owned, 0x10, 0, 0))
                    child.WaitForExit(10_000);
                throw;
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill();
                    child.WaitForExit(5000);
                }
                File.WriteAllText(log + ".profile.txt", errors.GetAwaiter().GetResult());
                File.WriteAllText(log + ".out", output.GetAwaiter().GetResult());
            }
            if (child.ExitCode != 0 || output.Result != "" || !native && errors.Result != "")
                throw new Exception($"{tag} failed with exit code {child.ExitCode}. See {log}.");
            string hash = FileHash(settings);
            byte[] preferences = File.ReadAllBytes(settings);
            int version = preferences[0], actual = preferences[2];
            long ms = timer.ElapsedMilliseconds;
            if (!native)
            {
                Console.WriteLine($"PASS {tag} preferences={actual}");
                return new(player, ms, hash, version, actual, null, null, null, null, null, null, null, null, modules, resize ? views.ToArray() : null);
            }
            var hits = ReadProfile(tag, errors.Result);
            long Hits(string part) => hits.Where(kv => kv.Key.Contains(part, StringComparison.Ordinal)).Sum(kv => kv.Value);
            long draws = Hits("FlipsideApp::OnDraw(");
            // The overload taking draw lists also renders the single-pane title demo.
            long race = Hits("RaceRenderer::Draw(WindEngine.Graphics.Drawing.DrawingContext,Flipside.Game.RaceSession,");
            long panes = Hits("RaceRenderer::DrawPane(");
            long title = Hits("RaceRenderer::DrawTitle(");
            long ticks = Hits("RaceSession::Tick(") - Hits("TitleDemo::Advance(");
            if (live != null)
            {
                foreach (var name in watched)
                    if (live.Count(name) != Hits(name + "("))
                        throw new InvalidDataException($"{tag} inconsistent live counter for {name}.");
            }
            long starts = Hits("FlipsideApp::StartRace(");
            long screens = Hits("FlipsideApp::ShowScreen(");
            long keys = Hits("Win32InputSource::OnKeyDown(");
            long mouse = Hits("Win32InputSource::OnMouseButton(");
            if (draws <= 0 || draws != Hits("WindowsHost::Present(") || draws != Hits("." + Drivers[backend] + "::Present(") ||
                race <= 0 || title <= 0 || panes != 2 * race + title || ticks < (resume ? 1 : 135) ||
                starts != (resume ? 1 : 2) || screens < (resume ? 5 : 9) || keys < (resume ? 2 : 10) || mouse < 6 ||
                Hits("FlipsideApp::ReadLocalControls(") == 0 || Hits("FlipsideApp::SavePreferences(") != 1 ||
                Hits("FlipsideApp::OnInitialize(") != 1 || Hits("FlipsideApp::OnDispose(") != 1)
                throw new InvalidDataException($"{tag} unexpected gameplay counters. Draws={draws}, races={race}, panes={panes}, " +
                    $"titles={title}, ticks={ticks}, starts={starts}, screens={screens}, keys={keys}, mouse={mouse}. See {log}.profile.txt.");
            Console.WriteLine($"PASS {tag} split={race} ticks={ticks} starts={starts} preferences={actual}");
            return new(player, ms, hash, version, actual, draws, race, panes, ticks, starts, screens, keys, mouse, modules, resize ? views.ToArray() : null);
        }

        // Both implementations write a fresh profile. Each must then load the
        // other implementation's file and toggle the existing bit back on.
        var managed = RunPlay(false, left, false);
        var native = RunPlay(true, right, false);
        if (resize)
        {
            if (managed.Preferences != native.Preferences ||
                managed.Views is not { Length: 3 } || native.Views is not { Length: 3 } ||
                native.Views.Any(v => v.ResizeCalls is null or < 1 || v.Draws is null or < 12))
                throw new InvalidDataException($"{backend} invalid resize results.");
            return new(backend, [managed, native]);
        }
        var readManaged = RunPlay(true, left, true);
        var readNative = RunPlay(false, right, true);
        if (managed.Preferences != native.Preferences || readManaged.Preferences != readNative.Preferences ||
            managed.Preferences == readManaged.Preferences)
            throw new InvalidDataException($"{backend} preference files do not round trip.");
        return new(backend, [managed, native, readManaged, readNative]);
    }
}
