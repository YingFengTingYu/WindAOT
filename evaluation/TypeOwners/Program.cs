using System.Reflection;
using System.Runtime.CompilerServices;

namespace Probe.Types;

public sealed class Container<T>
{
    public sealed class Slot<U>
    {
        public sealed class Leaf { }
    }
}

internal static class Program
{
    private sealed class Private { }

    private sealed class Wrapped : TypeDelegator
    {
        public Wrapped(Type represented) : base(represented) { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Owner(Type type)
    {
        Type? owner = type.DeclaringType;
        Console.WriteLine(owner?.Name ?? "<null>");
        Console.WriteLine(owner?.IsGenericTypeDefinition ?? false);
        Console.WriteLine(ReferenceEquals(owner, ((MemberInfo)type).DeclaringType));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssemblyVersion(Assembly assembly)
    {
        Console.WriteLine(assembly.GetName().Name);
        Console.WriteLine(assembly.ImageRuntimeVersion);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type AsType(Type value) => value.GetType();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type AsObject(object value) => value.GetType();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type Generic<T>() => typeof(T).GetType();

    private static void RuntimeTypes()
    {
        Type runtime = AsType(typeof(int));
        Console.WriteLine(runtime.FullName);
        Console.WriteLine(ReferenceEquals(runtime, AsObject(typeof(int))));
        Console.WriteLine(runtime != typeof(Type));
        Console.WriteLine(runtime.BaseType == typeof(TypeInfo));
        Console.WriteLine(runtime.BaseType!.BaseType == typeof(Type));
        Console.WriteLine(ReferenceEquals(runtime, AsType(runtime)));
        Console.WriteLine(ReferenceEquals(runtime, Generic<Private>()));
        Console.WriteLine(ReferenceEquals(runtime, Generic<int>()));
        Console.WriteLine(ReferenceEquals(runtime, Generic<string[]>()));
        Console.WriteLine(ReferenceEquals(runtime, typeof(Type).GetType()));
        TypeInfo info = typeof(Private).GetTypeInfo();
        Console.WriteLine(ReferenceEquals(info.GetType(), AsObject(info)));
        var anonymous = new { Number = 17 };
        Console.WriteLine(ReferenceEquals(anonymous.GetType(), AsObject(anonymous)));
        Type delegator = new TypeDelegator(typeof(string));
        Type wrapped = new Wrapped(typeof(int));
        Console.WriteLine(AsType(delegator) == typeof(TypeDelegator));
        Console.WriteLine(AsType(wrapped) == typeof(Wrapped));
        Console.WriteLine(ReferenceEquals(AsType(delegator), AsObject(delegator)));
        Console.WriteLine(ReferenceEquals(AsType(wrapped), AsObject(wrapped)));
        Console.WriteLine(AsType(wrapped).BaseType == typeof(TypeDelegator));
        Console.WriteLine(AsType(wrapped) != runtime);
        Console.WriteLine(ReferenceEquals(AsType(anonymous.GetType()), AsObject(anonymous.GetType())));
        Console.WriteLine(Type.GetType("System.Int32") == typeof(int));
        Console.WriteLine(Type.GetType("System.Int32", true) == typeof(int));
        Console.WriteLine(Type.GetType("system.int32", false, true) == typeof(int));
        Console.WriteLine(Type.GetType("Probe.Types.NotDeclared", false) == null);
        try { Console.WriteLine(AsType(null!)); }
        catch (NullReferenceException) { Console.WriteLine("null receiver"); }
    }

    private static void Main()
    {
        RuntimeTypes();
        Owner(typeof(Program));
        Owner(typeof(Private));
        Owner(typeof(Private[]));
        Owner(typeof(Container<int>.Slot<short>));
        Owner(typeof(Container<int>.Slot<string>.Leaf));
        Owner(typeof(Container<>.Slot<>));
        Owner(typeof(Container<>).GetGenericArguments()[0]);
        Owner(typeof(Dictionary<int, int>.Enumerator));
        AssemblyVersion(typeof(Program).Assembly);
        AssemblyVersion(typeof(int).Assembly);
        AssemblyVersion(typeof(Enumerable).Assembly);
    }
}
