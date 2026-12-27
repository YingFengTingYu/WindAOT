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

    private static void Main()
    {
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
