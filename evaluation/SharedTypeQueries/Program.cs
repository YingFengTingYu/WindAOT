using System;
using System.Buffers;
using System.Runtime.CompilerServices;

enum Code : byte { Zero }
enum State : int { Zero }
sealed class Left;
sealed class Right;
sealed class Envelope<T>;
interface ITag;
abstract class Outer { public sealed class Entry; }
namespace Other { sealed class Left; }

interface IToken { bool Matches(object value); }
readonly struct Token<T> : IToken
{
    public bool Matches(object value) => Matcher<T>.Matches(value);
}

static class Matcher<T>
{
    public static bool Matches(object value) => value is T;
}

static class Probe<T>
{
    public static bool IsToken(object value) => value is Token<T>;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Primitive() => typeof(T).IsPrimitive;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool NotBoolean() => typeof(T) != typeof(bool);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsInt() => typeof(int) == typeof(T);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Enum() => typeof(T).IsEnum;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Type Identity() => typeof(T);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string? FullName() => typeof(T).FullName;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string? Namespace() => typeof(T).Namespace;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Name() => typeof(T).Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string? Qualified() => typeof(T).AssemblyQualifiedName;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Flags() =>
        (typeof(T).IsArray ? 1 : 0) | (typeof(T).IsSZArray ? 2 : 0) |
        (typeof(T).IsClass ? 4 : 0) | (typeof(T).IsSealed ? 8 : 0) | (typeof(T).IsInterface ? 16 : 0) |
        (typeof(T).IsNested ? 32 : 0) | (typeof(T).IsAbstract ? 64 : 0) |
        (typeof(T).IsGenericType ? 128 : 0) | (typeof(T).IsConstructedGenericType ? 256 : 0) |
        (typeof(T).IsGenericTypeDefinition ? 512 : 0) | (typeof(T).ContainsGenericParameters ? 1024 : 0);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Same<U>() => typeof(T) == typeof(U);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Different<U>() => typeof(U) != typeof(T);
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool UseRaw<T>() => typeof(T).IsPrimitive && typeof(T) != typeof(bool);

    static void Check<T>(Type real, bool primitive, bool isBoolean, bool isInt, bool isEnum)
    {
        if (Probe<T>.Primitive() != primitive || Probe<T>.NotBoolean() == isBoolean
            || Probe<T>.IsInt() != isInt || Probe<T>.Enum() != isEnum
            || !ReferenceEquals(Probe<T>.Identity(), real) || Probe<T>.FullName() != real.FullName
            || Probe<T>.Name() != real.Name || Probe<T>.Namespace() != real.Namespace
            || Probe<T>.Qualified() != real.AssemblyQualifiedName
            || UseRaw<T>() != (primitive && !isBoolean))
            throw new Exception("A generic type query used a placeholder.");
        Console.WriteLine(Probe<T>.Flags());
        Console.WriteLine(Probe<T>.FullName());
    }

    static void Main()
    {
        Check<byte>(typeof(byte), true, false, false, false);
        Check<Code>(typeof(Code), false, false, false, true);
        Check<int>(typeof(int), true, false, true, false);
        Check<State>(typeof(State), false, false, false, true);
        Check<bool>(typeof(bool), true, true, false, false);
        Check<string>(typeof(string), false, false, false, false);
        Check<Left>(typeof(Left), false, false, false, false);
        Check<Right>(typeof(Right), false, false, false, false);
        Check<Right[]>(typeof(Right[]), false, false, false, false);
        Check<Other.Left>(typeof(Other.Left), false, false, false, false);
        Check<Envelope<Left>>(typeof(Envelope<Left>), false, false, false, false);
        Check<ITag>(typeof(ITag), false, false, false, false);
        Check<Outer>(typeof(Outer), false, false, false, false);
        Check<Outer.Entry>(typeof(Outer.Entry), false, false, false, false);
        if (Probe<Left>.Same<Right>() || !Probe<Left>.Same<Left>()
            || Probe<Left>.Same<Other.Left>() || !Probe<Left>.Different<Other.Left>()
            || Probe<State>.Same<int>() || !Probe<int>.Same<int>()
            || !Probe<Left>.Different<Right>() || Probe<Left>.Different<Left>()
            || !Probe<State>.Different<int>() || Probe<int>.Different<int>())
            throw new Exception("Two real types collapsed to one placeholder.");

        // Probe<Right> uses the same dictionary layout without calling IsToken.
        // Its slot first constructs Token<Right> during planning. The boxed
        // interface call forwards to a separate class dictionary.
        IToken token = new Token<Left>();
        if (!Probe<Left>.IsToken(token) || Probe<string>.IsToken(token)
            || !token.Matches(new Left()) || token.Matches(new Right()))
            throw new Exception("A nested value-type token lost its real argument.");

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
