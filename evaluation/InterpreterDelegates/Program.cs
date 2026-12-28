using System.Linq.Expressions;
using System.Runtime.CompilerServices;

enum Marker { Active }

struct Mutable
{
    public int Number;
    public object Target;
}

static class Program
{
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
    }
}
