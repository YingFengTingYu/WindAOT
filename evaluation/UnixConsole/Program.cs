static class Program
{
    static int Redirected()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected || !Console.IsErrorRedirected)
            return 1;

        var stdout = Console.Out;
        var stderr = Console.Error;
        if (stdout.Encoding.CodePage != Console.OutputEncoding.CodePage) return 8;

        // Redirected output must not gain terminal control sequences.
        try
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.BackgroundColor = ConsoleColor.DarkBlue;
            try { Console.ForegroundColor = (ConsoleColor)16; return 9; }
            catch (ArgumentException) { }
        }
        finally
        {
            Console.ResetColor();
        }

        using var first = new StringWriter();
        using var second = new StringWriter();
        try
        {
            Console.SetOut(first);
            Console.SetError(second);
            Console.Write("stdout");
            Console.Error.Write("stderr");
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
        if (first.ToString() != "stdout" || second.ToString() != "stderr") return 2;
        Console.WriteLine("stdout restored");
        Console.Error.WriteLine("stderr restored");
        return 0;
    }

    static int Main(string[] args)
    {
        if (args is ["redirect"]) return Redirected();
        if (args is not ["cancel" or "remove" or "allow"]) return 3;

        // check.py provides a private controlling terminal with ISIG disabled.
        if (Console.IsInputRedirected || Console.IsOutputRedirected || !Console.IsErrorRedirected ||
            Console.WindowWidth != 90 || !Console.TreatControlCAsInput)
            return 4;
        Console.TreatControlCAsInput = false;
        using var received = new ManualResetEvent(false);
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            if (e.SpecialKey != ConsoleSpecialKey.ControlC) return;
            if (args[0] == "allow")
            {
                Console.WriteLine("uncanceled");
                return;
            }
            e.Cancel = true;
            received.Set();
        };
        Console.CancelKeyPress += handler;
        Console.WriteLine("ready");
        if (!received.WaitOne(10000)) return 5;

        Console.CancelKeyPress -= handler;
        Console.WriteLine("removed");
        // Require another terminal event after cancellation, before returning from Main.
        for (int i = 0; i < 500 && Console.WindowWidth != 101; i++) Thread.Sleep(10);
        if (Console.WindowWidth != 101) return 6;
        Console.WriteLine("resized");
        if (args[0] == "cancel") return 0;
        Thread.Sleep(10000); // The next interrupt should terminate the process.
        return 7;
    }
}
