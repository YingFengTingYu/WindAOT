using System.Diagnostics;

static class Program
{
    static volatile int sink;

    static void Work()
    {
        var watch = Stopwatch.StartNew();
        int value = sink;
        do
        {
            for (int i = 0; i < 65536; ++i)
                value = unchecked(value * 31 + i);
            sink = value;
            Thread.Yield();
        } while (watch.ElapsedMilliseconds < 200);
    }

    static (long User, long Kernel, long Total, bool Consistent) Read(Process process)
    {
        // Bracket the two component reads to allow the process to run between calls.
        process.Refresh();
        long lower = process.TotalProcessorTime.Ticks;
        long user = process.UserProcessorTime.Ticks;
        long kernel = process.PrivilegedProcessorTime.Ticks;
        process.Refresh();
        long upper = process.TotalProcessorTime.Ticks;
        const long slack = 32 * TimeSpan.TicksPerMillisecond;
        bool valid = lower >= 0 && user >= 0 && kernel >= 0 && upper >= lower &&
                     user + kernel >= lower - slack && user + kernel <= upper + slack;
        return (user, kernel, upper, valid);
    }

    static bool Probe(Process process, bool child)
    {
        var before = Read(process);
        var after = before;
        for (int i = 0; i < 4; ++i)
        {
            if (child)
            {
                process.StandardInput.WriteLine("work");
                if (process.StandardOutput.ReadLine() != "done") throw new IOException("Worker failed.");
            }
            else Work();
            after = Read(process);
            if (after.User > before.User && after.Total > before.Total) break;
        }
        bool user = after.User > before.User;
        bool total = after.Total > before.Total;
        bool kernel = after.Kernel >= before.Kernel;
        bool valid = before.Consistent && after.Consistent;
        Console.WriteLine((child ? "child" : "self") + $" user={user} privileged={kernel} total={total} sum={valid}");
        return user && total && kernel && valid;
    }

    static int Main(string[] args)
    {
        if (args is ["--worker"])
        {
            Console.WriteLine("ready");
            while (Console.ReadLine() == "work")
            {
                Work();
                Console.WriteLine("done");
            }
            return 0;
        }
        if (args.Length != 0) return 2;
        using var self = Process.GetCurrentProcess();
        bool ok = Probe(self, false);
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Process path");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        start.ArgumentList.Add("--worker");
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Start failed");
        try
        {
            if (child.StandardOutput.ReadLine() != "ready") throw new IOException("Worker startup failed.");
            ok &= Probe(child, true);
        }
        finally
        {
            child.StandardInput.Close();
            if (!child.WaitForExit(10000)) throw new TimeoutException("Worker shutdown failed.");
        }
        if (child.ExitCode != 0) throw new InvalidOperationException("Worker exit");
        return ok ? 0 : 1;
    }
}
