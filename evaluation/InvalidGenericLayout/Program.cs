using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Explicit)]
class Invalid<T>
{
    [FieldOffset(0)] public int Field;
    public static int Key() => 1;
}

sealed class Derived : Invalid<object>;

[StructLayout(LayoutKind.Explicit)]
sealed class Valid
{
    [FieldOffset(0)] public int Field;
}

static class Program
{
    static int entered;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Direct()
    {
        entered++;
        _ = new Invalid<int>();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ThroughBase<T>()
    {
        entered++;
        try
        {
            GC.KeepAlive(typeof(List<T>));
            GC.KeepAlive(new Derived());
        }
        catch (TypeLoadException) { entered++; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ClosedToken() => GC.KeepAlive(typeof(Invalid<object>));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void StaticCall() => GC.KeepAlive(Invalid<string>.Key());

    static void Verify(Action test)
    {
        try { test(); }
        catch (TypeLoadException)
        {
            if (entered != 0) throw new Exception("Invalid method body executed");
            return;
        }
        throw new Exception("Missing TypeLoadException");
    }

    static int Main()
    {
        Verify(Direct);
        Verify(ThroughBase<object>);
        Verify(ThroughBase<int>);
        Verify(ClosedToken);
        Verify(StaticCall);
        if (new Valid { Field = 42 }.Field != 42) throw new Exception("Explicit layout");
        Console.WriteLine("PASS invalid generic layout");
        return 100;
    }
}
