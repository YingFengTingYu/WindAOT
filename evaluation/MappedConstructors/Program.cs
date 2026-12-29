using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    sealed class Pocket<T>
    {
        public static int Count;
        public readonly int Code;

        public Pocket() { Code = ++Count; }
        public Pocket(int value) { Code = value; }
        public Pocket(string unused) => throw new InvalidOperationException("wrong overload");
    }

    sealed class Other<T> { public Other() { } }

    class Parent<T>
    {
        protected Parent() => throw new InvalidOperationException("wrong overload");
        private Parent(int value) => Code = value;
        public readonly int Code;
    }

    sealed class Child : Parent<string> { }

    static readonly ConstructorInfo inherited = typeof(Parent<>).GetConstructor(
        BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(int)], null)!;
    static ConstructorInfo? cached;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Create(Type target)
    {
        var open = cached ??= typeof(Pocket<>).GetConstructor(Type.EmptyTypes)!;
        var match = (ConstructorInfo)target.GetMemberWithSameMetadataDefinitionAs(open);
        if (match.DeclaringType != target || match.ContainsGenericParameters)
            throw new Exception("wrong owner");
        return match.Invoke(null);
    }

    static void Main()
    {
        var first = (Pocket<string>)Create(typeof(Pocket<string>));
        var other = (Pocket<int>)Create(typeof(Pocket<int>));
        var again = (Pocket<string>)Create(typeof(Pocket<string>));
        Console.WriteLine($"ctor={first.Code},{other.Code},{again.Code}");

        var open = typeof(Pocket<>).GetConstructor([typeof(int)])!;
        var byInt = (ConstructorInfo)typeof(Pocket<int>).GetMemberWithSameMetadataDefinitionAs(open);
        var byString = (ConstructorInfo)typeof(Pocket<string>).GetMemberWithSameMetadataDefinitionAs(byInt);
        var mapped = (Pocket<string>)byString.Invoke([37]);
        Console.WriteLine($"mapped={mapped.Code} static={Pocket<string>.Count},{Pocket<int>.Count}");

        var parent = (ConstructorInfo)typeof(Child).GetMemberWithSameMetadataDefinitionAs(inherited);
        Console.WriteLine($"base={((Parent<string>)parent.Invoke([42])).Code} " +
            $"declared={parent.DeclaringType == typeof(Parent<string>)} " +
            $"reflected={parent.ReflectedType == typeof(Parent<string>)} child={parent.ReflectedType == typeof(Child)}");

        var idle = typeof(Other<>).GetConstructor(Type.EmptyTypes)!;
        Console.WriteLine("metadata=" + (typeof(Other<int>).GetMemberWithSameMetadataDefinitionAs(idle) is ConstructorInfo));

        try { Create(typeof(Other<string>)); throw new Exception("unrelated type"); }
        catch (ArgumentException e) { Console.WriteLine($"missing={e.GetType().Name}:{e.ParamName}"); }
        try { typeof(Pocket<int>).GetMemberWithSameMetadataDefinitionAs(null!); throw new Exception("null member"); }
        catch (ArgumentNullException e) { Console.WriteLine($"null={e.ParamName}"); }
    }
}
