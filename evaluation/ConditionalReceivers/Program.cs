using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private sealed class Hidden { }
    private sealed class Missing
    {
        public Type Inspect(int x) => typeof(Hidden);
    }

    private abstract class Parent
    {
        public int Read(int value) => value + 7;
        public virtual int Compute() => 17;
    }
    private sealed class Inherited : Parent { }
    private sealed class Override : Parent
    {
        public override int Compute() => 19;
    }
    private sealed class Activated
    {
        public int Read() => 23;
    }

    private static int trace;
    private static object source = new object[1];
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Missing? Receiver() { trace = trace * 10 + 1; return source as Missing; }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Argument() { trace = trace * 10 + 2; return 7; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Read(Parent instance) => instance.Read(4) + instance.Compute();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Parent Create(bool inherited) => inherited ? new Inherited() : new Override();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int FromReflection(Activated instance) => instance.Read();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Activated CreateByReflection() => (Activated)Activator.CreateInstance(typeof(Activated))!;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Present(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public) != null;

    private static int Main()
    {
        try
        {
            Receiver()!.Inspect(Argument());
            return 1;
        }
        catch (NullReferenceException) { }
        if (trace != 12) return 2;
        if (Read(Create(true)) != 28 || Read(Create(false)) != 30) return 3;
        if (FromReflection(CreateByReflection()) != 23) return 4;
        if (Present(typeof(Program), nameof(Hidden))) return 5;
        Console.WriteLine("Conditional receivers passed");
        return 100;
    }
}
