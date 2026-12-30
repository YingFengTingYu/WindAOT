using System.Diagnostics;
using System.Runtime.CompilerServices;

static class Program
{
#if TRACES
    const bool Enabled = true;
#else
    const bool Enabled = false;
#endif

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Fault() => throw new InvalidOperationException("message");

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void TestCapture()
    {
        var frame = DiagnosticMethodInfo.Create(new StackFrame());
        Check((frame != null) == Enabled, "frame availability");
        if (frame != null)
        {
            Check(frame.Name == nameof(TestCapture) && frame.DeclaringTypeName == typeof(Program).FullName, "frame name and type");
            // NativeAOT's StackTraceMetadata.FormatAssemblyName records a scope name and version.
            var assembly = typeof(Program).Assembly;
            var identity = assembly.GetName();
            string? expected = RuntimeFeature.IsDynamicCodeSupported ? assembly.FullName
                : $"{identity.Name}, Version={identity.Version}";
            Check(frame.DeclaringAssemblyName == expected, "frame assembly");
        }
        var trace = new StackTrace();
        Check(trace.ToString().Contains(nameof(TestCapture)) == Enabled, "current trace");
        Check(Environment.StackTrace.Contains(nameof(TestCapture)) == Enabled, "environment");
        try { Fault(); }
        catch (InvalidOperationException error)
        {
            Check((error.StackTrace?.Contains(nameof(Fault)) == true) == Enabled, "exception");
            Check(new StackTrace(error).ToString().Contains(nameof(Fault)) == Enabled, "exception trace");
        }
    }

    static int Main()
    {
        Check(AppContext.TryGetSwitch("System.Diagnostics.StackTrace.IsSupported", out bool flag)
            && flag == Enabled, "target switch");
        Action action = Fault;
        var method = DiagnosticMethodInfo.Create(action);
        Check((method != null) == Enabled, "delegate availability");
        if (method != null) Check(method.Name == nameof(Fault), "delegate name");
        try
        {
            DiagnosticMethodInfo.Create((StackFrame)null!);
            throw new Exception("missing argument check");
        }
        catch (ArgumentNullException) { Console.WriteLine("PASS null frame"); }
        TestCapture();
        return 100;
    }
}
