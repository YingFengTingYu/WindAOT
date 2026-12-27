using System.Diagnostics;

static class Program
{
    static void ViaWriter(TextWriter writer, string label)
    {
        writer.Write(label);
        writer.Write('|');
        writer.WriteLine(123);
        writer.Flush();
    }

    static void Main()
    {
        TextWriter output = Console.Out;
        TextWriter error = Console.Error;
        Console.Out.WriteLine("out-direct");
        Console.Error.WriteLine("err-direct");
        ViaWriter(output, "out-local");
        ViaWriter(error, "err-local");
        Console.WriteLine(ReferenceEquals(output, Console.Out));
        Console.WriteLine(ReferenceEquals(error, Console.Error));
        Console.WriteLine(ReferenceEquals(output, error));
        Console.WriteLine(ReferenceEquals(output, TextWriter.Synchronized(output)));
        Console.WriteLine(output.Encoding.GetPreamble().Length);

        using (var first = new ConsoleTraceListener())
        using (var second = new ConsoleTraceListener(false))
        using (var third = new ConsoleTraceListener(true))
        {
            Console.WriteLine(ReferenceEquals(first.Writer, output));
            Console.WriteLine(ReferenceEquals(second.Writer, output));
            Console.WriteLine(ReferenceEquals(third.Writer, error));
            first.Write("trace-");
            first.WriteLine("default");
            first.Flush();
            first.Close();
            first.WriteLine("trace-after-close");
            second.WriteLine("trace-out");
            third.WriteLine("trace-err");
            third.Flush();
        }

        output.WriteLine("out-after-listener");
        error.WriteLine("err-after-listener");
        output.WriteLine("中文 café \U0001f600");
        string newline = output.NewLine;
        output.NewLine = "|";
        Console.Out.WriteLine("custom");
        output.NewLine = newline;
        using (Stream stream = Console.OpenStandardOutput())
            stream.WriteByte((byte)'!');
        output.Write("chars".AsSpan(0, 3));
        output.WriteLine(new[] { 'r', 's' });
        output.WriteLine("formatted {0:D3}", 7);
        output.WriteLineAsync("async-out").GetAwaiter().GetResult();
        output.FlushAsync().GetAwaiter().GetResult();
        error.WriteLineAsync("async-err").GetAwaiter().GetResult();
        output.Dispose();
        error.Dispose();
        GC.Collect();
        Console.WriteLine(ReferenceEquals(output, Console.Out));
        output.WriteLine("out-after-dispose");
        error.WriteLine("err-after-dispose");
        Console.Out.WriteLine("out-end");
        Console.Error.WriteLine("err-end");
    }
}
