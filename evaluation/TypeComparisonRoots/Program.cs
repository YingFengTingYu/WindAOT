using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private sealed class ComparedOnly { }
    private sealed class Unseen { }
    private sealed class Unreachable { }
    private sealed class Token { }
    private sealed class Serialized { }
    private sealed class Declared { }
    private class Parent { }
    private sealed class Derived : Parent { }
    private sealed class Named { }
    private sealed class EnumArm { }
    private struct Other { }
    private enum Flag { Zero }
    private sealed class PayloadAttribute : Attribute
    {
        public Type Payload { get; }
        public PayloadAttribute(Type type) => Payload = type;
    }
    [Payload(typeof(Serialized))]
    private sealed class Carrier
    {
        public Declared? Field = null;
    }
    private static object? sink;
    private static int reads;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? GetTypeValue(Type? t) { reads++; return t; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Present(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public) != null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Identify(Type? type)
    {
        if (GetTypeValue(type) == typeof(Unseen))
        {
            sink = new Unseen();
            sink = new Unreachable();
        }
        if (type == typeof(Token)) return 1;
        if (type == typeof(Serialized)) return 2;
        if (type == typeof(Declared)) return 3;
        if (type == typeof(Parent)) return 4;
        if (type == typeof(Named)) return 5;
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CompareInstance(object value)
    {
        if (typeof(Unseen) == value.GetType()) sink = new Unreachable();
        return value.GetType() == typeof(Derived);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type FromToken() => typeof(Token);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReferenceTest<T>()
    {
        if (typeof(T).IsEnum) sink = new EnumArm();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Classify<T>()
    {
        if (typeof(T) == typeof(Other)) return 3;
        if (typeof(T).IsEnum) return 2;
        return typeof(T).IsValueType ? 1 : 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Match<T>()
    {
        if (typeof(Flag) == typeof(T)) return 1;
        if (typeof(T) == typeof(int)) return 2;
        if (typeof(T) == typeof(string)) return 3;
        if (typeof(string[]) == typeof(T)) return 4;
        return 0;
    }

    private static int Main()
    {
        ReferenceTest<string>();
        ReferenceTest<object[]>();
        if (Classify<int>() != 1 || Classify<Flag>() != 2) return 20;
        if (Match<Flag>() != 1 || Match<int>() != 2 || Match<string>() != 3
            || Match<string[]>() != 4 || Match<object>() != 0) return 23;
        if (Present(typeof(Program), nameof(EnumArm))) return 21;
        if (Present(typeof(Program), nameof(Other))) return 22;
        if (Identify(null) != 0 || Identify(FromToken()) != 1) return 11;
        var carrier = typeof(Carrier);
        if (Identify(carrier.GetCustomAttribute<PayloadAttribute>()!.Payload) != 2) return 12;
        if (Identify(carrier.GetField(nameof(Carrier.Field))!.FieldType) != 3) return 13;
        var derived = new Derived();
        if (Identify(derived.GetType().BaseType) != 4 || !CompareInstance(derived)) return 14;
        if (Identify(typeof(Program).GetNestedType(nameof(Named), BindingFlags.NonPublic)) != 5) return 15;
        try { CompareInstance(null!); return 16; }
        catch (NullReferenceException) { }
        if (reads != 6 || sink != null) return 17;
        Console.WriteLine(GetTypeValue(null) == typeof(ComparedOnly));
        if (Present(typeof(Program), nameof(ComparedOnly))) return 18;
        if (Present(typeof(Program), nameof(Unreachable))) return 19;
        Console.WriteLine("Type comparisons passed");
        return 100;
    }
}
