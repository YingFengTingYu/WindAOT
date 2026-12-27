using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

static class Program
{
    // Keep the application and the AOT image on the same side of the guard.
    [FeatureGuard(typeof(RequiresDynamicCodeAttribute))]
    private static bool OptionalFeature => false;

    static int ticks;
    static int DeadBody(int value) => value - 100;
    static bool DeadFilter() => true;
    static void DeadFinally() => ++ticks;
    static int MixedBody(int value) => value - 99;
    static bool LiveFilter(int value) { ticks += 3; return value == 2; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Guarded(int value)
    {
        if (!OptionalFeature) return value + 10;
        try
        {
            try { return DeadBody(value); }
            catch (InvalidOperationException) when (DeadFilter()) { return -10; }
            catch (Exception) { return -20; }
        }
        finally { DeadFinally(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Around(int value)
    {
        if (OptionalFeature)
        {
            try { value = DeadBody(value); }
            finally { DeadFinally(); }
        }
        return value + 20;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Mixed(int value)
    {
        if (OptionalFeature)
        {
            try { return MixedBody(value); }
            catch (Exception) { return -1; }
        }
        try
        {
            if (value != 0) throw new InvalidOperationException();
            return 30;
        }
        catch (InvalidOperationException) when (LiveFilter(value)) { return 32; }
        catch (Exception) { return 31; }
        finally { ticks += 10; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Joined(int value)
    {
        if (value == 0 && !OptionalFeature) return 40;
        try
        {
            try
            {
                if (value == 1) goto Done;
                throw new InvalidOperationException();
            }
            finally { ticks += 100; }
        }
        catch (InvalidOperationException) { value = 42; }
        finally { ticks += 1000; }
    Done:
        return value;
    }

    // Roslyn wraps an iterator with a finally in a fault clause. Its live
    // cleanup must run exactly once when MoveNext throws.
    static IEnumerable<int> Items()
    {
        try
        {
            yield return 17;
            throw new InvalidOperationException();
        }
        finally { ticks += 10000; }
    }

    static void LiveIterator()
    {
        using var it = Items().GetEnumerator();
        if (!it.MoveNext() || it.Current != 17) throw new Exception();
        try { it.MoveNext(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected iterator failure");
    }

    static void Main()
    {
        Console.WriteLine(Guarded(1));
        Console.WriteLine(Around(2));
        for (int value = 0; value < 3; ++value)
        {
            Console.WriteLine(Mixed(value));
            Console.WriteLine(Joined(value));
        }
        LiveIterator();
        if (ticks != 12236) throw new Exception("Filter or finally changed");
        Console.WriteLine(ticks);
    }
}
