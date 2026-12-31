using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private enum State { Idle, Ready }
    private sealed class UnusedNumber { }
    private sealed class UnusedEnum { }
    private sealed class UnusedGuard { }
    private sealed class Reachable { }
    private sealed class Switch
    {
        public bool Enabled => false;
    }
    private interface IOption { static virtual bool Active() => false; }
    private sealed class Custom : IOption { static bool IOption.Active() => true; }
    private sealed class Standard : IOption { }
    private static int Choose<T>() where T : IOption
    {
        if (T.Active()) return 12;
        return 13;
    }
    private static Switch? current = null;
    private static int changes;
    private static int Value() => 301;
    private static int Forward() => Value();
    private static State Read() => State.Ready;
    private static bool Disabled() => false;
    private static bool Guard() => current!.Enabled || Disabled();
    private static int Ignore(int argument) => 4;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Opaque() => false;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Present(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public) != null;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Compare(int value) => value == Ignore(2) ? 31 : 23;
    private static bool ChangesState() { changes++; return false; }
    private static bool WithFinally()
    {
        try { return false; }
        finally { changes++; }
    }

    private static int Main()
    {
        if (Choose<Custom>() != 12 || Choose<Standard>() != 13) return 8;
        if (Forward() == -10) Activator.CreateInstance(typeof(UnusedNumber));
        if (Read() == State.Idle) Activator.CreateInstance(typeof(UnusedEnum));
        try
        {
            if (Guard()) Activator.CreateInstance(typeof(UnusedGuard));
            return 1;
        }
        catch (NullReferenceException) { }
        if (ChangesState() || WithFinally() || changes != 2) return 2;
        if (Compare(4) != 31 || Compare(2) != 23) return 3;
        if (Opaque()) Activator.CreateInstance(typeof(Reachable));
        if (!Present(typeof(Program), nameof(Reachable))) return 4;
        if (Present(typeof(Program), nameof(UnusedNumber))) return 5;
        if (Present(typeof(Program), nameof(UnusedEnum))) return 6;
        if (Present(typeof(Program), nameof(UnusedGuard))) return 7;
        Console.WriteLine("Branch constants passed");
        return 100;
    }
}
