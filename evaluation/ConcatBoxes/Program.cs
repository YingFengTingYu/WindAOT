using System;
using System.Runtime.CompilerServices;

// Keep this image free of Console, culture setup, interpolation and explicit
// ToString calls. Those paths can independently reach the date formatter.
static class Program
{
    readonly struct Stamp
    {
        public override string ToString() => "stamp";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Text(object value) => string.Concat(value);

    static int Main()
    {
        // CheckRuntime also checks the formatter registration. The actual text
        // depends on the test machine's current culture.
        if (Text(DateTime.UnixEpoch).Length == 0) return 1;
        if (Text(new Stamp()) != "stamp") return 2;
        return 0;
    }
}
