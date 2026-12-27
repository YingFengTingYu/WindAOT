using System.Reflection;

namespace BindingSignatures;

// A native method array larger than 32 KiB exercises both direct and packed
// references to parameter, method-attribute and return-attribute tables.
internal static class MethodTableCases
{
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.ReturnValue | AttributeTargets.Parameter)]
    private sealed class PositionAttribute(int value) : Attribute
    {
        public int Value => value;
    }

    private sealed class Tag<T>(int index)
    {
        public int Index => index;
    }

    private static class Directory
    {
        [Position(1)]
        [return: Position(2)]
        public static Tag<U> Pair<T, U>(Tag<T> left, [Position(3)] Tag<U> right)
        {
            if (left.Index < 0 || right.Index < 0) throw new ArgumentException();
            return right;
        }
    }

    private static readonly MethodInfo Definition = typeof(Directory).GetMethod(nameof(Directory.Pair))!;
    private static int checks;

    private static void Check<T, U>()
    {
        var left = new Tag<T>(checks);
        var right = new Tag<U>(checks + 1);
        var method = Definition.MakeGenericMethod(typeof(T), typeof(U));
        if (Directory.Pair(left, right) != right || method.Invoke(null, [left, right]) != right ||
            method.ReturnType != typeof(Tag<U>) || method.GetParameters()[0].ParameterType != typeof(Tag<T>) ||
            method.GetCustomAttribute<PositionAttribute>()?.Value != 1 ||
            method.ReturnParameter.GetCustomAttribute<PositionAttribute>()?.Value != 2 ||
            method.GetParameters()[1].GetCustomAttribute<PositionAttribute>()?.Value != 3)
            throw new Exception("Invalid closed method or attribute record");
        checks++;
    }

    private static void Row<T>()
    {
        Check<T, int>(); Check<T, string[]>(); Check<T, long>(); Check<T, bool[]>();
        Check<T, byte>(); Check<T, int[]>(); Check<T, double>(); Check<T, char[]>();
        Check<T, char>(); Check<T, byte[]>(); Check<T, bool>(); Check<T, double[]>();
        Check<T, string>(); Check<T, long[]>();
    }

    public static void Verify()
    {
        Row<string>(); Row<long[]>(); Row<bool>(); Row<double[]>(); Row<char>(); Row<byte[]>();
        Row<double>(); Row<char[]>(); Row<byte>(); Row<int[]>(); Row<long>(); Row<bool[]>();
        Row<int>(); Row<string[]>();
        if (checks != 196) throw new Exception("Missing method row");
    }
}
