using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ClosureCases;

internal abstract class Visitor
{
    public abstract int Visit<T>(T value);
}

internal sealed class Tag { }

internal static class Family<TOwner>
{
    internal sealed class Inner<TSlot> : Visitor
    {
        private readonly int _bias;
        public Inner(int bias) => _bias = bias;

        // Neither enclosing type parameter affects this method's IL.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override int Visit<T>(T value) => _bias + (value is null ? -1 : 2);
    }
}

internal interface ISource<out T> { T Read(); }
internal interface ISink<in T> { int Measure(T item); }
internal sealed class TextSource : ISource<string> { public string Read() => "abc"; }
internal sealed class AnySink : ISink<object>
{
    public int Measure(object item) => item is string text ? text.Length : -1;
}

internal static class Samples
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int Select(int value) => value + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int Select(string value) => value.Length + 6;

    internal static int Select(long value) => -2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static T Echo<T>(T value) => value;
}

internal static class Catalog
{
    public static int Listed(int value) => value + 99;
}

internal static class Service
{
    public static int InvokeOnly() => 73;
}

// Referred to by its assembly-qualified string only.
internal sealed class NameOnly
{
    private NameOnly() { }
    internal static int Unused() => -3;
}

// Neither receiver construction nor any method calls target these definitions.
internal sealed class Dormant : Visitor
{
    public override int Visit<T>(T value) => -4;
}

internal static class Unreachable
{
    internal static int Never() => -5;
}

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Walk(Visitor visitor) =>
        visitor.Visit(1) + visitor.Visit("text") + visitor.Visit<object?>(null) + visitor.Visit(2);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Transfer(ISource<object> source, ISink<string> sink) =>
        source.Read() is string text ? sink.Measure(text) : -1;

    private static void Main()
    {
        if (Walk(new Family<string>.Inner<byte>(1)) != 9 ||
            Walk(new Family<Tag>.Inner<byte>(2)) != 13 ||
            Walk(new Family<int>.Inner<byte>(3)) != 17 ||
            Walk(new Family<int>.Inner<long>(4)) != 21)
            throw new InvalidOperationException("generic virtual dispatch");
        Console.WriteLine("generic virtual dispatch");

        ISource<string> source = new TextSource();
        ISink<object> sink = new AnySink();
        if (Transfer(source, sink) != 3 ||
            Samples.Select(Samples.Echo(7)) != 8 || Samples.Echo(5) != 5 ||
            Samples.Select(Samples.Echo("ab")) != 8)
            throw new InvalidOperationException("variance and overloads");
        Console.WriteLine("variance and overloads");

        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Static;
        MethodInfo[] listed = typeof(Catalog).GetMethods(flags);
        if (listed.Length != 1 || listed[0].Name != "Listed")
            throw new InvalidOperationException("member listing");
        MethodInfo? called = typeof(Service).GetMethod("InvokeOnly", flags);
        if (called?.Invoke(null, null) is not int result || result != 73)
            throw new InvalidOperationException("reflection invocation");
        if (Type.GetType("ClosureCases.NameOnly, ClosureCases")?.Name != "NameOnly")
            throw new InvalidOperationException("type lookup");
        Console.WriteLine("listing, invocation and type lookup");
    }
}
