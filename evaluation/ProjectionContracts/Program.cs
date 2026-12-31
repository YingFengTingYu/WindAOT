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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? ReadHelper(Type type) =>
        type.GetCustomAttribute<RuntimeMappingAttribute>(inherit: false)?.Helper;

    private static int Main()
    {
        if (Read(typeof(Other)) != -1 || Read(typeof(Projected)) != 42 || Read(typeof(Local)) != 43) return 1;
        var map = typeof(Mapping).GetCustomAttribute<DefinitionAttribute>();
        if (map is null) return 2;
        if (!map.Definition.IsGenericTypeDefinition || !map.Definition.IsInterface) return 3;
        if (map.Definition.FullName != "Contracts.IBinding`1") return 4;
        if (map.Definition.Assembly != typeof(Mapping).Assembly) return 5;
        if (map.Related is not [var pair]) return 6;
        if (!pair.IsGenericTypeDefinition || !pair.IsSealed) return 7;
        if (pair.FullName != "Contracts.Pair`2") return 8;
        if (pair.GetGenericArguments().Length != 2) return 9;
        var generic = typeof(GenericMapping<>).GetCustomAttribute<DefinitionAttribute>();
        if (generic?.Definition.FullName != "Contracts.ZHelper`1") return 10;
        if (generic.Definition.Assembly != map.Definition.Assembly) return 11;
        if (ReadHelper(typeof(IRuntimeMapping<>))?.FullName != "Contracts.IRuntimeHelper`1") return 12;
        if (ReadHelper(typeof(GenericMapping<>)) is not null) return 13;
        Console.WriteLine("Projected factory and annotated constructor OK");
        return 0;
    }
}
