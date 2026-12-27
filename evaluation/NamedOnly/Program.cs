using System.Reflection;

sealed class TagAttribute<T> : Attribute
{
    public Type[]? Types { get => null; set => throw new Exception("Setter"); }
    public object? Box = null;
    public TagAttribute() => throw new Exception("Constructor");
}

[Tag<decimal>(Box = (short)-31, Types = new[] { typeof(int), typeof(string[]) })]
sealed class One { }

[Tag<bool>]
sealed class Two { }

static class Program
{
    static void Main()
    {
        var one = typeof(One).GetCustomAttributesData().Single(x => x.AttributeType == typeof(TagAttribute<decimal>));
        var two = typeof(Two).GetCustomAttributesData().Single(x => x.AttributeType == typeof(TagAttribute<bool>));
        var pair = one.NamedArguments;
        var items = (IList<CustomAttributeTypedArgument>)pair[1].TypedValue.Value!;
        if (pair.Count != 2 || !pair.IsReadOnly || pair[0].MemberInfo.DeclaringType != typeof(TagAttribute<decimal>) ||
            (short)pair[0].TypedValue.Value! != -31 || pair[0].TypedValue.ArgumentType != typeof(short) ||
            items.Count != 2 || (Type)items[0].Value! != typeof(int) || (Type)items[1].Value! != typeof(string[]) ||
            two.NamedArguments.Count != 0 || !two.NamedArguments.IsReadOnly)
            throw new Exception("Incorrect named-only metadata");
        Console.WriteLine("generic named arguments ok");
    }
}
