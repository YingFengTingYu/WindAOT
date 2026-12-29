using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using ConstructorProbe;
using D = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

[AttributeUsage(AttributeTargets.Constructor)]
sealed class LabelAttribute : Attribute
{
    public static int Created;
    public readonly int Value;
    public LabelAttribute(int value) { Value = value; Created++; }
    public LabelAttribute(string unused) => throw new Exception("Unselected attribute constructor");
}

[AttributeUsage(AttributeTargets.Constructor)]
sealed class OtherAttribute : Attribute
{
    public static int Created;
    public OtherAttribute() => Created++;
}

sealed class Listed
{
    [Flag, Label(5), Other] public Listed() { }
    [Other] public Listed(int n) { }
    [Flag] private Listed(string text) { }
}

sealed class Exact
{
    [Other] public Exact() { }
    [Flag] public Exact(int n) { }
}

sealed class Hidden
{
    [Flag] private Hidden() { }
    [Other] private Hidden(int n) { }
}

sealed class Materialized
{
    [Label(17), Other] public Materialized() { }
    [Label("unused")] public Materialized(int n) { }
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Labeled(ConstructorInfo constructor) => constructor.IsDefined(typeof(LabelAttribute), false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Enumerate([DynamicallyAccessedMembers(D.PublicConstructors)] Type type)
    {
        var constructors = type.GetConstructors();
        int marked = 0, labeled = 0;
        for (int i = 0; i < constructors.Length; i++)
        {
            var ctor = constructors[i];
            bool empty = ctor.GetParameters().Length == 0;
            if (Reader.Flagged(ctor)) marked += empty ? 1 : 2;
            if (Labeled(ctor)) labeled += empty ? 1 : 2;
        }
        Console.WriteLine($"listed={constructors.Length}/{marked}/{labeled}");
        return constructors.Length == 2 && marked == 1 && labeled == 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Lookup([DynamicallyAccessedMembers(D.PublicConstructors)] Type type)
    {
        bool selected = Reader.Flagged(type.GetConstructor([typeof(int)])!);
        bool other = Reader.Flagged(type.GetConstructor(Type.EmptyTypes)!);
        Console.WriteLine($"exact={selected}/{other}");
        return selected && !other;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool NonPublic([DynamicallyAccessedMembers(D.NonPublicConstructors)] Type type)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        bool selected = Reader.Flagged(type.GetConstructor(flags, null, Type.EmptyTypes, null)!);
        bool other = Reader.Flagged(type.GetConstructor(flags, null, [typeof(int)], null)!);
        Console.WriteLine($"nonpublic={selected}/{other}");
        return selected && !other;
    }

    static int Main()
    {
        bool ok = Enumerate(typeof(Listed));
        ok &= Lookup(typeof(Exact));
        ok &= NonPublic(typeof(Hidden));
        Console.WriteLine($"before={Reader.Created}/{LabelAttribute.Created}/{OtherAttribute.Created}");
        ok &= Reader.Created == 0 && LabelAttribute.Created == 0 && OtherAttribute.Created == 0;

        var ctor = typeof(Materialized).GetConstructor(Type.EmptyTypes)!;
        var label = (LabelAttribute?)Attribute.GetCustomAttribute(ctor, typeof(LabelAttribute), false);
        Console.WriteLine($"after={Reader.Created}/{LabelAttribute.Created}/{OtherAttribute.Created}/{label?.Value}");
        ok &= Reader.Created == 0 && LabelAttribute.Created == 1 && OtherAttribute.Created == 0 && label?.Value == 17;
        return ok ? 0 : 1;
    }
}
