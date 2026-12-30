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

    class Base { public virtual void Call() { } }
    sealed class Derived : Base { public override void Call() => Console.WriteLine(123); }
    struct Value<T> { public void Call<U>() => Console.WriteLine(typeof(U).Name); }

    static void TestDelegates()
    {
        Base receiver = new Derived();
        Action dispatch = receiver.Call;
        var target = DiagnosticMethodInfo.Create(dispatch);
        Check(Enabled ? target?.DeclaringTypeName == typeof(Derived).FullName && target.Name == nameof(Base.Call)
            : target == null, "virtual dispatch");
        Action boxed = new Value<object>().Call<string>;
        var last = DiagnosticMethodInfo.Create(dispatch + boxed);
        Check(Enabled ? last?.Name == nameof(Value<object>.Call) && last.DeclaringTypeName == typeof(Value<>).FullName
            : last == null, "last multicast generic value target");
        Action bound = typeof(Program).GetMethod(nameof(Reflected))!.CreateDelegate<Action>();
        Check(DiagnosticMethodInfo.Create(bound)?.Name == (Enabled ? nameof(Reflected) : null), "reflection-bound target");
        try
        {
            DiagnosticMethodInfo.Create((Delegate)null!);
            throw new Exception("missing argument check");
        }
        catch (ArgumentNullException error) { Check(error.ParamName == "@delegate", "null delegate"); }
    }

    public static void Reflected() => Console.WriteLine("reflected");

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CaptureCaller<T>()
    {
        Check(DiagnosticMethodInfo.Create(new StackFrame(0, true))?.Name == (Enabled ? nameof(CaptureCaller) : null),
            "zero skip");
        Check(DiagnosticMethodInfo.Create(new StackFrame(1))?.Name == (Enabled ? nameof(TestCapture) : null),
            "caller skip");
        Check(DiagnosticMethodInfo.Create(new StackFrame(100)) == null, "past end");
    }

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
        CaptureCaller<int>();
        Check(Environment.StackTrace.Contains(nameof(TestCapture)) == Enabled, "environment");
        try { Fault(); }
        catch (InvalidOperationException error)
        {
            Check((error.StackTrace?.Contains(nameof(Fault)) == true) == Enabled, "exception");
            var captured = new StackTrace(error);
            Check(captured.ToString().Contains(nameof(Fault)) == Enabled, "exception trace");
            var first = captured.GetFrame(0);
            Check((first == null ? null : DiagnosticMethodInfo.Create(first)?.Name) == (Enabled ? nameof(Fault) : null),
                "throw site identity");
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
        catch (ArgumentNullException error) { Check(error.ParamName == "frame", "null frame"); }
        TestDelegates();
        TestCapture();
        return 100;
    }
}
