static class Program
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    static void Main(string[] args)
    {
        if (args is ["--wait-for-break"])
        {
            using var observed = new ManualResetEvent(false);
            int sent = 0;
            ConsoleCancelEventHandler receiver = (_, e) =>
            {
                if (e.SpecialKey != ConsoleSpecialKey.ControlBreak) return;
                e.Cancel = true;
                Interlocked.Increment(ref sent);
                observed.Set();
            };
            Console.CancelKeyPress += receiver;
            Console.WriteLine("Waiting for break");
            Check(observed.WaitOne(10000), "missing signal");
            Console.CancelKeyPress -= receiver;
            Check(sent == 1, "break count");
            Console.WriteLine("Control break handled");
            return;
        }
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var first = new StringWriter();
        using var second = new StringWriter();
        using var errors = new StringWriter();
        bool redirected = Console.IsOutputRedirected;
        bool redirectedError = Console.IsErrorRedirected;
        try
        {
            Console.SetOut(first);
            Console.SetError(errors);
            var held = Console.Out;
            Check(ReferenceEquals(held, TextWriter.Synchronized(held)) && !ReferenceEquals(held, Console.Error), "synchronization");
            Console.Write("one{0}", 1);
            Console.WriteLine('!');
            Console.Error.WriteLine("error");
            GC.Collect();
            Console.SetOut(second);
            held.Write("saved");
            Console.WriteLine("two");
            Check(first.ToString() == "one1!" + Environment.NewLine + "saved", "first");
            Check(second.ToString() == "two" + Environment.NewLine, "second");
            Check(errors.ToString() == "error" + Environment.NewLine, "error");
            Check(redirected == Console.IsOutputRedirected && redirectedError == Console.IsErrorRedirected, "standard handles");
            try { Console.SetOut(null!); throw new Exception("null output"); }
            catch (ArgumentNullException e) { Check(e.ParamName == "newOut", "argument"); }
            try { Console.SetError(null!); throw new Exception("null error"); }
            catch (ArgumentNullException e) { Check(e.ParamName == "newError", "error argument"); }
            Check(Console.OutputEncoding.CodePage > 0, "encoding");
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
        Check(ReferenceEquals(originalOut, Console.Out) && ReferenceEquals(originalError, Console.Error), "restore");
        ConsoleCancelEventHandler handler = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += handler;
        Console.CancelKeyPress += handler;
        Console.CancelKeyPress -= handler;
        Console.CancelKeyPress -= handler;
        var prior = Console.ForegroundColor;
        try
        {
            if ((uint)prior < 16) Console.ForegroundColor = prior;
            try { Console.ForegroundColor = (ConsoleColor)99; throw new Exception("bad color"); }
            catch (ArgumentException) { }
            try { Check(Console.BufferWidth >= 0 && Console.BufferHeight >= 0, "console size"); }
            catch (IOException) when (redirected) { }
        }
        finally
        {
            if ((uint)prior < 16) Console.ForegroundColor = prior;
        }
        Console.WriteLine("Console routing passed");
    }
}
