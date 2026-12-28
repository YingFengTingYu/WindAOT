using System.Linq.Expressions;
using System.Runtime.CompilerServices;

enum Marker { Active }

struct Mutable
{
    public int Number;
    public object Target;
}

static class CallTargets
{
    public static int Forwarded(int value) => value + 5;
    public static int ListedOnly(int value) => value + 6;
    public static int Unrelated(int value) => value + 7;
}

static class Program
{
    delegate bool Lookup(object instance, object key, out object? value);
    delegate int Change(ref int value);
    delegate void Set<T>(ref T destination, T source);

    static Set<T> Setter<T>()
    {
        var destination = Expression.Parameter(typeof(T).MakeByRefType());
        var source = Expression.Parameter(typeof(T));
        return Expression.Lambda<Set<T>>(Expression.Assign(destination, source), destination, source)
            .Compile(preferInterpretation: true);
    }

    static void ByRefArguments()
    {
        var value = Expression.Parameter(typeof(int).MakeByRefType());
        var add = Expression.Lambda<Change>(Expression.AddAssign(value, Expression.Constant(3)), value).Compile();
        int number = 10;
        Check(add(ref number) == 13 && number == 13, "ref value");
        var body = Expression.Block(Expression.Assign(value, Expression.Constant(27)),
            Expression.Divide(value, Expression.Constant(0)));
        var fail = Expression.Lambda<Change>(body, value).Compile(preferInterpretation: true);
        try { fail(ref number); throw new Exception("missing by-ref failure"); }
        catch (DivideByZeroException) { Check(number == 27, "write-back on exception"); }

        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        Setter<byte>()(ref bytes[1], 254);
        Check(bytes[1] == 254 && bytes[2] == 3 && bytes[3] == 4 && bytes[4] == 5, "packed element");
        int? nullable = null;
        var set = Setter<int?>();
        set(ref nullable, 23);
        Check(nullable == 23, "nullable assignment");
        set(ref nullable, null);
        Check(nullable == null, "nullable clearing");
        var marker = new object();
        var rows = new Mutable[1];
        Setter<Mutable>()(ref rows[0], new Mutable { Target = marker, Number = 32 });
        GC.Collect();
        Check(rows[0].Number == 32 && ReferenceEquals(rows[0].Target, marker), "struct with reference");
    }

    static int Invoke(System.Reflection.MethodInfo method) =>
        Expression.Lambda<Func<int>>(Expression.Call(method, Expression.Constant(20))).Compile()();

    static string Call(System.Reflection.MethodInfo method) => method.Name;

    static void CallTargetsByName()
    {
        var instance = Expression.Parameter(typeof(object));
        var key = Expression.Parameter(typeof(object));
        var value = Expression.Parameter(typeof(object).MakeByRefType());
        var map = typeof(Dictionary<object, object>);
        var call = Expression.Call(Expression.Convert(instance, map), map.GetMethod("TryGetValue")!, key, value);
        var lookup = Expression.Lambda<Lookup>(call, instance, key, value).Compile();
        var marker = new object();
        var data = new Dictionary<object, object> { ["key"] = marker };
        Check(lookup(data, "key", out var found) && ReferenceEquals(found, marker), "out hit");
        Check(!lookup(data, "missing", out found) && found == null, "out miss");

        Check(Invoke(typeof(CallTargets).GetMethod(nameof(CallTargets.Forwarded))!) == 25, "forwarded call");
        Check(typeof(CallTargets).GetMethod(nameof(CallTargets.ListedOnly))!.Name == "ListedOnly", "passive query");
        Check(Call(typeof(CallTargets).GetMethod(nameof(CallTargets.Unrelated))!) == "Unrelated", "unrelated call");
    }

    static void Check(bool valid, string detail)
    {
        if (!valid) throw new Exception(detail);
    }

    static void Main()
    {
        object target = new object();
        object num = 12;
        object marker = Marker.Active;
        object data = new Mutable { Number = 42, Target = target };
        Check(RuntimeHelpers.GetObjectValue(null) == null && ReferenceEquals(target, RuntimeHelpers.GetObjectValue(target)),
            "reference identity");
        Check(ReferenceEquals(num, RuntimeHelpers.GetObjectValue(num))
            && ReferenceEquals(marker, RuntimeHelpers.GetObjectValue(marker)), "primitive identity");
        object copied = RuntimeHelpers.GetObjectValue(data)!;
        Check(!ReferenceEquals(data, copied) && ((Mutable)copied).Number == 42
            && ReferenceEquals(((Mutable)copied).Target, target), "value copy");
        Console.WriteLine("Boxed values passed");

        // Construct these trees without accessor tokens so the runtime bridge
        // can be checked independently of MethodBase.GetMethodFromHandle.
        var value = Expression.Parameter(typeof(int), "value");
        var sum = Expression.Lambda<Func<int, int>>(Expression.Add(value, Expression.Constant(3)), value);
        var add = sum.Compile();
        Check(add(4) == 7 && add(-5) == -2, "integer thunk");
        var o = Expression.Parameter(typeof(object), "o");
        var reference = Expression.Lambda<Func<object, object>>(o, o).Compile();
        Check(ReferenceEquals(reference(target), target), "reference thunk");
        Console.WriteLine("Argument and result conversion passed");

        var nullable = Expression.Parameter(typeof(int?), "maybe");
        var echo = Expression.Lambda<Func<int?, int?>>(nullable, nullable).Compile(preferInterpretation: true);
        Check(echo(null) == null && echo(35) == 35, "nullable thunk");
        var noop = Expression.Lambda<Action>(Expression.Empty()).Compile();
        noop();
        var left = Expression.Parameter(typeof(int), "left");
        var right = Expression.Parameter(typeof(int), "right");
        var divide = Expression.Lambda<Func<int, int, int>>(Expression.Divide(left, right), left, right).Compile();
        Check(divide(12, 4) == 3, "two arguments");
        try { _ = divide(9, 0); throw new Exception("missing arithmetic failure"); }
        catch (DivideByZeroException) { }
        Console.WriteLine("Nullable, void and exception paths passed");

        ByRefArguments();
        Console.WriteLine("By-ref arguments passed");
        CallTargetsByName();
        Console.WriteLine("Expression call targets passed");
    }
}
