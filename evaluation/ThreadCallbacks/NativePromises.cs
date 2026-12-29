using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

static unsafe class NativePromises
{
    [DllImport("ThreadProbe", EntryPoint = "begin_probe", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Begin(delegate* unmanaged[Cdecl]<nint, int, void> callback, nint cookie, int mode);
    [DllImport("ThreadProbe", EntryPoint = "signal_probe", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Signal();
    [DllImport("ThreadProbe", EntryPoint = "finish_probe", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Finish();
    [DllImport("ThreadProbe", EntryPoint = "hold_probe", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Hold();

    private sealed class Completion
    {
        public readonly TaskCompletionSource<int> Promise = new();
        public Task<int> Result => Promise.Task;
        public nint Export() => GCHandle.ToIntPtr(GCHandle.Alloc(this));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Complete(nint cookie, int mode)
    {
        var handle = GCHandle.FromIntPtr(cookie);
        if (mode == 6)
        {
            // A callback can release the slot without reading the target.
            handle.Free();
            Hold();
            return;
        }
        var owner = (Completion)handle.Target!;
        handle.Free();
        // From here until the work item is submitted, only the managed
        // callback entry is runnable. There is no longer a live handle.
        if (mode != 0)
        {
            Hold();
            GC.Collect();
        }
        switch (mode)
        {
            case 0: owner.Promise.SetResult(10); break;
            case 1: owner.Promise.SetResult(11); break;
            case 2: owner.Promise.SetException(new ArgumentException("probe")); break;
            case 3: owner.Promise.SetCanceled(); break;
            case 4:
                ThreadPool.UnsafeQueueUserWorkItem(static state =>
                    ((Completion)state!).Promise.SetResult(14), owner);
                break;
        }
    }

    private static Completion? pending;
    private static nint retained;

    private static Task<int>? Issue(int mode)
    {
        var owner = new Completion();
        nint cookie = owner.Export();
        if (mode == 7) pending = owner;
        int status = Begin(&Complete, cookie, mode);
        if (status < 0)
        {
            GCHandle.FromIntPtr(cookie).Free();
            return null;
        }
        return owner.Result;
    }

    internal static void Run()
    {
        if (Issue(-1) is not null) throw new InvalidOperationException("rejected submission");
        if (Issue(0) is not { IsCompletedSuccessfully: true, Result: 10 })
            throw new InvalidOperationException("synchronous completion");
        for (int mode = 1; mode <= 4; ++mode)
        {
            var task = Issue(mode)!;
            if (task.IsCompleted) throw new InvalidOperationException("premature completion");
            GC.Collect();
            Signal();
            try
            {
                int value = task.GetAwaiter().GetResult();
                if (mode is not (1 or 4) || value != mode + 10)
                    throw new InvalidOperationException("wrong completion");
            }
            catch (ArgumentException) when (mode == 2 && task.IsFaulted) { }
            catch (OperationCanceledException) when (mode == 3 && task.IsCanceled) { }
            finally { Finish(); }
        }
        Console.WriteLine("native promises passed");
    }

    // WindAOT alone reports an unsatisfiable wait. On the CLR this wait is infinite.
    private static void ExpectEmpty(Task<int> task)
    {
        try { task.GetAwaiter().GetResult(); }
        catch (InvalidOperationException e) when (e.Message.Contains("deadlock")) { return; }
        throw new InvalidOperationException("expected empty wait");
    }

    // The same method can skip the import or return a different promise.
    // In both cases the handle is intentionally still allocated at the wait.
    private static Task<int> Unrelated(bool submit)
    {
        var owner = new Completion();
        retained = owner.Export();
        if (!submit) return owner.Result;
        if (Begin(&Complete, retained, -1) >= 0) throw new InvalidOperationException();
        return new Completion().Result;
    }

    private static GCHandle root;

    private static Task<int> NoExport()
    {
        var owner = new Completion();
        root = GCHandle.Alloc(owner);
        _ = root.GetHashCode(); // hashing observes the token but never publishes it
        if (Begin(&Complete, 0, -1) >= 0) throw new InvalidOperationException();
        return owner.Result;
    }

    internal static void CheckEmptyWait()
    {
        var other = GCHandle.Alloc(new object());
        try
        {
            ExpectEmpty(new TaskCompletionSource<int>().Task);
            if (Issue(-1) is not null) throw new InvalidOperationException();
            ExpectEmpty(new TaskCompletionSource<int>().Task);
            var neverExported = NoExport();
            try { ExpectEmpty(neverExported); }
            finally { root.Free(); }
            foreach (bool submit in new[] { false, true })
            {
                var unrelated = Unrelated(submit);
                try { ExpectEmpty(unrelated); }
                finally { GCHandle.FromIntPtr(retained).Free(); }
            }
            for (int mode = 5; mode <= 6; mode++)
            {
                var abandoned = Issue(mode)!;
                Signal();
                try { ExpectEmpty(abandoned); }
                finally { Finish(); }
            }

            // Terminal cancellation also ends the claim. The native helper
            // still owns the cookie and cannot run until Signal is called.
            var canceled = Issue(7)!;
            try
            {
                pending!.Promise.SetCanceled();
                pending = null;
                if (!canceled.IsCanceled) throw new InvalidOperationException();
                ExpectEmpty(new TaskCompletionSource<int>().Task);
            }
            finally
            {
                Signal();
                Finish();
            }
            ExpectEmpty(new TaskCompletionSource<int>().Task);
        }
        finally { other.Free(); }
        Console.WriteLine("empty waits detected");
    }
}
