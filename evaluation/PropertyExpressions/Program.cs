using System.Linq.Expressions;
using System.Runtime.CompilerServices;

sealed class Row
{
    public int Progress { get; set; }
}

sealed class Holder<T>
{
    public required T Value { get; init; }
}

static class Program
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Func<Holder<T>, T> Create<T>()
    {
        Expression<Func<Holder<T>, T>> select = x => x.Value;
        return select.Compile();
    }

    static void Main()
    {
        Expression<Func<Row, int>> select = x => x.Progress;
        Check(select.Body is MemberExpression member && member.Member.Name == "Progress"
            && member.Expression == select.Parameters[0], "member");
        Console.WriteLine("Property tree passed");

        var row = new Row { Progress = 14 };
        Func<Row, int> read = select.Compile();
        Check(read(row) == 14, "initial");
        row.Progress = 68;
        Check(read(row) == 68 && read(new Row { Progress = 42 }) == 42, "changed input");
        try { _ = read(null!); throw new Exception("null accepted"); }
        catch (NullReferenceException) { }
        Console.WriteLine("Property accessor passed");

        // Non-generic lambda and the explicit per-call interpreter request.
        LambdaExpression lambda = select;
        var untyped = (Func<Row, int>)lambda.Compile();
        Check(untyped(row) == 68 && select.Compile(preferInterpretation: true)(row) == 68, "lambda");
        var ints = Create<int>();
        var strings = Create<string>();
        var objects = Create<object>();
        Check(ints(new Holder<int> { Value = 91 }) == 91, "number");
        Check(strings(new Holder<string> { Value = "ready" }) == "ready", "string");
        Check(ReferenceEquals(objects(new Holder<object> { Value = row }), row), "object");
        Console.WriteLine("Generic property accessors passed");
    }
}
