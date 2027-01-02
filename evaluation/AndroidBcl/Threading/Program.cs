#nullable enable
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

internal static partial class Program
{
    private static int count, failures;
    private static string? selected;

    private static int Main(string[] args)
    {
        if (args.Length > 1) return 2;
        selected = args.Length == 1 ? args[0] : null;
#if UPSTREAM
        Official();
#endif
        Check("Monitor", MonitorHandshake);
        Check("Exception", ExceptionTransfer);
        Check("Import", PlatformInvoke);
        Check("Reflection", Reflection);
        Check("Dynamic", DynamicCapabilities);
        if (count == 0) return 2;
        Console.WriteLine((failures == 0 ? "PASS" : "FAIL") + " Threading " + count);
        return failures == 0 ? 0 : 1;
    }

    private static void Check(string name, Action run)
    {
        if (selected != null && selected != name) return;
        ++count;
        Console.WriteLine("START " + name);
        try
        {
            run();
            Console.WriteLine("PASS " + name);
        }
        catch (Exception error)
        {
            ++failures;
            Console.WriteLine("FAIL " + name + " " + error);
        }
    }

    private static void Require(bool value, [CallerArgumentExpression(nameof(value))] string? where = null)
    {
        if (!value) throw new InvalidOperationException(where);
    }

    private const int TimeoutMs = 5000;
    [ThreadStatic] private static int slot;

    private static void MonitorHandshake()
    {
        var gate = new object();
        int phase = 0;
        slot = 17;
        int original = Environment.CurrentManagedThreadId;
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try
            {
                lock (gate)
                {
                    Require(Environment.CurrentManagedThreadId != original && slot == 0);
                    slot = 42;
                    Interlocked.Increment(ref phase);
                    Monitor.Pulse(gate);
                    while (phase == 1) Require(Monitor.Wait(gate, TimeoutMs));
                    Require(phase == 2 && slot == 42 && Monitor.IsEntered(gate));
                }
            }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };

        lock (gate)
        {
            worker.Start();
            while (phase == 0) Require(Monitor.Wait(gate, TimeoutMs));
            Require(Interlocked.CompareExchange(ref phase, 2, 1) == 1);
            Monitor.PulseAll(gate);
        }
        Require(worker.Join(TimeoutMs));
        if (error != null) throw error;
        Require(slot == 17);
        lock (gate)
        {
            long stamp = Stopwatch.GetTimestamp();
            Require(!Monitor.Wait(gate, 15));
            Require(Stopwatch.GetTimestamp() > stamp && Monitor.IsEntered(gate));
        }
    }

    private static void ExceptionTransfer()
    {
        var sentinel = new ArgumentException("worker");
        ExceptionDispatchInfo? captured = null;
        int stage = 0;
        var worker = new Thread(() =>
        {
            try { throw sentinel; }
            catch (Exception ex) when (ReferenceEquals(sentinel, ex))
            {
                captured = ExceptionDispatchInfo.Capture(ex);
                stage = 1;
            }
            finally { ++stage; }
        }) { IsBackground = true };
        worker.Start();
        Require(worker.Join(TimeoutMs) && stage == 2 && captured != null);
        try { captured!.Throw(); }
        catch (ArgumentException ex) when (ReferenceEquals(ex, sentinel)) { return; }
        throw new InvalidOperationException();
    }

    [DllImport("libc", EntryPoint = "getpid")]
    private static extern int UnixProcessId();

    [DllImport("libc", EntryPoint = "pthread_self")]
    private static extern nuint UnixThread();

    [DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId")]
    private static extern uint WindowsThread();

    [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcessId")]
    private static extern int WindowsProcessId();

    private static nuint ThreadIdentity() => OperatingSystem.IsWindows() ? WindowsThread() : UnixThread();
    private static int ProcessIdentity() => OperatingSystem.IsWindows() ? WindowsProcessId() : UnixProcessId();

    private static void PlatformInvoke()
    {
        int process = ProcessIdentity();
        nuint owner = ThreadIdentity();
        Require(process == Environment.ProcessId && owner == ThreadIdentity());
        nuint other = owner;
        int child = 0;
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try
            {
                other = ThreadIdentity();
                child = ProcessIdentity();
            }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        worker.Start();
        Require(worker.Join(TimeoutMs));
        if (error != null) throw error;
        Require(other != owner && process == child);
    }

    private static int Double(int n) => n >= 0 ? 2 * n : throw new ArgumentOutOfRangeException(nameof(n));

    [DynamicDependency(nameof(Double), typeof(Program))]
    private static void Reflection()
    {
        MethodInfo method = typeof(Program).GetMethod(nameof(Double), BindingFlags.Static | BindingFlags.NonPublic)!;
        Require((int)method.Invoke(null, [21])! == 42);
        try { method.Invoke(null, [-1]); }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException();
    }

    private static void DynamicCapabilities()
    {
        bool supported = RuntimeFeature.IsDynamicCodeSupported;
        bool compiled = RuntimeFeature.IsDynamicCodeCompiled;
        Console.WriteLine("Dynamic supported=" + supported + " compiled=" + compiled);
        Require(!compiled || supported);
        if (OperatingSystem.IsAndroid()) Require(!supported && !compiled);
    }
}
