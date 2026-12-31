using System.Diagnostics;
using System.Runtime.CompilerServices;

[StackTraceHidden]
static class Bridge
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Forward() => Program.Capture();
}

static class Program
{
    [StackTraceHidden]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Route<T>() => Bridge.Forward();

    static void Check(string text, bool showAll)
    {
        if (!text.Contains(nameof(Capture)) || text.Contains(nameof(Route)) != showAll
            || text.Contains(nameof(Bridge.Forward)) != showAll)
            throw new Exception(text);
    }

#if !EXCEPTION_ONLY
    static void CheckTrace(StackTrace trace)
    {
        Check(trace.ToString(), false);
        string frames = "";
        foreach (var frame in trace.GetFrames())
            frames += frame.ToString();
        Check(frames, true);
    }
#endif

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Capture()
    {
#if !EXCEPTION_ONLY
        CheckTrace(new StackTrace());
#endif
        throw new InvalidOperationException();
    }

    static int Main()
    {
        if (typeof(Program).GetMethod(nameof(Route)) == null)
            throw new Exception("Missing retained method");
        try { Route<string>(); }
        catch (InvalidOperationException ex)
        {
            Check(ex.StackTrace!, false);
#if !EXCEPTION_ONLY
            CheckTrace(new StackTrace(ex));
#endif
            Console.WriteLine("PASS stack trace visibility");
            return 100;
        }
        throw new Exception("No exception");
    }
}
