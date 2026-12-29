using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using D = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

static class Program
{
    const D Ctor = D.PublicParameterlessConstructor;
    const string Unused = "Unrelated, TypeNameFlow";

    [return: DynamicallyAccessedMembers(Ctor)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Choose(bool first)
        => first ? "Items+Box`1[[Items+Red, TypeNameFlow]], TypeNameFlow"
                 : "Items+Box`1[[Items+Blue, TypeNameFlow]], TypeNameFlow";

    [DynamicallyAccessedMembers(Ctor)]
    static string FromField = "FieldItem, TypeNameFlow";

    [DynamicallyAccessedMembers(Ctor)]
    static string FromProperty { get; } = "PropertyItem, TypeNameFlow";

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Create(string label, [DynamicallyAccessedMembers(Ctor)] string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(label);
        var type = Type.GetType(name, throwOnError: false);
        return type is null ? "missing" : Activator.CreateInstance(type)!.ToString()!;
    }

    static void Check(string actual, string expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(actual);
        Console.WriteLine(actual);
    }

    static void Main()
    {
        Check(Create(Unused, Choose(true)), "Red1");
        Check(Create(Unused, Choose(false)), "Blue1");
        Check(Create(Unused, Choose(true)), "Red2");
        Check(Create(Unused, FromField), "field");
        Check(Create(Unused, FromProperty), "property");
        Check(Create(Unused, "LiteralItem, TypeNameFlow"), "literal");
        Check(Create(Unused, "Items+Missing, TypeNameFlow"), "missing");
    }
}

static class Items
{
    public sealed class Red { }
    public sealed class Blue { }

    public sealed class Box<T>
    {
        static int count;
        readonly int serial;
        public Box() => serial = ++count;
        public Box(int unused) => throw new InvalidOperationException();
        public override string ToString() => typeof(T).Name + serial;
    }
}

sealed class FieldItem { public override string ToString() => "field"; }
sealed class PropertyItem { public override string ToString() => "property"; }
sealed class LiteralItem { public override string ToString() => "literal"; }

// Only the first, unannotated argument contains this name. It must not
// supply a constructor to the application.
sealed class Unrelated { public Unrelated() => throw new InvalidOperationException(); }
