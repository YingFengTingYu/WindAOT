using System.Runtime.InteropServices;

abstract class TrackedHandle : SafeHandle
{
    protected TrackedHandle() : base(IntPtr.Zero, ownsHandle: true) { }
    public override bool IsInvalid => handle == IntPtr.Zero;
    public int Releases;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool CloseHandle(IntPtr value);

    protected override bool ReleaseHandle()
    {
        Interlocked.Increment(ref Releases);
        return CloseHandle(handle);
    }
}

sealed class TrackedEvent : TrackedHandle
{
    // Only the native return needs this constructor.
    public TrackedEvent() { }
}

static class Program
{
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    static extern TrackedEvent CreateEventW(IntPtr attributes, bool manual, bool set, IntPtr name);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern uint WaitForSingleObject(SafeHandle handle, uint timeout);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern uint SignalObjectAndWait(TrackedHandle signal, TrackedEvent wait, uint timeout, bool alertable);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool SetEvent(IntPtr handle);

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    static void Main()
    {
        using var first = CreateEventW(IntPtr.Zero, true, false, IntPtr.Zero);
        using var second = CreateEventW(IntPtr.Zero, true, false, IntPtr.Zero);
        Check(!first.IsInvalid && !second.IsInvalid && first.GetType() == typeof(TrackedEvent), "returned handle");
        var raw = second.DangerousGetHandle();
        var request = Task.Run(() => SignalObjectAndWait(first, second, 10000, false));
        Check(WaitForSingleObject(first, 5000) == 0, "entry");
        second.Dispose();
        Check(second.Releases == 0 && SetEvent(raw), "premature close");
        Check(request.Result == 0 && second.Releases == 1, "final release");
        try { _ = SignalObjectAndWait(first, second, 0, false); throw new Exception("disposed"); }
        catch (ObjectDisposedException) { }
        first.Dispose();
        Check(first.Releases == 1 && second.Releases == 1, "failed borrow leaked");
        using var wait = new ManualResetEvent(true);
        Check(WaitForSingleObject(wait.SafeWaitHandle, 0) == 0, "upcast wait handle");
        try { _ = WaitForSingleObject(null!, 0); throw new Exception("null handle"); }
        catch (Exception error) when (error is ArgumentNullException or NullReferenceException)
        {
            // The two Microsoft runtimes disagree here. CheckRuntime compares
            // the actual exception with the CoreCLR run of the same program.
            Console.WriteLine(error.GetType().Name);
        }
        Console.WriteLine("Handle ownership passed");
    }
}
