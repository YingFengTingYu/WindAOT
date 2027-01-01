using System;
using System.Runtime.InteropServices;

// Ordinary net11.0. AppKit owns the event loop and invokes this managed
// function pointer from the native button's target/action.
static unsafe class Counter
{
    static int count, mainThread;

    [UnmanagedCallersOnly]
    static int Next() => Environment.CurrentManagedThreadId == mainThread ? ++count : -1;

    [DllImport("__Internal")]
    static extern int RunCounter(delegate* unmanaged<int> next, int verify);

    static int Main(string[] args)
    {
        mainThread = Environment.CurrentManagedThreadId;
        bool verify = args is ["--check-ui"];
        int result = RunCounter(&Next, verify ? 1 : 0);
        if (result != 0 || !verify) return result;
        if (count != 2) return 2;
        Console.WriteLine("PASS AppKit counter");
        return 0;
    }
}
