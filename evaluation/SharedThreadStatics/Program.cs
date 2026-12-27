using System;
using System.Runtime.CompilerServices;
using System.Threading;

sealed class Left;
sealed class Right;
sealed class Fault;
sealed class Payload(int value)
{
    public readonly int Value = value;
}

struct Bucket
{
    public Payload? Item;
}

static class Local<T> where T : class
{
    [ThreadStatic] static Payload? current;
    [ThreadStatic] static Bucket[]? buckets;
    [ThreadStatic] static int counter;
    [ThreadStatic] static T? typed;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Payload? Read() => current;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Write(Payload value) => current = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ref Payload? Address() => ref current;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Bucket[]? Buckets() => buckets;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetBuckets(Bucket[] value) => buckets = value;

    // Native TLS, a dependent field type and an address-taken method.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Next() => ++counter;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T? Exchange(T value)
    {
        T? old = typed;
        typed = value;
        return old;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<Payload?> Bind() => Read;
}

static class Count
{
    internal static int Initializations;
}

static class Initialized<T>
{
    [ThreadStatic] internal static Payload? Value;

    static Initialized()
    {
        ++Count.Initializations;
        Value = new Payload(73);
        if (typeof(T) == typeof(Fault))
            throw new InvalidOperationException("expected");
    }
}

static class Program
{
    static bool workerDone;

    // Use a separate generic caller, so this tests the field's own initializer
    // guard and a method-context table in addition to Local<T>'s class table.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Payload? ReadInitialized<T>() => Initialized<T>.Value;

    static void CheckFailure()
    {
        try { _ = ReadInitialized<Fault>(); }
        catch (TypeInitializationException) { return; }
        throw new Exception("Failed initializer exposed its partial write.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Write(int n)
    {
        if (Local<Left>.Read() != null || Local<Right>.Read() != null
            || Local<Left>.Buckets() != null || Local<Right>.Buckets() != null)
            throw new Exception("A new thread inherited an existing cell.");
        Local<Left>.Write(new Payload(n));
        Local<Right>.Write(new Payload(n + 1));
        ref Payload? left = ref Local<Left>.Address();
        ref Payload? right = ref Local<Right>.Address();
        if (left!.Value != n || right!.Value != n + 1)
            throw new Exception("The address does not name the stored cell.");
        left = new Payload(n + 2);
        if (Local<Left>.Read()!.Value != n + 2 || right.Value != n + 1)
            throw new Exception("A managed pointer crossed a closed owner.");
        right = new Payload(n + 3);
        Local<Left>.SetBuckets([new Bucket { Item = new Payload(n + 4) }]);
        Local<Right>.SetBuckets([new Bucket { Item = new Payload(n + 5) }]);
        var first = new Left();
        var second = new Right();
        if (Local<Left>.Next() != 1 || Local<Right>.Next() != 1
            || Local<Left>.Exchange(first) != null || Local<Right>.Exchange(second) != null
            || !ReferenceEquals(Local<Left>.Exchange(new Left()), first)
            || !ReferenceEquals(Local<Right>.Exchange(new Right()), second))
            throw new Exception("A fallback used another thread or owner.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check(int n)
    {
        GC.Collect();
        if (Local<Left>.Read()!.Value != n + 2 || Local<Right>.Read()!.Value != n + 3
            || Local<Left>.Bind()()!.Value != n + 2 || Local<Right>.Bind()()!.Value != n + 3
            || Local<Left>.Buckets()![0].Item!.Value != n + 4
            || Local<Right>.Buckets()![0].Item!.Value != n + 5)
            throw new Exception("A cell changed across a collection or a thread switch.");
    }

    static void Worker()
    {
        if (ReadInitialized<Left>() != null)
            throw new Exception("A successful initializer ran twice or shared a cell.");
        CheckFailure();
        Write(100);
        Check(100);
        workerDone = true;
    }

    static void Main()
    {
        if (ReadInitialized<Left>()!.Value != 73)
            throw new Exception("Initializer did not write the first thread's cell.");
        CheckFailure();
        CheckFailure();
        Write(10);
        var thread = new Thread(Worker);
        thread.Start();
        thread.Join();
        Check(10);
        if (!workerDone || Count.Initializations != 2 || ReadInitialized<Left>()!.Value != 73
            || Local<Left>.Next() != 2 || Local<Right>.Next() != 2)
            throw new Exception("Unexpected initializer or native TLS state.");
        Console.WriteLine("Shared thread statics passed");
    }
}
