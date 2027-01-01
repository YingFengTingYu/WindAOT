using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Run with and without -p:DynamicReceiver=true. The latter observes the
// result of repeated tests on one instance as its implementation changes.
object?[] items = [new A(), new A(), null, new B(), new B(), new C(), new A(), new B()];
object?[] arrays = [new A[0], new A[1], null, new B[0], new B[1], new C[1], new A[3], new B[2]];
// First exercise the same sites concurrently, varying both the first
// receiver and its answer. No managed reference may bleed across calls.
var workers = new Thread[4];
using var ready = new ManualResetEventSlim();
for (int i = 0; i < workers.Length; ++i)
{
    int start = i;
    workers[i] = new Thread(() =>
    {
        object?[] values = [new A(), new B(), new C(), null, new B()];
        ready.Wait();
        CheckRotated(values, start);
    });
    workers[i].Start();
}
ready.Set();
foreach (var worker in workers) worker.Join();
CheckCollections([new List<Point>(), new Point[1], null, new List<int>(), new A()]);
object strings = new List<string>(), objects = new List<object>();
for (int i = 0; i < 128; ++i)
{
    Check(items);
    CheckArrays(arrays);
    if (!Match<string>(strings) || Match<object>(strings)
        || !Match<object>(objects) || Match<string>(objects))
        throw new Exception("Shared generic type test changed target");
}
#if DYNAMIC_RECEIVER
var receiver = new Alternating();
CheckDynamic(receiver);
if (receiver.Calls != 64) throw new Exception("Skipped dynamic interface callback");
#endif
Console.WriteLine("Type tests passed");

[MethodImpl(MethodImplOptions.NoInlining)]
static bool Match<T>(object value)
{
    // A single shared generic body can test multiple target types.
    int hits = 0;
    for (int i = 0; i < 16; ++i)
        if (value is ICollection<T>) ++hits;
    if (hits != 0 && hits != 16) throw new Exception("Inconsistent type test");
    return hits == 16;
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void CheckCollections(object?[] items)
{
    // A closed generic interface can live inside a packed type-info array.
    for (int i = 0; i < items.Length * 128; ++i)
        if ((items[i % items.Length] is ICollection<Point>) != (i % items.Length < 2))
            throw new Exception("Generic collection test");
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void CheckRotated(object?[] objects, int start)
{
    for (int i = start; i < start + 50000; ++i)
    {
        int index = i % objects.Length;
        var actual = objects[index] as ITag;
        if (!ReferenceEquals(actual, index is 0 or 2 ? objects[index] : null))
            throw new Exception("Concurrent type check");
    }
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void Check(object?[] objects)
{
    for (int i = 0; i < objects.Length; ++i)
    {
        var actual = objects[i] as ITag;
        if (!ReferenceEquals(actual, i is 0 or 1 or 5 or 6 ? objects[i] : null))
            throw new Exception("Wrong interface object");
    }
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void CheckArrays(object?[] objects)
{
    for (int i = 0; i < objects.Length; ++i)
    {
        var actual = objects[i] as ITag[];
        if (!ReferenceEquals(actual, i is 0 or 1 or 5 or 6 ? objects[i] : null))
            throw new Exception("Wrong array object");
    }
}

#if DYNAMIC_RECEIVER
[MethodImpl(MethodImplOptions.NoInlining)]
static void CheckDynamic(object receiver)
{
    for (int i = 0; i < 64; ++i)
        if ((receiver is ITag) != (i % 2 == 0))
            throw new Exception("Cached dynamic interface test");
}

sealed class Alternating : IDynamicInterfaceCastable
{
    public int Calls;
    public bool IsInterfaceImplemented(RuntimeTypeHandle type, bool throwIfNotImplemented) =>
        type.Equals(typeof(ITag).TypeHandle) && Calls++ % 2 == 0;
    public RuntimeTypeHandle GetInterfaceImplementation(RuntimeTypeHandle type) => throw new NotSupportedException();
}
#endif
interface ITag { }
readonly record struct Point(int X, int Y);
sealed class A : ITag { }
sealed class B { }
sealed class C : ITag { }
