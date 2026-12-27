using System;
using System.Reflection;
using System.Runtime.CompilerServices;

// 32 independent value-type owners and 32 method arguments. The unused
// receiver is the only dimension a plain factory is allowed to forget.
static class Program
{
    private static readonly Factory[] Factories =
    {
        new Frame<T00>.Builder(), new Frame<T01>.Builder(), new Frame<T02>.Builder(), new Frame<T03>.Builder(),
        new Frame<T04>.Builder(), new Frame<T05>.Builder(), new Frame<T06>.Builder(), new Frame<T07>.Builder(),
        new Frame<T08>.Builder(), new Frame<T09>.Builder(), new Frame<T10>.Builder(), new Frame<T11>.Builder(),
        new Frame<T12>.Builder(), new Frame<T13>.Builder(), new Frame<T14>.Builder(), new Frame<T15>.Builder(),
        new Frame<T16>.Builder(), new Frame<T17>.Builder(), new Frame<T18>.Builder(), new Frame<T19>.Builder(),
        new Frame<T20>.Builder(), new Frame<T21>.Builder(), new Frame<T22>.Builder(), new Frame<T23>.Builder(),
        new Frame<T24>.Builder(), new Frame<T25>.Builder(), new Frame<T26>.Builder(), new Frame<T27>.Builder(),
        new Frame<T28>.Builder(), new Frame<T29>.Builder(), new Frame<T30>.Builder(), new Frame<T31>.Builder(),
    };

    private static void Main()
    {
        int checks = 0;
        checks += Run<T00>(); checks += Run<T01>(); checks += Run<T02>(); checks += Run<T03>();
        checks += Run<T04>(); checks += Run<T05>(); checks += Run<T06>(); checks += Run<T07>();
        checks += Run<T08>(); checks += Run<T09>(); checks += Run<T10>(); checks += Run<T11>();
        checks += Run<T12>(); checks += Run<T13>(); checks += Run<T14>(); checks += Run<T15>();
        checks += Run<T16>(); checks += Run<T17>(); checks += Run<T18>(); checks += Run<T19>();
        checks += Run<T20>(); checks += Run<T21>(); checks += Run<T22>(); checks += Run<T23>();
        checks += Run<T24>(); checks += Run<T25>(); checks += Run<T26>(); checks += Run<T27>();
        checks += Run<T28>(); checks += Run<T29>(); checks += Run<T30>(); checks += Run<T31>();

        // A virtual address load must retain this method and its original ABI.
        var request = new Request<T00>(7);
        foreach (var factory in Factories)
        {
            Func<Request<T00>, object?, object> make = factory.Make<T00>;
            if (make.Method.DeclaringType != factory.GetType() ||
                make.Method.GetGenericArguments()[0] != typeof(T00) ||
                !ReferenceEquals(((Product<T00>)make(request, null)).Value, request))
                throw new Exception("Delegate lost its target");
        }

        var a = typeof(Frame<T03>.Builder).GetMethod(nameof(Factory.Make))!.MakeGenericMethod(typeof(T01));
        var b = typeof(Frame<T14>.Builder).GetMethod(nameof(Factory.Make))!.MakeGenericMethod(typeof(T01));
        var slot = typeof(Factory).GetMethod(nameof(Factory.Make))!.MakeGenericMethod(typeof(T01));
        if (a == b || a.DeclaringType != Factories[3].GetType() || b.DeclaringType != Factories[14].GetType()
            || a.GetGenericMethodDefinition().DeclaringType != Factories[3].GetType()
            || b.GetBaseDefinition().DeclaringType != typeof(Factory))
            throw new Exception("Reflected method identities collapsed");
        var sample = new Request<T01>(9);
        var fromMethod = (Product<T01>)a.Invoke(Factories[3], [sample, null])!;
        var fromSlot = (Product<T01>)slot.Invoke(Factories[14], [sample, null])!;
        GC.Collect();
        if (!ReferenceEquals(fromMethod.Value, sample) || !ReferenceEquals(fromSlot.Value, sample))
            throw new Exception("Wrong argument after allocation");
        try
        {
            b.Invoke(Factories[14], [new Request<T01>(-1), null]);
            throw new Exception("The constructor did not throw");
        }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException)
        {
            Console.WriteLine("constructor exception");
        }

        if (!RejectNull(null!, sample) || !ReferenceEquals(Direct((Frame<T03>.Builder)Factories[3], sample).Value, sample))
            throw new Exception("Direct call or null receiver changed");
        if (Frame<T03>.Count != 32 || Frame<T14>.Count != 32)
            throw new Exception("Static owner state changed");
        MethodRuns.CheckException();
        AssignmentRunCases.Verify();
        Console.WriteLine(checks);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run<T>()
    {
        MethodRuns.Check<T>();
        var input = new Request<T>(2);
        int count = 0;
        foreach (var factory in Factories)
        {
            var value = (Product<T>)factory.Make(input, null);
            if (!ReferenceEquals(value.Value, input) || !ReferenceEquals(factory.Self(input), factory))
                throw new Exception("Wrong product or receiver");
            var owner = factory.ByOwner(input);
            if (owner.GetType().GetGenericArguments()[0] != factory.GetType().GetGenericArguments()[0])
                throw new Exception("Changed allocation identity");
            count++;
        }
        return count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Product<T01> Direct(Frame<T03>.Builder factory, Request<T01> input) =>
        (Product<T01>)factory.Make(input, null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RejectNull(Factory factory, Request<T01> input)
    {
        try { factory.Make(input, null); return false; }
        catch (NullReferenceException) { return true; }
    }
}

abstract class Factory
{
    public abstract object Make<T>(Request<T> input, object? state);
    public abstract object ByOwner<T>(Request<T> input);
    public abstract object Self<T>(Request<T> input);
}

static class Frame<TOwner>
{
    public static int Count;

    public sealed class Builder : Factory
    {
        public override object Make<T>(Request<T> input, object? state) => new Product<T>(input);
        public override object ByOwner<T>(Request<T> input) => new OwnerBox<TOwner>(input);
        public override object Self<T>(Request<T> input) => this;
    }
}

sealed class Request<T>(int value)
{
    public int Value => value;
}

sealed class Product<T>
{
    public readonly Request<T> Value;
    public Product(Request<T> input)
    {
        if (input.Value < 0) throw new InvalidOperationException();
        Value = input;
    }
}

sealed class OwnerBox<T>
{
    public readonly object Value;
    public OwnerBox(object item)
    {
        Frame<T>.Count++;
        Value = item;
    }
}

readonly struct T00 { } readonly struct T01 { } readonly struct T02 { } readonly struct T03 { }
readonly struct T04 { } readonly struct T05 { } readonly struct T06 { } readonly struct T07 { }
readonly struct T08 { } readonly struct T09 { } readonly struct T10 { } readonly struct T11 { }
readonly struct T12 { } readonly struct T13 { } readonly struct T14 { } readonly struct T15 { }
readonly struct T16 { } readonly struct T17 { } readonly struct T18 { } readonly struct T19 { }
readonly struct T20 { } readonly struct T21 { } readonly struct T22 { } readonly struct T23 { }
readonly struct T24 { } readonly struct T25 { } readonly struct T26 { } readonly struct T27 { }
readonly struct T28 { } readonly struct T29 { } readonly struct T30 { } readonly struct T31 { }
