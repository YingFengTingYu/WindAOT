using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

static class Program
{
    class Container
    {
        public class Nested
        {
            public static int Answer() => 42;
        }
    }

    static class State<T>
    {
        public static int Value;
    }
    struct Key { }

    interface IUnused { }
    interface IUsed { }
    interface IContract<T> { }
    class Parent : IUnused, IUsed, IContract<string> { }
    class Child : Parent { }
    static void Accept(Child child) { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Argument() => typeof(Key);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type? Find(string name) => Type.GetType(name);

    static bool HasHandle(Type type)
    {
        try { return type.TypeHandle.Value != IntPtr.Zero; }
        catch (NotSupportedException ex) when (ex.Message.Contains(type.ToString())) { return false; }
    }

    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    [DynamicDependency(nameof(Container.Nested.Answer), typeof(Container.Nested))]
    static int Main(string[] args)
    {
        var owner = Find("Program+Container")!;
        var nested = owner.GetNestedType("Nested")!;
        Check((int)nested.GetMethod("Answer")!.Invoke(null, null)! == 42, "nested invocation");
        Check(HasHandle(nested), "invocation owner handle");
        Check(!HasHandle(owner), "metadata-only declaring type");

        bool usage = args.Length == 1 && args[0] == "usage";
        State<Key>.Value = 31;
        Type closed = typeof(State<>).MakeGenericType(Argument());
        Check(HasHandle(closed) == usage, "static field owner handle");
        if (usage)
            Check((int)closed.GetField("Value")!.GetValue(null)! == 31, "static field value");
        Check(HasHandle(Argument()), "type token handle");

        var parameter = typeof(Program).GetMethod(nameof(Accept),
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .GetParameters()[0].ParameterType;
        Check(parameter.BaseType!.BaseType == typeof(object), "signature ancestry");
        var interfaces = parameter.GetInterfaces();
        Check(interfaces.Length == 2, "unused interface removed");
        Check(Array.IndexOf(interfaces, typeof(IUsed)) >= 0, "used interface retained");
        var contract = interfaces[0] == typeof(IUsed) ? interfaces[1] : interfaces[0];
        Check(contract.HasSameMetadataDefinitionAs(typeof(IContract<object>)),
            "interface retained across instantiations");
        return 100;
    }
}
