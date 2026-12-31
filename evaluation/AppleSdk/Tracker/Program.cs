using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ObjectiveC;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("macos")]

[ObjectiveCTrackedType]
unsafe class Peer
{
    public nint* Memory;
    public static int Finished;
    ~Peer()
    {
        if (Memory != null)
            Finished = Memory[0] == -1 && Memory[1] == 3 ? 1 : -1;
    }
}

sealed class Derived : Peer { }

internal static unsafe class Program
{
    [DllImport("__Internal")]
    static extern nint tracker_callback(int index);
    [DllImport("__Internal")]
    static extern nint tracker_invoke(delegate* unmanaged<void> callback);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern nint Send(nint receiver, nint selector);

    static GCHandle handle;
    static int unwound;
    private delegate void Callback();

    static delegate* unmanaged<nint, void> Propagate(Exception exception, RuntimeMethodHandle method, out nint context)
    {
        context = exception is ApplicationException ? 314 : -1;
        return (delegate* unmanaged<nint, void>)tracker_callback(4);
    }

    [UnmanagedCallersOnly]
    static void Throw() => ThrowManaged();

    static void ThrowManaged()
    {
        try { throw new ApplicationException(); }
        finally { unwound++; }
    }

    static void Track()
    {
        var peer = new Derived();
        var memory = ObjectiveCMarshal.GetOrCreateReferenceTrackingMemory(peer);
        handle = ObjectiveCMarshal.CreateReferenceTrackingHandle(peer, out var again);
        if (memory.Length != 2 || memory != again || memory[0] != 0 || memory[1] != 0)
            throw new InvalidOperationException("Expected two shared zeroed words per peer.");
        fixed (nint* address = memory) peer.Memory = address;
        memory[0] = 3;
        if (!ReferenceEquals(handle.Target, peer))
            throw new InvalidOperationException("Incorrect tracking handle target.");
    }

    static int Main()
    {
        try { ObjectiveCMarshal.GetOrCreateReferenceTrackingMemory(new Peer()); return 1; }
        catch (InvalidOperationException) { }
        ObjectiveCMarshal.Initialize((delegate* unmanaged<void>)tracker_callback(0),
            (delegate* unmanaged<nint, int>)tracker_callback(1),
            (delegate* unmanaged<nint, void>)tracker_callback(2), Propagate);
        try { ObjectiveCMarshal.GetOrCreateReferenceTrackingMemory(new object()); return 2; }
        catch (InvalidOperationException) { }

        // A separate stack avoids conservative references from the creating frame.
        var worker = new Thread(Track);
        worker.Start();
        worker.Join();
        for (int i = 0; i < 12 && Peer.Finished == 0; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        handle.Free();
        if (Peer.Finished != 1) return 3;
        Console.WriteLine("Objective-C reference tracking passed");

        ObjectiveCMarshal.SetMessageSendCallback(ObjectiveCMarshal.MessageSendFunction.MsgSend, tracker_callback(3));
        if (Send(0, 0) != 42) return 4;
        var pending = new InvalidOperationException();
        ObjectiveCMarshal.SetMessageSendPendingException(pending);
        try { Send(0, 0); return 5; }
        catch (InvalidOperationException e) { if (!ReferenceEquals(e, pending)) return 6; }
        if (Send(0, 0) != 42) return 7;
        Console.WriteLine("Objective-C message dispatch passed");

        if (tracker_invoke(&Throw) != 314) return 8;
        Callback callback = ThrowManaged;
        var entry = (delegate* unmanaged<void>)Marshal.GetFunctionPointerForDelegate(callback);
        if (tracker_invoke(entry) != 314 || unwound != 2) return 9;
        GC.KeepAlive(callback);
        Console.WriteLine("Reverse P/Invoke propagation passed");
        return 0;
    }
}
