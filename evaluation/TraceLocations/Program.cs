using System.Diagnostics;
using System.Runtime.CompilerServices;

static class Program
{
    // Removing this type changes the MethodDef numbers of later types.
    sealed class Unused
    {
        public void First() { }
        public void Second() { }
    }

    static class Probe<T>
    {
        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        public static void Run()
        {
#line 100 "Alpha.cs"
            var first = new StackFrame(true);
            var second = new StackFrame(0, true);
#line 21 "Beta.cs"
            var trace = new StackTrace(true);
            var caller = FromHelper(true);
#line default
            Check(first, "Alpha.cs", 100);
            Check(second, "Alpha.cs", 101);
            Check(trace.GetFrame(0)!, "Beta.cs", 21);
            Check(caller, "Beta.cs", 22);
            Check(FromHelper(false), null, 0);
            Check(new StackFrame(), null, 0);
            Check(new StackTrace(false).GetFrame(0)!, null, 0);
            try
            {
#line 47 "Gamma.cs"
                throw new InvalidOperationException();
#line default
            }
            catch (InvalidOperationException ex)
            {
                Check(new StackTrace(ex, true).GetFrame(0)!, "Gamma.cs", 47);
                Check(new StackTrace(ex, false).GetFrame(0)!, null, 0);
                if (symbols && !ex.StackTrace!.Contains("Gamma.cs"))
                    throw new Exception(ex.StackTrace);
            }
        }
    }

    static bool symbols;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static StackFrame FromHelper(bool files) => new StackFrame(1, files);

    static void Check(StackFrame frame, string? name, int line)
    {
        if (!symbols || name == null)
        {
            if (frame.GetFileName() != null || frame.GetFileLineNumber() != 0)
                throw new Exception("Unexpected source location " + frame);
            return;
        }
        if (frame.GetFileName()?.EndsWith(name, StringComparison.Ordinal) != true
            || frame.GetFileLineNumber() != line)
            throw new Exception("Expected " + name + " line " + line + " from " + frame);
    }

    static int Main(string[] args)
    {
        symbols = args.Length == 0;
        Probe<string>.Run();
        Probe<object>.Run();
        Console.WriteLine("PASS stack trace locations");
        return 100;
    }
}
