using System.Linq.Expressions;
using System.Reflection;

static class Program
{
    static void Check(bool result, string message)
    {
        if (!result) throw new Exception(message);
    }

    // Leave equality to the expression library. Keep exact MethodInfo selections
    // across a cache for operators the trimmer cannot infer from operand types.
    static readonly MethodInfo Different = typeof(string).GetMethod("op_Inequality",
        BindingFlags.Public | BindingFlags.Static, null, [typeof(string), typeof(string)], null)!;
    static readonly MethodInfo LessOrEqual = typeof(decimal).GetMethod("op_LessThanOrEqual",
        [typeof(decimal), typeof(decimal)])!;

    static void Main()
    {
        var rows = new Dictionary<string, int> { ["alpha"] = 1, ["other"] = 2 };
        string? key = new string("alpha".ToCharArray());
        Expression<Func<KeyValuePair<string, int>, bool>> match = row => row.Key == key;
        var predicate = match.Compile(preferInterpretation: true);
        Check(rows.Where(predicate).Single().Value == 1, "captured key");
        key = null;
        Check(!rows.Any(predicate), "updated key");
        var method = ((BinaryExpression)match.Body).Method!;
        Check(method.DeclaringType == typeof(string)
              && (bool)method.Invoke(null, new object?[] { null, null })!, "binary method");
        Console.WriteLine("Dictionary predicate and operator invocation passed");

        Expression<Func<string?, string?, bool>> different = (a, b) => a != b;
        Check(Different != null && ((BinaryExpression)different.Body).Method == Different, "inequality identity");
        var unequal = different.Compile(preferInterpretation: true);
        Check(!unequal(null, null) && unequal(null, "") && unequal("A", "a")
              && !unequal("same", new string("same".ToCharArray())), "string inequality");
        Expression<Func<string?, string?, string>> append = (a, b) => a + b;
        var concat = append.Compile(preferInterpretation: true);
        Check(string.Equals(concat(null, "right"), "right") && string.Equals(concat("a", "b"), "ab"), "concat");
        Console.WriteLine("Nullable string operators passed");

        Expression<Func<TimeSpan, TimeSpan, TimeSpan>> add = (a, b) => a + b;
        var sum = add.Compile(preferInterpretation: true);
        Check(sum(new TimeSpan(11), new TimeSpan(12)).Ticks == 23, "time span addition");
        Expression<Func<decimal, decimal, bool>> compare = (a, b) => a <= b;
        Check(LessOrEqual != null && ((BinaryExpression)compare.Body).Method == LessOrEqual, "decimal identity");
        var le = compare.Compile(preferInterpretation: true);
        Check(le(1m, 2m) && le(2m, 2m) && !le(3m, 2m), "decimal comparison");
        Console.WriteLine("Value type operators passed");

        Check(typeof(string).GetMethod("op_Inequality", BindingFlags.Public | BindingFlags.Instance,
            null, [typeof(string), typeof(string)], null) == null, "wrong flags");
        Check(typeof(string).GetMethod("op_Inequality", [typeof(string), typeof(int)]) == null, "wrong overload");
        Check(typeof(string).GetMethod("Absent", [typeof(string)]) == null, "missing method");
        Console.WriteLine("Rejected lookup shapes passed");
    }
}
