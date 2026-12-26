using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

if (args.Length == 1 && args[0] == "--temporary-roots")
{
    TemporaryRoots.Released();
    return;
}

if (args.Length == 1 && args[0] == "--pressure")
{
    // Observe WindAOT's threshold before and after the live set is remeasured.
    var large = new byte[256 * 1024];
    large[0] = 19;
    int before = GC.CollectionCount(0);
    GC.AddMemoryPressure(1);
    int first = GC.CollectionCount(0);
    GC.RemoveMemoryPressure(1);
    GC.AddMemoryPressure(1);
    int second = GC.CollectionCount(0);
    GC.RemoveMemoryPressure(1);
    Console.WriteLine(first - before);
    Console.WriteLine(second - first);
    Console.WriteLine(large[0]);
    return;
}

var guid = new Guid("705f44ad-b0a8-4813-be16-284bfb73e8f0");
Console.WriteLine(guid.ToString("N"));
Console.WriteLine(Guid.NewGuid() != Guid.Empty);
Console.WriteLine(Stopwatch.GetTimestamp() > 0 && Stopwatch.Frequency > 0);
Console.WriteLine(TimeProvider.System.GetElapsedTime(0, Stopwatch.Frequency).Ticks);
var module = NativeLibrary.Load("kernel32.dll");
var proc = Marshal.GetDelegateForFunctionPointer<QueryProcess>(NativeLibrary.GetExport(module,"GetCurrentProcessId"));
Console.WriteLine(proc() != 0);
NativeLibrary.Free(module);
var handle = new Buffer(128);
bool success = false;
handle.DangerousAddRef(ref success);
handle.Dispose();
Console.WriteLine(handle.IsClosed);
handle.DangerousRelease();
Console.WriteLine(handle.IsClosed);
Console.WriteLine(Buffer.Freed);
var gc = GCHandle.Alloc("UTF8_test");
nint raw = GCHandle.ToIntPtr(gc);
GC.Collect();
Console.WriteLine((string)GCHandle.FromIntPtr(raw).Target!);
var ptr = Marshal.StringToCoTaskMemUTF8((string)gc.Target!);
Console.WriteLine(Marshal.PtrToStringUTF8(ptr));
Marshal.FreeCoTaskMem(ptr);
gc.Free();
var table = new ConditionalWeakTable<object,string>();
var key = new object();
table.Add(key, "hello");
var weak = new WeakReference<object>(key);
GC.Collect();
Console.WriteLine(weak.TryGetTarget(out var item) && table.TryGetValue(item, out var found) && found == "hello");
Console.WriteLine(table.Remove(key));
var obj = new Receiver(4);
Action<int>? f = obj.Write;
f += Print;
f += Print;
f -= Print;
f!(7);
foreach (var fn in Delegate.EnumerateInvocationList(f)) fn(1);
Console.WriteLine(f.GetInvocationList().Length);
AllocationCounts.Check();
TemporaryRoots.Check();
static void Print(int v) => Console.WriteLine(-v);
delegate uint QueryProcess();
readonly struct Receiver(int v)
{
    internal void Write(int a) => Console.WriteLine(v+a);
}
sealed class Buffer : SafeHandle
{
    internal static int Freed;
    public Buffer(int n) : base(0,true) => SetHandle(Marshal.AllocHGlobal(n));
    public override bool IsInvalid => handle == 0;
    protected override bool ReleaseHandle()
    {
        Marshal.FreeHGlobal(handle);
        ++Freed;
        return true;
    }
}
