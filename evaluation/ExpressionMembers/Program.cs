using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

sealed class Sample(int value)
{
    public int Progress => value;
    public int Read(int delta) => value + delta;
    public int Read(string text) => value + text.Length;
    public U Pass<U>(U input) => input;
}

sealed class Slot<T>(T value)
{
    public T Content { get; } = value;
    public U Convert<U>(U fallback) => Content is U item ? item : fallback;
}

static class Program
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Generic<T>(T value)
    {
        Expression<Func<Slot<T>, T>> item = x => x.Content;
        Expression<Func<T, Slot<T>>> create = x => new Slot<T>(x);
        Expression<Func<Slot<T>, string>> invoke = x => x.Convert<string>("missing");
        Type owner = typeof(Slot<T>);
        var property = (PropertyInfo)((MemberExpression)item.Body).Member;
        var getter = property.GetMethod!;
        Check(getter.DeclaringType == owner && getter.ReturnType == typeof(T), "generic getter");
        var ctor = ((NewExpression)create.Body).Constructor!;
        Check(ctor.DeclaringType == owner && ctor.GetParameters()[0].ParameterType == typeof(T), "generic constructor");
        var target = ctor.Invoke(new object?[] { value });
        Check(Equals(getter.Invoke(target, null), value), "generic value");
        var method = ((MethodCallExpression)invoke.Body).Method;
        Check(method.DeclaringType == owner && method.GetGenericArguments()[0] == typeof(string), "owner and method");
        Check(Equals(method.Invoke(target, new object[] { "missing" }), value is string ? value : "missing"), "generic call");
    }

    static void Main()
    {
        // Let the C# compiler emit the accessor, constructor and call tokens.
        // There is no lookup by method name to root a matching overload.
        Expression<Func<Sample, int>> property = x => x.Progress;
        var getter = ((PropertyInfo)((MemberExpression)property.Body).Member).GetMethod!;
        Check(getter.Name == "get_Progress" && getter.DeclaringType == typeof(Sample), "property getter");
        Console.WriteLine("Accessor expression passed");

        Expression<Func<int, Sample>> create = x => new Sample(x);
        var ctor = ((NewExpression)create.Body).Constructor!;
        Check(ctor.DeclaringType == typeof(Sample) && ctor.GetParameters()[0].ParameterType == typeof(int), "constructor");
        var instance = ctor.Invoke(new object[] { 12 });
        Check(Equals(getter.Invoke(instance, null), 12), "accessor invocation");
        Expression<Func<Sample, int>> numeric = x => x.Read(5);
        Expression<Func<Sample, int>> text = x => x.Read("abc");
        var first = ((MethodCallExpression)numeric.Body).Method;
        var second = ((MethodCallExpression)text.Body).Method;
        Check(first != second && first.GetParameters()[0].ParameterType == typeof(int)
            && second.GetParameters()[0].ParameterType == typeof(string), "overloads");
        Check(Equals(first.Invoke(instance, new object[] { 5 }), 17)
            && Equals(second.Invoke(instance, new object[] { "abc" }), 15), "overload invocation");
        Console.WriteLine("Constructor and overloads passed");

        Expression<Func<Sample, string>> left = x => x.Pass<string>("alpha");
        Expression<Func<Sample, object>> right = x => x.Pass<object>("beta");
        var one = ((MethodCallExpression)left.Body).Method;
        var two = ((MethodCallExpression)right.Body).Method;
        Check(one != two && one.GetGenericMethodDefinition() == two.GetGenericMethodDefinition(), "closed methods");
        Check(one.ReturnType == typeof(string) && two.ReturnType == typeof(object), "return types");
        Check(Equals(one.Invoke(instance, new object[] { "value" }), "value"), "closed invocation");
        Generic<int>(27);
        Generic<string>("token");
        Generic<object>("other");
        Console.WriteLine("Closed generic expressions passed");
    }
}
