using System;
using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    sealed class TagAttribute : Attribute { }

    sealed class Cell<T> where T : class
    {
        public Cell() => Save<T>(null);

        [Tag, MethodImpl(MethodImplOptions.NoInlining)]
        public static void Save<U>([Tag] string label = "fallback") => s_last = label;
    }

    static string s_last;
    static Type s_definition = typeof(Cell<>);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Argument() => typeof(object);

    static int Main(string[] args)
    {
        bool usage = args.Length != 0;
        Activator.CreateInstance(typeof(Cell<>).MakeGenericType(Argument()));
        MethodInfo open = s_definition.GetMethod("Save");
        if (open == null || open.Name != "Save" || !open.IsGenericMethodDefinition)
            throw new Exception("missing method definition");
        var parameters = open.GetParameters();
        if (parameters.Length != 1)
            throw new Exception("missing signature");
        if (!usage && (open.GetCustomAttributes(false).Length != 0 || parameters[0].Name != null
            || parameters[0].HasDefaultValue || parameters[0].GetCustomAttributes(false).Length != 0))
            throw new Exception("unexpected details on a limited method");

        var mapped = (MethodInfo)typeof(Cell<string>).GetMemberWithSameMetadataDefinitionAs(open);
        try
        {
            mapped.MakeGenericMethod(typeof(string)).Invoke(null, new object[] { "set" });
            if (!usage || s_last != "set") throw new Exception("unexpected invocation");
        }
        catch (NotSupportedException) when (!usage) { }
        Console.WriteLine("PASS generic method metadata and invocation");
        return 100;
    }
}
