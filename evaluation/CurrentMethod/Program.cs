using System.Reflection;
using System.Runtime.CompilerServices;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
sealed class CallerAttribute(int value) : Attribute
{
    public int Value { get; } = value;
}

sealed class Box<T>
{
    public MethodBase Constructor;

    [Caller(11), MethodImpl(MethodImplOptions.NoInlining)]
    public Box() => Constructor = MethodBase.GetCurrentMethod()!;

    [Caller(12), MethodImpl(MethodImplOptions.NoInlining)]
    public MethodBase Instance(T value) => MethodBase.GetCurrentMethod()!;

    [Caller(13), MethodImpl(MethodImplOptions.NoInlining)]
    public static MethodBase Generic<U>(T first, U second) => MethodBase.GetCurrentMethod()!;

    public MethodBase Current
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => MethodBase.GetCurrentMethod()!;
    }
}

sealed class Program
{
    static MethodBase? initializer;
    MethodBase constructor;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Program() => initializer = MethodBase.GetCurrentMethod();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Program() => constructor = MethodBase.GetCurrentMethod()!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public MethodBase Instance(int argument) => MethodBase.GetCurrentMethod()!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static MethodBase Static() => MethodBase.GetCurrentMethod()!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static MethodBase Generic<U>(U argument) => MethodBase.GetCurrentMethod()!;

    [Caller(7), MethodImpl(MethodImplOptions.NoInlining)]
    static int ReadAttribute() => MethodBase.GetCurrentMethod()!.GetCustomAttribute<CallerAttribute>()!.Value;

    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        var instance = new Program();
        Check(Static() == typeof(Program).GetMethod(nameof(Static)) && Static().IsStatic, "static method");
        Check(instance.Instance(0) == typeof(Program).GetMethod(nameof(Instance)), "instance method");
        Check(initializer is ConstructorInfo && initializer.Name == ".cctor" && initializer.IsStatic, "initializer");
        Check(instance.constructor is ConstructorInfo && instance.constructor == typeof(Program).GetConstructor(Type.EmptyTypes),
              "constructor");
        Check(ReadAttribute() == 7, "attribute from caller");
        var method = Generic(1);
        Check(method.IsGenericMethodDefinition && method.ContainsGenericParameters
              && ReferenceEquals(method, Generic("value")) && method == typeof(Program).GetMethod(nameof(Generic)),
              "generic method definition");
        Check(method.GetParameters()[0].ParameterType.IsGenericParameter, "method parameter identity");
        var i = new Box<int>();
        var s = new Box<string>();
        Check(i.Constructor is ConstructorInfo && i.Constructor.DeclaringType == typeof(Box<>)
              && i.Constructor.GetCustomAttribute<CallerAttribute>()?.Value == 11
              && i.Constructor == s.Constructor, "open constructor");
        var member = i.Instance(1);
        Check(member.DeclaringType == typeof(Box<>) && member.ReflectedType == typeof(Box<>)
              && member.ContainsGenericParameters && !member.IsGenericMethod
              && ReferenceEquals(member, s.Instance("arg"))
              && member.GetCustomAttribute<CallerAttribute>()?.Value == 12, "open declaring type");
        Check(i.Current.Name == "get_Current" && i.Current == s.Current, "property getter");
        var both = Box<int>.Generic(1, 2.0);
        Check(both.DeclaringType == typeof(Box<>) && both.IsGenericMethodDefinition
              && both == typeof(Box<>).GetMethod(nameof(Box<int>.Generic))
              && ReferenceEquals(both, Box<string>.Generic("a", new object()))
              && both.GetCustomAttribute<CallerAttribute>()?.Value == 13, "open declaring type and method");
        Check(ReferenceEquals(MethodBase.GetMethodFromHandle(both.MethodHandle, typeof(Box<>).TypeHandle), both),
              "method handle round trip");
        Check(CallerLibrary.Reader<int>.Number == 31 && CallerLibrary.Reader<object>.Number == 31,
              "library private method attribute");
        var hidden = CallerLibrary.Reader<int>.Method;
        Check(hidden.Name == "Hidden" && hidden.DeclaringType == typeof(CallerLibrary.Reader<>)
              && hidden.IsPrivate && ReferenceEquals(hidden, CallerLibrary.Reader<string>.Method),
              "library method on open type");
        return 100;
    }
}
