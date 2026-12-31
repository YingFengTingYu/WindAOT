using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private abstract class Base { public abstract int Read(); }
    private sealed class Derived : Base { public override int Read() => 31; }
    private sealed class Activated { public Activated() { } }
    private sealed class Late { public int Read() => 7; }
    private sealed class Absent { }
    private sealed class Unreachable { }
    private static object? sink;
    private static int count;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? Touch(object? value)
    {
        count++;
        if (value is int) throw new ArgumentException();
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Inspect(object? value)
    {
        if (Touch(value) is Absent) sink = new Unreachable();
        if (value is Base b) return b.Read();
        if (value is Activated) return 12;
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Factory(bool direct) =>
        direct ? new Derived() : Activator.CreateInstance(typeof(Activated))!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SameBody(object? value)
    {
        if (value is Late l) return l.Read();
        return value == null ? SameBody(new Late()) : -1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Present(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public) != null;

    private static int Main()
    {
        if (Inspect(null) != 0 || sink != null) return 1;
        if (Inspect(Factory(true)) != 31 || Inspect(Factory(false)) != 12) return 2;
        try { Inspect(42); return 3; }
        catch (ArgumentException) { }
        if (count != 4) return 4;
        if (SameBody(null) != 7) return 5;
        if (Present(typeof(Program), nameof(Unreachable))) return 6;
        Console.WriteLine("Conditional type tests passed");
        return 100;
    }
}
