using System.Diagnostics;
using System.Text;

static class Program
{
    const string Payload = "中文 café \U0001f600";

    // Own the writer, leave the standard stream and process code page alone.
    static TextWriter Utf8(Stream stream) =>
        TextWriter.Synchronized(new StreamWriter(stream, new UTF8Encoding(false), 256, leaveOpen: true)
        {
            AutoFlush = true
        });

    static void Main(string[] args)
    {
        using Stream stdout = Console.OpenStandardOutput();
        using Stream stderr = Console.OpenStandardError();
        if (args.Length != 0 && args[0] == "--default")
        {
            Console.WriteLine(Console.OutputEncoding.CodePage);
            Console.WriteLine("Console.WriteLine " + Payload);
            Console.Out.WriteLine("Console.Out " + Payload);
            Console.Error.WriteLine("Console.Error " + Payload);
            using var trace = new ConsoleTraceListener();
            trace.WriteLine("trace " + Payload);
            trace.Flush();
        }
        else
        {
            using TextWriter output = Utf8(stdout);
            using TextWriter error = Utf8(stderr);
            output.WriteLine("out " + Payload);
            error.WriteLine("err " + Payload);
            using var trace = new TextWriterTraceListener(output);
            trace.WriteLine("trace " + Payload);
            trace.Flush();
        }
        if (args.Length == 2 && args[1] == "--binary")
        {
            byte[] bytes = [0xff, 0x00, 0x80, 0x0a];
            stdout.Write(bytes, 0, bytes.Length);
            stderr.Write(bytes, 0, bytes.Length);
        }
    }
}
