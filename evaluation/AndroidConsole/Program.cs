using System.Text;

static class Program
{
    private static void OnCancel(object? sender, ConsoleCancelEventArgs args) { }

    private static void RequireUnsupported(Action action)
    {
        try { action(); }
        catch (PlatformNotSupportedException) { return; }
        throw new InvalidOperationException("Expected PlatformNotSupportedException");
    }

    private static int Main()
    {
        if (!OperatingSystem.IsAndroid()) return 70;
        if (Console.IsOutputRedirected || Console.IsErrorRedirected) return 71;
        if (Console.OutputEncoding.CodePage != Encoding.Unicode.CodePage) return 72;
        RequireUnsupported(() => Console.ForegroundColor = ConsoleColor.Blue);
        RequireUnsupported(Console.ResetColor);
        RequireUnsupported(() => { _ = Console.WindowWidth; });
        RequireUnsupported(() => Console.CancelKeyPress += OnCancel);
        Console.CancelKeyPress -= OnCancel;
        Console.Write("中");
        Console.Out.Flush();
        Console.Error.WriteLine("err");
        Console.WriteLine("文\U0001F331");
        Console.WriteLine();
        Console.Write("one\ntwo\npending");
        Console.Error.WriteLine("other");
        Console.WriteLine("+end");
        using (Stream raw = Console.OpenStandardOutput())
        {
            raw.Write(Encoding.Unicode.GetBytes(new string('x', 1089)));
            var bytes = Encoding.Unicode.GetBytes("尾\U0001F331\n");
            raw.Write(bytes, 0, 3);
            raw.Write(bytes, 3, bytes.Length - 3);
            raw.Write(Encoding.Unicode.GetBytes("hidden"));
            raw.Flush();
        }
        Console.WriteLine("done");
        Console.Write("unfinished");
        Console.Out.Flush();
        return 0;
    }
}
