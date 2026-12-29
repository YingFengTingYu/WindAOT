using System.Collections;
using System.Runtime.CompilerServices;

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ExpectInvalid(IEnumerator cursor)
    {
        try { _ = cursor.Current; }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Expected an invalid cursor state.");
    }

    static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Wrong ArrayEnumerator contract.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check(Array array, object?[] expected)
    {
        Func<IEnumerator> open = array.GetEnumerator;
        IEnumerator direct = array.GetEnumerator();
        IEnumerator viaInterface = ((IEnumerable)array).GetEnumerator();
        Require(!ReferenceEquals(direct, viaInterface));
        foreach (IEnumerator e in new[] { direct, viaInterface, open() })
        {
            Require(e.GetType().Name == "ArrayEnumerator" && e is ICloneable && e is not IDisposable && e is not IList);
            ExpectInvalid(e);
            int n = 0;
            while (e.MoveNext())
            {
                Require(Equals(e.Current, expected[n]));
                var copy = (IEnumerator)((ICloneable)e).Clone();
                Require(!ReferenceEquals(copy, e) && Equals(copy.Current, expected[n]));
                Require(copy.MoveNext() == (n + 1 < expected.Length));
                Require(Equals(e.Current, expected[n]));
                n++;
            }
            Require(n == expected.Length && !e.MoveNext());
            ExpectInvalid(e);
            e.Reset();
            ExpectInvalid(e);
            Require(e.MoveNext() == (expected.Length != 0));
        }
    }

    private readonly struct DefaultJoinValue { }

    private static class Formatter<T>
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Join(IEnumerable<T> values) => string.Join("::", values);
    }

    static void CheckJoins()
    {
        // Neither struct overrides ToString. JoinCore must box each value
        // and keep its concrete name, including the declaring type.
        ConsoleKeyInfo[] keys = [new('x', ConsoleKey.X, false, true, false), default];
        Require(Formatter<ConsoleKeyInfo>.Join(keys) == "System.ConsoleKeyInfo::System.ConsoleKeyInfo");
        Require(string.Join(',', keys) == "System.ConsoleKeyInfo,System.ConsoleKeyInfo");
        Require(Formatter<ConsoleKeyInfo>.Join(Array.Empty<ConsoleKeyInfo>()) == "");
        DefaultJoinValue[] values = [default, default];
        const string name = "Program+DefaultJoinValue";
        Require(string.Join((string?)null, values) == name + name);
        Require(string.Concat(values) == name + name);
        try { Formatter<ConsoleKeyInfo>.Join(null!); }
        catch (ArgumentNullException ex) when (ex.ParamName == "values") { return; }
        throw new InvalidOperationException("Expected a null sequence exception.");
    }

    static void Main()
    {
        CheckJoins();
        Check(Array.Empty<int>(), []);
        Check(new int[] { 5, -4 }, [5, -4]);
        Check(new string?[] { "ab", null }, ["ab", null]);
        Check(new int?[] { null, 7 }, [null, 7]);
        Check(new int[,] { { 1, 2 }, { 3, 4 } }, [1, 2, 3, 4]);
        Check(new object?[,] { { "hi", null } }, ["hi", null]);
        Check(new int[2, 0, 1], []);
        Array based = Array.CreateInstance(typeof(int), new[] { 2 }, new[] { -2 });
        based.SetValue(91, -2);
        based.SetValue(92, -1);
        Check(based, [91, 92]);
        Array grid = Array.CreateInstance(typeof(int), new[] { 2, 2 }, new[] { 7, -1 });
        grid.SetValue(1, 7, -1);
        grid.SetValue(2, 7, 0);
        grid.SetValue(3, 8, -1);
        grid.SetValue(4, 8, 0);
        Check(grid, [1, 2, 3, 4]);
        Console.WriteLine("Array cursors passed");
    }
}
