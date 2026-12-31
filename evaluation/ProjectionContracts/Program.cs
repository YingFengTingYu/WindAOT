using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Contracts;

// Unlike the provider library, this local attribute and its argument also
// go through ILDiet body removal. The setter carries the only reference
// contract for the constructor used by Activator.
internal sealed class WithValueAttribute : FactoryAttribute
{
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type Value { get; set; } = null!;

    public override int Create() => ((IValue)Activator.CreateInstance(Value)!).Read();
}

[WithValue(Value = typeof(LocalValue))]
internal sealed class Local { }

internal sealed class LocalValue : IValue
{
    public LocalValue() { }
    public int Read() => 43;
}

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Read(Type type) =>
        type.GetCustomAttribute<FactoryAttribute>(inherit: false)?.Create() ?? -1;

    private static int Main()
    {
        if (Read(typeof(Other)) != -1 || Read(typeof(Projected)) != 42 || Read(typeof(Local)) != 43) return 1;
        Console.WriteLine("Projected factory and annotated constructor OK");
        return 0;
    }
}
