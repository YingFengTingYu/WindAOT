#:property TargetFramework=net11.0
#:property InvariantGlobalization=true
#:property PublishAot=false
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static class Limits
{
    private const string Name = "WindAOTThreadingProbe";
    private static int failures;

    private static void Expect(bool value, [CallerArgumentExpression(nameof(value))] string? where = null)
    {
        if (!value) throw new InvalidOperationException(where);
    }

    private static void Check(string name, Action attempt)
    {
        try
        {
            attempt();
            Console.WriteLine("PASS " + name);
        }
        catch (Exception error)
        {
            Console.WriteLine("FAIL " + name + " " + error);
            ++failures;
        }
    }

    private static void Unsupported(Action attempt)
    {
        try { attempt(); }
        catch (PlatformNotSupportedException) { return; }
        throw new InvalidOperationException("Expected PlatformNotSupportedException");
    }

    private sealed class Derived(string? name, out bool created)
        : EventWaitHandle(false, EventResetMode.AutoReset, name, out created);

    private static void LocalEvents()
    {
        using var initial = new EventWaitHandle(true, EventResetMode.AutoReset, null);
        Expect(initial.WaitOne(0) && !initial.WaitOne(0));
        using var manual = new EventWaitHandle(false, EventResetMode.ManualReset, null, new NamedWaitHandleOptions());
        Expect(manual.Set() && manual.WaitOne(0) && manual.WaitOne(0));
        using var derived = new Derived(null, out bool created);
        Expect(created && !derived.WaitOne(0) && derived.Set() && derived.WaitOne(0) && !derived.WaitOne(0));
        using var withOptions = new EventWaitHandle(false, EventResetMode.AutoReset, null,
            new NamedWaitHandleOptions(), out bool another);
        Expect(another && !withOptions.WaitOne(0));
    }

    private static void NamedEvents()
    {
        Unsupported(() => { using var e = new EventWaitHandle(false, EventResetMode.AutoReset, Name); });
        Unsupported(() => { using var e = new EventWaitHandle(false, EventResetMode.ManualReset, "", out _); });
        Unsupported(() => { using var e = new Derived(Name, out _); });
        Unsupported(() => { using var e = new EventWaitHandle(false, EventResetMode.ManualReset, Name,
            new NamedWaitHandleOptions(), out _); });
        try { using var e = new EventWaitHandle(false, (EventResetMode)42, Name); }
        catch (ArgumentException ex) when (ex.ParamName == "mode") { return; }
        throw new InvalidOperationException("Expected mode validation before name rejection");
    }

    private static void LocalSemaphore()
    {
        using var sem = new Semaphore(0, 1, null, out bool created);
        Expect(created && !sem.WaitOne(0) && sem.Release() == 0 && sem.WaitOne(0) && !sem.WaitOne(0));

        // The event is owned by the runtime, the semaphore by CoreLib's WaitSubsystem.
        using var gate = new AutoResetEvent(false);
        WaitHandle[] pair = [gate, sem];
        Expect(WaitHandle.WaitAny(pair, 0) == WaitHandle.WaitTimeout);
        Expect(sem.Release() == 0 && WaitHandle.WaitAny(pair, 0) == 1);
        Expect(gate.Set() && sem.Release() == 0 && WaitHandle.WaitAll(pair, 0));
        Expect(!gate.WaitOne(0) && !sem.WaitOne(0));
    }

    private static void SharedName()
    {
        string name = Name + Environment.ProcessId;
        using var first = new Mutex(true, name, out bool created);
        Expect(created);
        try
        {
            using var second = new Mutex(false, name, out bool duplicate);
            Expect(!duplicate);
            bool acquired = true;
            Exception? error = null;
            var worker = new Thread(() =>
            {
                try
                {
                    acquired = second.WaitOne(0);
                    if (acquired) second.ReleaseMutex();
                }
                catch (Exception ex) { error = ex; }
            }) { IsBackground = true };
            worker.Start();
            Expect(worker.Join(5000));
            if (error != null) throw error;
            Expect(!acquired);
        }
        finally { first.ReleaseMutex(); }
    }

    private static void Emit()
    {
        _ = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ThreadingProbe"), AssemblyBuilderAccess.Run);
    }

    private static int Main()
    {
        Check("local events", LocalEvents);
        Check("local semaphore", LocalSemaphore);
        Check("same-process mutex", SharedName);
        if (OperatingSystem.IsAndroid())
        {
            Check("named events", NamedEvents);
            Check("named semaphore", () => Unsupported(() => { using var s = new Semaphore(0, 1, Name); }));
            Check("Thread.Priority", () => Unsupported(() => { _ = Thread.CurrentThread.Priority; }));
            Check("PosixSignalRegistration", () => Unsupported(() =>
            {
                using var r = PosixSignalRegistration.Create(PosixSignal.SIGINT, static _ => { });
            }));
            Check("Reflection.Emit", () => Unsupported(Emit));
        }
        else
        {
            Check("CoreCLR Reflection.Emit", () => { Expect(RuntimeFeature.IsDynamicCodeSupported); Emit(); });
        }
        Console.WriteLine(failures == 0 ? "PASS Limits" : "FAIL Limits");
        return failures == 0 ? 0 : 1;
    }
}
