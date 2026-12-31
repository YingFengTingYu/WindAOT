using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    static class Holder<T>
    {
        [MethodImpl(MethodImplOptions.Synchronized)]
        public static Type Read() => typeof(T);

        public static Type Pair<U>() => typeof(KeyValuePair<T, U>);
    }

    class Parent<T>
    {
        public static int Select(T value) => -1;
        public static int Select(string value) => value.Length;
    }

    sealed class Child : Parent<string>;

    static Type definition = typeof(Holder<>);
    static MethodInfo pair = typeof(Holder<>).GetMethod("Pair")!;

    static int Main()
    {
        var owner = definition.MakeGenericType(typeof(object));
        var read = typeof(Holder<>).GetMethod("Read")!;
        var mapped = (MethodInfo)owner.GetMemberWithSameMetadataDefinitionAs(read);
        if (mapped.DeclaringType != owner || mapped.ContainsGenericParameters ||
            !mapped.HasSameMetadataDefinitionAs(read) || (Type)mapped.Invoke(null, null)! != typeof(object))
            throw new Exception("Mapped static method");

        var generic = (MethodInfo)owner.GetMemberWithSameMetadataDefinitionAs(pair);
        if (!generic.IsGenericMethodDefinition || generic.DeclaringType != owner ||
            (Type)generic.MakeGenericMethod(typeof(string)).Invoke(null, null)! != typeof(KeyValuePair<object, string>))
            throw new Exception("Mapped generic method definition");

        var exact = typeof(Parent<>).GetMethod("Select", [typeof(string)])!;
        var inherited = (MethodInfo)typeof(Child).GetMemberWithSameMetadataDefinitionAs(exact);
        if (inherited.DeclaringType != typeof(Parent<string>) ||
            !inherited.HasSameMetadataDefinitionAs(exact) || (int)inherited.Invoke(null, ["test"])! != 4)
            throw new Exception("Substitution collapsed overloads");

        try
        {
            typeof(Child).GetMemberWithSameMetadataDefinitionAs(read);
            throw new Exception("Unrelated member");
        }
        catch (ArgumentException e) when (e.ParamName == "member") { }
        Console.WriteLine("PASS mapped methods");
        return 100;
    }
}
