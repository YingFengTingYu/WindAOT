using System.Diagnostics;

if (args.Length == 1)
{
    if (args[0] == "data")
    {
        Console.Out.Write(new string('a', 16513));
        Console.Error.Write(new string('b', 12509));
    }
    else
    {
        if (args[0] == "line")
        {
            Console.WriteLine("ready");
            Console.Out.Flush();
        }
        // Bound the failure time even if the parent cannot cancel a read.
        Thread.Sleep(8000);
    }
    return;
}

static Process Start(string mode)
{
    string path = Environment.ProcessPath ?? throw new InvalidOperationException("No process path");
    var info = new ProcessStartInfo(path)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
    if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        info.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
    info.ArgumentList.Add(mode);
    return Process.Start(info) ?? throw new InvalidOperationException("Failed to start child");
}

static void Stop(Process child)
{
    if (!child.HasExited) child.Kill();
    if (!child.WaitForExit(5000)) throw new TimeoutException("Child shutdown");
}

using (Process child = Start("quiet"))
{
    try
    {
        var timer = Stopwatch.StartNew();
        try
        {
            child.ReadAllBytes(TimeSpan.FromMilliseconds(100));
            throw new InvalidOperationException("Missing timeout");
        }
        catch (TimeoutException)
        {
            if (timer.ElapsedMilliseconds > 4000 || child.HasExited)
                throw new InvalidOperationException("Waited for end of pipe instead of cancellation");
        }
    }
    finally { Stop(child); }
}
Console.WriteLine("Pending stdout and stderr reads canceled");

using (Process child = Start("line"))
{
    try
    {
        var lines = child.ReadAllLines(TimeSpan.FromSeconds(15)).GetEnumerator();
        if (!lines.MoveNext()) throw new IOException("Missing first line");
        // No concurrent use. Cancellation runs on a different thread than QueueRead.
        var thread = new Thread(lines.Dispose);
        thread.Start();
        if (!thread.Join(4000) || child.HasExited)
            throw new InvalidOperationException("Iterator cleanup waited for exit");
    }
    finally { Stop(child); }
}
Console.WriteLine("Cross-thread iterator disposal completed");

using (Process child = Start("data"))
{
    try
    {
        var (output, error) = child.ReadAllBytes(TimeSpan.FromSeconds(15));
        if (output.Length != 16513 || output.Any(b => b != 'a') ||
            error.Length != 12509 || error.Any(b => b != 'b') ||
            !child.WaitForExit(5000) || child.ExitCode != 0)
            throw new IOException("Missing or damaged child output");
    }
    finally { Stop(child); }
}
Console.WriteLine("Repeated reads and EOF completed");
