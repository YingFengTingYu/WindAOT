using System;
using System.Buffers;
using System.Runtime.CompilerServices;

enum Code : byte { Zero }
enum State : int { Zero }
sealed class Left;
sealed class Right;

static class Probe<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Primitive() => typeof(T).IsPrimitive;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool NotBoolean() => typeof(T) != typeof(bool);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsInt() => typeof(int) == typeof(T);

    // Other Type consumers and comparisons with two placeholders stay conservative.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Enum() => typeof(T).IsEnum;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Same<U>() => typeof(T) == typeof(U);
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool UseRaw<T>() => typeof(T).IsPrimitive && typeof(T) != typeof(bool);

    static void Check<T>(bool primitive, bool isBoolean, bool isInt, bool isEnum)
    {
        if (Probe<T>.Primitive() != primitive || Probe<T>.NotBoolean() == isBoolean
            || Probe<T>.IsInt() != isInt || Probe<T>.Enum() != isEnum
            || UseRaw<T>() != (primitive && !isBoolean))
            throw new Exception("A generic type query used a placeholder.");
    }

    static void Main()
    {
        Check<byte>(true, false, false, false);
        Check<Code>(false, false, false, true);
        Check<int>(true, false, true, false);
        Check<State>(false, false, false, true);
        Check<bool>(true, true, false, false);
        Check<string>(false, false, false, false);
        Check<Left>(false, false, false, false);
        Check<Right>(false, false, false, false);
        Check<Right[]>(false, false, false, false);
        if (Probe<Left>.Same<Right>() || !Probe<Left>.Same<Left>()
            || Probe<State>.Same<int>() || !Probe<int>.Same<int>())
            throw new Exception("Two real types collapsed to one placeholder.");

        // Exercise the CoreLib form of the same predicate and actual TLS buckets.
        CheckPool<Left>();
        CheckPool<Right>();
        CheckPool<byte>();
        CheckPool<Code>();
        CheckPool<int>();
        CheckPool<State>();
        Console.WriteLine("Shared type queries passed");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckPool<T>()
    {
        var pool = ArrayPool<T>.Shared;
        if (pool.Rent(0).GetType() != typeof(T[]))
            throw new Exception("An empty rental crossed element types.");
        for (int pass = 0; pass < 2; pass++)
        {
            T[] rented = pool.Rent(3);
            if (rented.Length < 3 || rented.GetType() != typeof(T[]))
                throw new Exception("A rental crossed element types.");
            pool.Return(rented, clearArray: true);
        }
    }
}
