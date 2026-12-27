using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using D = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

namespace AttributeContracts;

[AttributeUsage(AttributeTargets.Assembly)]
public sealed class ProviderAttribute : Attribute
{
    public ProviderAttribute([DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] Type worker)
        => Worker = worker;

    [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] public Type Worker { get; }
    [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] public Type? Extra;
    [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] public string? Remote { get; set; }
}

[AttributeUsage(AttributeTargets.Assembly)]
public sealed class UnusedAttribute : Attribute
{
    public UnusedAttribute([DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] Type type)
        => throw new InvalidOperationException("Unexpected attribute factory.");
}

public interface IWorker { int Value(); }

public static class Providers
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Read(Assembly[] assemblies)
    {
        foreach (var assembly in assemblies.Distinct())
        {
            var provider = assembly.GetCustomAttribute<ProviderAttribute>();
            if (provider == null) continue;
            var worker = (IWorker)Activator.CreateInstance(provider.Worker)!;
            var extra = Activator.CreateInstance(provider.Extra!)!;
            var remote = Activator.CreateInstance(Type.GetType(provider.Remote!, throwOnError: true)!)!;
            if (extra.GetType().Name != "Extra" || remote.GetType().Name != "Remote")
                throw new InvalidOperationException("Wrong attribute argument.");
            return worker.Value();
        }
        return -1;
    }
}
