using System.Threading;
using Microsoft.Win32.SafeHandles;

internal static class Program
{
    private sealed class Borrowed : WaitHandle
    {
        internal Borrowed(Mutex owner)
        {
            SafeWaitHandle = new SafeWaitHandle(owner.SafeWaitHandle.DangerousGetHandle(), ownsHandle: false);
        }
    }

    private static void Require(bool result, string reason)
    {
        if (!result) throw new InvalidOperationException(reason);
    }

    private static void CheckLifetime()
    {
        using var owner = new Mutex();
        SafeWaitHandle safe = owner.SafeWaitHandle;
        bool held = false;
        safe.DangerousAddRef(ref held);
        try
        {
            using var alias = new Borrowed(owner);
            owner.Close();
            owner.Dispose();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Require(held && !safe.IsClosed && alias.WaitOne(0), "borrow after owner disposal");
            owner.ReleaseMutex();
            Require(owner.WaitOne(0), "new reference during lease");
            owner.ReleaseMutex();
        }
        finally { if (held) safe.DangerousRelease(); }
        Require(safe.IsClosed, "final reference did not close the handle");
        try { owner.WaitOne(0); throw new Exception("wait after final release"); }
        catch (ObjectDisposedException) { }
    }

    private static void CheckNamedWait(Mutex named)
    {
        using var gate = new AutoResetEvent(true);
        try { WaitHandle.WaitAny([gate, named], 0); throw new Exception("named wait after ready event"); }
        catch (PlatformNotSupportedException) { }
        Require(gate.WaitOne(0), "invalid wait consumed an event");
        try { WaitHandle.WaitAll([gate, named], 0); throw new Exception("named wait after blocked event"); }
        catch (PlatformNotSupportedException) { }
        try { WaitHandle.WaitAll([named, gate, gate], 0); throw new Exception("named validation order"); }
        catch (PlatformNotSupportedException) { }
        try { WaitHandle.WaitAll([gate, gate, named], 0); throw new Exception("duplicate validation order"); }
        catch (DuplicateWaitObjectException error) { Require(error.ParamName == "waitHandles[1]", "first duplicate"); }
    }

    private static void CheckEventHandle()
    {
        using var source = new AutoResetEvent(true);
        using var alias = new AutoResetEvent(false);
        SafeWaitHandle replaced = alias.SafeWaitHandle;
        bool held = false;
        source.SafeWaitHandle.DangerousAddRef(ref held);
        try
        {
            alias.SafeWaitHandle = new SafeWaitHandle(source.SafeWaitHandle.DangerousGetHandle(), false);
            replaced.Dispose();
            GC.Collect();
            Require(alias.WaitOne(0) && !source.WaitOne(0), "shared auto-reset state");
            Require(alias.Set() && source.WaitOne(0), "signal through borrowed handle");
            Require(source.Set() && alias.Reset() && !source.WaitOne(0), "reset through borrowed handle");
            alias.SafeWaitHandle.Dispose();
            Require(source.Set(), "borrower closed the source");
        }
        finally { if (held) source.SafeWaitHandle.DangerousRelease(); }

        alias.SafeWaitHandle = null;
        try { alias.WaitOne(0); throw new Exception("cleared handle accepted"); }
        catch (ObjectDisposedException error) { Require(error.ObjectName == typeof(AutoResetEvent).FullName, "disposed owner"); }
        Require(alias.SafeWaitHandle.DangerousGetHandle() == -1, "lazy invalid wrapper");
        try { WaitHandle.WaitAny([source, alias], 0); throw new Exception("invalid wait accepted"); }
        catch (InvalidOperationException error) { Require(error.HResult == unchecked((int)0x80070006), "invalid handle error"); }
        Require(source.WaitOne(0), "invalid handle consumed an event");
    }

    private static void Local()
    {
        CheckLifetime();
        if (OperatingSystem.IsLinux()) CheckEventHandle();
        using var a = new Mutex(true);
        using var b = new Mutex(false);
        Require(a.WaitOne(0), "recursive acquisition");
        a.ReleaseMutex();

        bool timedOut = false;
        var waiter = new Thread(() => timedOut = !a.WaitOne(40));
        waiter.Start();
        Require(waiter.Join(5000) && timedOut, "contention");
        a.ReleaseMutex();
        using (var alias = new Borrowed(a))
        {
            Require(alias.WaitOne(100), "borrowed handle");
            a.ReleaseMutex();
        }
        Require(a.WaitOne(0), "borrower must not close the owner");
        a.ReleaseMutex();

        Require(WaitHandle.WaitAll([a, b], 50), "wait all mutexes");
        b.ReleaseMutex();
        a.ReleaseMutex();
        using var gate = new AutoResetEvent(true);
        Require(WaitHandle.WaitAny([gate, b], 0) == 0, "first event wins");
        Require(WaitHandle.WaitAny([gate, b], 0) == 1, "mutex wins");
        b.ReleaseMutex();
        Require(!WaitHandle.WaitAll([gate, a], 0), "no partial acquisition");
        gate.Set();
        Require(WaitHandle.WaitAll([gate, a, b], 50), "mixed wait all");
        a.ReleaseMutex();
        b.ReleaseMutex();
        Require(!gate.WaitOne(0), "auto-reset consumed");
        try { WaitHandle.WaitAll([a, a], 0); throw new Exception("duplicate accepted"); }
        catch (DuplicateWaitObjectException) { }
        try { WaitHandle.WaitAll([gate, a, a], 0); throw new Exception("blocked duplicate accepted"); }
        catch (DuplicateWaitObjectException error) { Require(error.ParamName == "waitHandles[2]", "mixed duplicate index"); }
        Console.WriteLine("local, borrowed, timeout and multiple waits passed");

        var thread = new Thread(() =>
        {
            if (!a.WaitOne(500)) return;
            GC.Collect();
            GC.WaitForPendingFinalizers();
        });
        thread.Start();
        Require(thread.Join(5000), "abandoning owner did not exit");
        try { WaitHandle.WaitAny([gate, a], 3000); throw new Exception("abandonment lost"); }
        catch (AbandonedMutexException error)
        {
            Require(error.MutexIndex == 1 && ReferenceEquals(error.Mutex, a), "abandoned mutex identity");
            a.ReleaseMutex();
        }
        Require(a.WaitOne(20), "recovery");
        a.ReleaseMutex();
        a.Dispose();
        try { a.WaitOne(0); throw new Exception("closed mutex waited"); }
        catch (ObjectDisposedException) { }
        Console.WriteLine("owner exit, recovery and disposal passed");
    }

    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Local();
            return 0;
        }
        string name = args[0];
        using var mutex = new Mutex(false, name, out bool created);
        if (args.Length == 2 && args[1] == "contender")
        {
            Require(!created && !mutex.WaitOne(50), "named contention");
            Console.WriteLine("contended");
            return 0;
        }
        if (OperatingSystem.IsLinux()) CheckNamedWait(mutex);
        Require(created && mutex.WaitOne(1000), "first named acquisition");
        using (var alias = Mutex.OpenExisting(name))
        {
            Require(alias.WaitOne(0), "recursive named open");
            alias.ReleaseMutex();
        }
        if (args.Length == 2)
        {
            string marker = args[1];
            File.WriteAllText(marker + ".ready", "ready");
            for (int i = 0; i < 1500 && !File.Exists(marker + ".release"); ++i) Thread.Sleep(10);
            Require(File.Exists(marker + ".release"), "peer did not finish");
        }
        mutex.ReleaseMutex();
        Console.WriteLine("named mutex passed");
        return 0;
    }
}
