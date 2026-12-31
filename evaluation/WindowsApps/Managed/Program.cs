using System;
using System.Runtime.InteropServices;
using System.Threading;
using WindAOT.Windows;
using static WindAOT.Windows.WindowsRuntime;

internal static unsafe class Program
{
    [WinRTMethod("Windows.Foundation.IUriRuntimeClassFactory", "CreateUri")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_create_uri", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int CreateUri(nint factory, nint text, nint* uri);

    [WinRTMethod("Windows.Foundation.IUriRuntimeClass", "get_AbsoluteUri")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_absolute_uri", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetAbsoluteUri(nint uri, nint* text);

    [WinRTMethod("Windows.Foundation.IUriRuntimeClass", "get_Port")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_port", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetPort(nint uri, int* port);

    private static int WinRT()
    {
        const string payload = "Wind\0风\U0001F343";
        nint sample = CreateString(payload);
        try
        {
            if (ReadString(sample) != payload || ReadString(0) != "") return 20;
        }
        finally { DeleteString(sample); }

        const string address = "https://example.org:8443/path?q=2";
        nint input = CreateString(address);
        nint factory = 0, uri = 0, output = 0;
        try
        {
            factory = GetFactory("Windows.Foundation.Uri");
            Check(CreateUri(factory, input, &uri));
            if (uri == 0) return 21;
            int port;
            if (GetPort(0, &port) != unchecked((int)0x80004003)) return 22;
            if (GetPort(factory, &port) >= 0) return 23;
            Check(GetPort(uri, &port));
            if (port != 8443) return 24;
            Check(GetAbsoluteUri(uri, &output));
            if (ReadString(output) != address) return 25;
            Console.WriteLine("WinRT ABI OK");
            return 0;
        }
        finally
        {
            DeleteString(output);
            Release(uri);
            Release(factory);
            DeleteString(input);
        }
    }

    private static int Frame()
    {
        WindowsSurface.GetSize(out int width, out int height);
        if (width < 1 || height < 1) return 30;
        int pitch = checked(4 * width);
        var data = new byte[checked(pitch * height)];
        for (int y = 0; y < height; ++y)
        for (int x = 0; x < width; ++x)
        {
            int i = y * pitch + x * 4;
            data[i] = (byte)(255 * x / width);
            data[i + 1] = (byte)(255 * y / height);
            data[i + 2] = 48;
            data[i + 3] = 255;
        }
        WindowsSurface.Present(data, pitch);
        Console.WriteLine("Direct3D present OK");
        return 0;
    }

    private static int phase;
    private static byte[]? root;

    private static int Collection()
    {
        // Keep disjoint roots in the image and on a different thread. Make
        // sure a collection really completes while the worker is busy and
        // while it is waiting. An aborted attempt must not count as a pass.
        root = new byte[14000];
        root[13999] = 45;
        using var wake = new ManualResetEventSlim();
        int observed = 0;
        var worker = new Thread(() =>
        {
            var local = new byte[16000];
            local[15999] = 73;
            Volatile.Write(ref phase, 1);
            while (Volatile.Read(ref phase) == 1) { }
            Volatile.Write(ref phase, 3);
            wake.Wait();
            observed = local[15999];
        });
        worker.Start();
        while (Volatile.Read(ref phase) == 0) Thread.Yield();
        int start = GC.CollectionCount(0);
        for (int i = 0; i < 4; i++) GC.Collect();
        int busy = GC.CollectionCount(0);
        Volatile.Write(ref phase, 2);
        while (Volatile.Read(ref phase) != 3) Thread.Yield();
        Thread.Sleep(20);
        int waiting = GC.CollectionCount(0);
        GC.Collect();
        int end = GC.CollectionCount(0);
        wake.Set();
        worker.Join();
        if (busy - start < 4 || end <= waiting) return 14;
        if (observed != 73 || root[13999] != 45) return 15;
        Console.WriteLine("GC active and waiting roots OK");
        return 0;
    }

    private static bool CollectDuringMultiWait(bool all)
    {
        using var first = new ManualResetEvent(false);
        using var second = new ManualResetEvent(false);
        WaitHandle[] handles = [first, second];
        bool signaled = false;
        var worker = new Thread(() =>
        {
            signaled = all ? WaitHandle.WaitAll(handles, 5000)
                           : WaitHandle.WaitAny(handles, 5000) == 1;
        });
        worker.Start();
        // Observe a real blocking wait before collecting. A timeout that
        // eventually lets the collector run must not count as success.
        while ((worker.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) == 0)
            Thread.Sleep(1);
        int start = GC.CollectionCount(0);
        GC.Collect();
        bool collected = GC.CollectionCount(0) > start;
        second.Set();
        if (all) first.Set();
        worker.Join();
        return collected && signaled;
    }

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "WindAOT activation") Console.WriteLine("Launch arguments OK");
        else if (args.Length != 0) return 10;
        if (!OperatingSystem.IsWindows() || !BitConverter.IsLittleEndian) return 11;
        if (IntPtr.Size == 4) Console.WriteLine("32-bit");
        else if (IntPtr.Size == 8) Console.WriteLine("64-bit");
        else return 12;
        int state = 0;
        var thread = new Thread(() =>
        {
            try { throw new ArgumentException("thread"); }
            catch (ArgumentException ex) { if (ex.Message == "thread") Interlocked.Increment(ref state); }
        });
        thread.Start();
        thread.Join();
        GC.Collect();
        if (state != 1) return 13;
        int status = Collection();
        if (status != 0) return status;
        if (!CollectDuringMultiWait(false)) return 16;
        if (!CollectDuringMultiWait(true)) return 17;
        Console.WriteLine("GC WaitAny and WaitAll OK");
        status = WinRT();
        if (status != 0) return status;
        status = Frame();
        if (status == 0) Console.WriteLine("PASS WindowsProbe");
        return status;
    }
}
