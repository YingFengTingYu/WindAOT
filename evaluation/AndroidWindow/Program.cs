using System;
using WindAOT.Android;

internal sealed class Program
{
    private enum Step { Permissions, Tap, Edit, Home, Recreate, Exit }

    private const string Internet = "android.permission.INTERNET";
    private const string Camera = "android.permission.CAMERA";
    private const string Seed = "Wind\U0001F331";
    private const int Show = 4, Hide = 5, Enter = 66;
    private readonly char[] text = new char[AndroidWindow.MaxTextLength];
    private readonly char[] small = new char[1];
    private byte[] pixels = Array.Empty<byte>();
    private Step step;
    private WindowEvent last;
    private int token, generation, width, height, pointer = -1;
    private int lastGeneration, permissions, pending;
    private bool started, resumed, focused, painted, paused, stopped, restarting;
    private bool recreated, timeout, shortBuffer, staleGeneration, wrongGeometry;
    private bool shown, seeded, typed, submit;

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }

    private static int Main()
    {
        if (!OperatingSystem.IsAndroid()) return 70;
        var test = new Program();
        try
        {
            test.Run();
            Console.WriteLine("PASS AndroidWindow");
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine("FAIL AndroidWindow");
            Console.WriteLine(error.Message);
            Console.WriteLine("step, event, token, generation");
            Console.WriteLine((int)test.step);
            Console.WriteLine((int)test.last.Kind);
            Console.WriteLine(test.last.Token);
            Console.WriteLine(test.last.Generation);
            return 1;
        }
    }

    private void Run()
    {
        Console.WriteLine("AndroidWindow start");
        Require(AndroidWindow.Poll(out _, null, -2) == WindowResult.InvalidArgument, "negative timeout");
        Require(AndroidWindow.Poll(out _, null, 60001) == WindowResult.InvalidArgument, "excessive timeout");
        long start = Environment.TickCount64;
        while (Environment.TickCount64 - start < 600000)
        {
            var status = AndroidWindow.Poll(out last, shortBuffer ? text : small, 100);
            if (status == WindowResult.BufferTooSmall)
            {
                WindowEvent head = last;
                Require(head.TextLength > small.Length && head.TextLength <= text.Length, "required text length");
                status = AndroidWindow.Poll(out last, text, 0);
                Require(status == WindowResult.Event && last.Kind == head.Kind && last.Token == head.Token &&
                        last.Generation == head.Generation && last.TextLength == head.TextLength &&
                        last.A == head.A && last.B == head.B && last.C == head.C && last.D == head.D,
                        "short read lost event");
                shortBuffer = true;
                Console.WriteLine("short buffer retried");
            }
            if (status == WindowResult.Success)
            {
                if (!timeout) Console.WriteLine("poll timed out");
                timeout = true;
            }
            else
            {
                Require(status == WindowResult.Event, "event poll failed");
                if (Handle(last)) return;
            }
            if (started && resumed && focused && generation > 0) Advance();
        }
        throw new InvalidOperationException("ten minute deadline");
    }

    private bool Handle(WindowEvent e)
    {
        Require(e.Kind != WindowEventKind.Overflow, "event queue overflow");
        if (e.Kind == WindowEventKind.Created)
        {
            Require(e.Token > token, "activity token");
            if (recreated)
            {
                Require(e.A == 1, "saved activity state");
                Require(AndroidWindow.Send(token, WindowCommand.CheckPermission, 6, Internet) == WindowResult.Stale,
                        "retired activity accepted command");
                recreated = false;
                MoveTo(Step.Exit);
                Console.WriteLine("activity restored, old token rejected");
            }
            token = e.Token;
            generation = lastGeneration = pending = 0;
            started = resumed = focused = paused = stopped = restarting = painted = false;
            shown = seeded = typed = submit = false;
            return false;
        }
        Require(token > 0 && e.Token == token, "unexpected activity token");
        switch (e.Kind)
        {
            case WindowEventKind.Started:
                restarting = stopped;
                started = true;
                break;
            case WindowEventKind.Resumed:
                resumed = true;
                if (step == Step.Home && restarting && paused)
                {
                    MoveTo(Step.Recreate);
                    Console.WriteLine("background and restart observed");
                }
                paused = stopped = restarting = false;
                break;
            case WindowEventKind.Paused:
                paused = true;
                resumed = false;
                pointer = -1;
                break;
            case WindowEventKind.Stopped:
                started = false;
                stopped = true;
                break;
            case WindowEventKind.Destroyed:
                Require(e.A == 1, "activity closed before completion");
                started = resumed = focused = false;
                recreated = step == Step.Recreate;
                generation = pending = 0;
                break;
            case WindowEventKind.Focus:
                focused = e.A != 0;
                break;
            case WindowEventKind.SurfaceAvailable:
                Require(e.Generation > 0 && e.A > 0 && e.B > 0, "invalid surface");
                generation = e.Generation;
                width = e.A;
                height = e.B;
                painted = false;
                break;
            case WindowEventKind.SurfaceLost:
                generation = 0;
                pointer = -1;
                painted = false;
                break;
            case WindowEventKind.Touch:
                if (!painted || !resumed || (step != Step.Tap && step != Step.Exit)) break;
                if (e.A == 0 && e.B >= 0 && e.C >= 0 && e.C < width && e.D >= 0 && e.D < height)
                    pointer = e.B;
                if (e.A == 3) pointer = -1;
                if (e.A == 1 && pointer >= 0 && e.B == pointer)
                {
                    pointer = -1;
                    if (step == Step.Exit) return true;
                    MoveTo(Step.Edit);
                }
                break;
            case WindowEventKind.Key:
                if (step == Step.Edit && e.A == 0 && e.B == Enter) submit = true;
                break;
            case WindowEventKind.Text:
            case WindowEventKind.EditorAction:
                if (step != Step.Edit) break;
                string value = new string(text, 0, e.TextLength);
                if (e.Kind == WindowEventKind.Text && value == Seed && e.A == Seed.Length &&
                    e.B == Seed.Length && e.C == -1 && e.D == -1)
                    seeded = true;
                typed = value == Seed + "qa17";
                if (e.Kind == WindowEventKind.EditorAction && (e.A == 6 || e.B == Enter)) submit = true;
                break;
            case WindowEventKind.Permission:
                Require(step == Step.Permissions && pending == e.A && e.A == permissions + 1 &&
                        e.C == (int)(e.A == 2 ? WindowCommand.RequestPermission : WindowCommand.CheckPermission),
                        "permission request mismatch");
                Require(new string(shortBuffer ? text : small, 0, e.TextLength) == (e.A == 3 ? Camera : Internet),
                        "permission name");
                Require(e.B == (int)(e.A == 3 ? PermissionResult.NotDeclared : PermissionResult.Granted),
                        "unexpected permission result");
                pending = 0;
                permissions++;
                break;
            case WindowEventKind.CommandResult:
                Require(step == Step.Edit && e.A == pending && e.B == 0 &&
                        ((pending == Show && e.C == (int)WindowCommand.ShowIme) ||
                         (pending == Hide && e.C == (int)WindowCommand.HideIme)), "IME command rejected");
                if (pending == Show) shown = true;
                else MoveTo(Step.Home);
                pending = 0;
                break;
        }
        return false;
    }

    private void MoveTo(Step next)
    {
        step = next;
        painted = false;
    }

    private void Send(WindowCommand command, int request, string? value)
    {
        var result = AndroidWindow.Send(token, command, request, value);
        if (result == WindowResult.Busy || result == WindowResult.Stale) return;
        Require(result == WindowResult.Success, "command not posted");
        pending = request;
    }

    private void Advance()
    {
        if (pending != 0) return;
        if (step == Step.Permissions)
        {
            if (permissions != 3)
            {
                Send(permissions == 1 ? WindowCommand.RequestPermission : WindowCommand.CheckPermission,
                     permissions + 1, permissions == 2 ? Camera : Internet);
                return;
            }
            Require(shortBuffer, "no short-buffer result");
            if (!timeout) return;
            Console.WriteLine("INTERNET granted twice, CAMERA not declared");
            MoveTo(Step.Tap);
        }
        if (step == Step.Edit)
        {
            if (!shown)
            {
                Send(WindowCommand.ShowIme, Show, Seed);
                return;
            }
            if (!seeded) return;
            if (submit && typed)
            {
                Send(WindowCommand.HideIme, Hide, null);
                return;
            }
        }
        if (painted) return;
        switch (step)
        {
            case Step.Tap: Paint(0x1264C4, "blue tap"); break;
            case Step.Edit: Paint(0xE3761C, "orange type qa17 then Done"); break;
            case Step.Home: Paint(0x8533B8, "purple Home and resume"); break;
            case Step.Recreate: Paint(0x008C9B, "teal rotate"); break;
            case Step.Exit: Paint(0x198754, "green tap to finish"); break;
        }
    }

    private void Paint(int color, string message)
    {
        int stride = checked(width * 4 + 8);
        int size = checked(height * stride);
        if (pixels.Length != size) pixels = new byte[size];
        for (int i = 0; i < size; i += 4)
        {
            pixels[i] = (byte)(color >> 16);
            pixels[i + 1] = (byte)(color >> 8);
            pixels[i + 2] = (byte)color;
            pixels[i + 3] = 255;
        }
        var result = AndroidWindow.Present(token, generation, pixels, width, height, stride);
        if (result is WindowResult.Stale or WindowResult.SurfaceUnavailable or WindowResult.Busy) return;
        Require(result == WindowResult.Success, "frame rejected");
        if (!staleGeneration || (lastGeneration != 0 && lastGeneration != generation))
        {
            int old = lastGeneration == 0 ? (generation == 1 ? 2 : generation - 1) : lastGeneration;
            Require(AndroidWindow.Present(token, old, pixels, width, height, stride) == WindowResult.Stale,
                    "wrong surface generation accepted");
            staleGeneration = true;
        }
        if (!wrongGeometry && width > 1)
        {
            Require(AndroidWindow.Present(token, generation, pixels, width - 1, height, stride) ==
                    WindowResult.SurfaceUnavailable, "wrong frame width accepted");
            wrongGeometry = true;
        }
        lastGeneration = generation;
        painted = true;
        Console.WriteLine(message);
    }
}
