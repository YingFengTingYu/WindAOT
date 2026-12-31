using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

static class Program
{
    static int starts;
    static int finished;
    static int release;

    static void CheckFailure(string stage)
    {
        if (Environment.GetEnvironmentVariable("WIND_HOST_FAILURE") == stage)
            throw new InvalidOperationException(stage);
    }

    [ModuleInitializer]
    internal static void Start()
    {
        Interlocked.Increment(ref starts);
        CheckFailure("module");
    }

    [UnmanagedCallersOnly(EntryPoint = "ReadStarts")]
    static int ReadStarts()
    {
        CheckFailure("export");
        return starts;
    }

    static Thread StartThreads()
    {
        // Wrong delegate shape and duplicate Start must not add another
        // foreground claim. Check both before initiating shutdown.
        var foreground = new Thread(() =>
        {
            while (Environment.ExitCode != 73) Thread.Sleep(1);
            CheckFailure("worker");
            Thread.Sleep(20);
            Environment.ExitCode = 74;
            Volatile.Write(ref finished, 1);
        });
        try
        {
            foreground.Start(new object());
            throw new Exception("Start(object) accepted ThreadStart");
        }
        catch (InvalidOperationException) { }
        foreground.IsBackground = true;
        foreground.Start();
        foreground.IsBackground = false;
        try
        {
            foreground.Start();
            throw new Exception("Duplicate start succeeded");
        }
        catch (ThreadStateException) { }

        // This worker can finish only when ProcessExit has begun.
        var background = new Thread(() =>
        {
            while (Volatile.Read(ref release) == 0) Thread.Sleep(1);
        });
        background.Start();
        background.IsBackground = true;
        return background;
    }

    static int Main(string[] args)
    {
        CheckFailure("main");
        string[] all = Environment.GetCommandLineArgs();
        if (starts != 1 || args.Length != 3 || args[0] != "雪" || args[1] != "" || args[2] != "x y" ||
            all.Length != 4 || all[0] != "host Ω" || all[1] != args[0] || all[2] != args[1] || all[3] != args[2])
            throw new Exception("Invalid startup or arguments");
        args[0] = "edited";
        if (Environment.GetCommandLineArgs()[1] != "雪")
            throw new Exception("Main arguments alias the environment snapshot");
        Thread background = Environment.GetEnvironmentVariable("WIND_HOST_THREADS") == "1" ? StartThreads() : null;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (background != null)
            {
                if (Volatile.Read(ref finished) != 1 || Environment.ExitCode != 74)
                    throw new Exception("Foreground thread still active");
                Volatile.Write(ref release, 1);
                if (!background.Join(5000))
                    throw new Exception("Background thread did not stop");
            }
            else if (Environment.ExitCode != 73)
                throw new Exception("Missing Main result");
            Environment.ExitCode = 17;
        };
        return 73;
    }
}
