using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

static class ForwardedRegistrations
{
    public static void Add(IServiceCollection services)
    {
        // Pair arguments from the same call even when another helper changes
        // their order. The two other permutations must not be activated.
        Register(services, typeof(IAlias<>), typeof(AliasService<>));
        Register(services, typeof(IAnother<>), typeof(AnotherService<>));
        AddKeyed(services, typeof(KeyedService<>));
        AddSelf(services, typeof(SelfService<>));
    }

    static void Register(IServiceCollection services, Type contract,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type implementation)
        => Inverted(implementation, services, contract);

    static void Inverted(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type implementation,
        IServiceCollection services, Type contract)
        => services.AddTransient(contract, implementation);

    static void AddKeyed(IServiceCollection services,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type implementation)
        => services.TryAddKeyedSingleton(typeof(IKeyed<>), "key", implementation);

    static void AddSelf(IServiceCollection services,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type service)
        => services.AddSingleton(service);

    public static void Check(IServiceProvider provider)
    {
        if (provider.GetRequiredService<IAlias<Blue>>().Element != typeof(Blue)
            || provider.GetRequiredService<IAnother<Red>>().Element != typeof(Red)
            || provider.GetRequiredKeyedService<IKeyed<Green>>("key").Element != typeof(Green)
            || !ReferenceEquals(provider.GetRequiredService<SelfService<Red>>(),
                provider.GetRequiredService<SelfService<Red>>()))
            throw new InvalidOperationException("Incorrect registration forwarded by a helper");
    }
}

interface IAlias<T> { Type Element { get; } }
interface IAnother<T> { Type Element { get; } }
interface IKeyed<T> { Type Element { get; } }
sealed class AliasService<T> : IAlias<T> { public Type Element => typeof(T); }
sealed class AnotherService<T> : IAnother<T> { public Type Element => typeof(T); }
sealed class KeyedService<T> : IKeyed<T> { public Type Element => typeof(T); }
sealed class SelfService<T>;
