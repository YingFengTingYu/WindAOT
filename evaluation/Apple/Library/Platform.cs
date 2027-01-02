using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

// Exercise the native archive and the optional PAL dependencies that a
// consumer would otherwise have to rediscover when linking a static library.
static class Platform
{
    [ThreadStatic] static int calls;
    [ThreadStatic] static Thread owner;
    static volatile Thread retainedWorker, firstJoiner, secondJoiner;
    static readonly List<WeakReference<Thread>> otherWorkers = new();

    [DllImport("__Internal", SetLastError = true)]
    static extern void AppleSetError(int code);

    static bool Joining(Thread thread) =>
        thread != null && (thread.ThreadState & ThreadState.WaitSleepJoin) != 0;

    static int JoinWorker(int role)
    {
        long deadline = Environment.TickCount64 + 5000;
        while (retainedWorker == null)
        {
            if (Environment.TickCount64 >= deadline) return -5;
            Thread.Sleep(1);
        }
        var target = retainedWorker;
        if (!target.IsAlive || target.Join(0) || target.Priority != ThreadPriority.Normal) return -6;
        if (role == 2) firstJoiner = Thread.CurrentThread;
        else secondJoiner = Thread.CurrentThread;
        return target.Join(10000) && !target.IsAlive && target.Join(0) ? 1 : -7;
    }

    // Enter twice from a foreign thread, keeping both scalar and managed
    // thread statics alive across a collection and two native transitions.
    [UnmanagedCallersOnly(EntryPoint = "VerifyThread")]
    public static int VerifyThread(int worker)
    {
        if (worker == 2 || worker == 3) return JoinWorker(worker);
        int current = Interlocked.Increment(ref calls);
        if (current == 1)
        {
            owner = Thread.CurrentThread;
            // The host serializes workers. Two joiners observe the first one.
            if (worker != 0)
            {
                if (retainedWorker == null) retainedWorker = owner;
                else otherWorkers.Add(new WeakReference<Thread>(owner));
            }
        }
        AppleSetError(100 + current);
        if (Marshal.GetLastPInvokeError() != 100 + current) return -2;
        GC.Collect();
        if (!ReferenceEquals(owner, Thread.CurrentThread)) return -1;
        if (current == 2 && ReferenceEquals(owner, retainedWorker))
        {
            // Both joiners must have acquired the live signal before we exit.
            long deadline = Environment.TickCount64 + 5000;
            while (!Joining(firstJoiner) || !Joining(secondJoiner))
            {
                if (Environment.TickCount64 >= deadline) return -8;
                Thread.Sleep(1);
            }
        }
        if (worker == 0 && current == 2)
        {
            // No worker stack remains. Collect before reading any weak target.
            // A conservative false root may retain one, but a leaked attachment
            // list retains every worker that never created ThreadWaitInfo.
            GC.Collect();
            if (retainedWorker.IsAlive || !retainedWorker.Join(0)) return -3;
            try { _ = retainedWorker.Priority; return -9; }
            catch (ThreadStateException) { }
            foreach (var reference in otherWorkers)
                if (!reference.TryGetTarget(out _)) return current;
            return -4;
        }
        return current;
    }

    // A named direct import and the __Internal import above share the
    // same platform-checked libPlatform.a supplied via --apple-native.
    [DllImport("Platform")]
    static extern int ApplePlatform();

    [UnmanagedCallersOnly(EntryPoint = "VerifyPlatform")]
    public static int VerifyPlatform()
    {
        try
        {
            using var key = RSA.Create(2048);
            byte[] data = [0x43, 0x4C, 0x49];
            var signature = key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (!key.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return -1;
            if (CultureInfo.GetCultureInfo("sv-SE").CompareInfo.Compare("ä", "z") <= 0) return -2;
            return ApplePlatform();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return -3;
        }
    }
}
