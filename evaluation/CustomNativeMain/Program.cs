using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

static class Program
{
    static int starts;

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
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (Environment.ExitCode != 73)
                throw new Exception("Missing Main result");
            Environment.ExitCode = 17;
        };
        return 73;
    }
}
