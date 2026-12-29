using Microsoft.Extensions.DependencyInjection;

static class Program
{
    static object Pick(IServiceProvider provider, Type ignored, Type selected)
        => Forward(selected, provider, ignored);

    static object Forward(Type service, IServiceProvider provider, Type key)
        => provider.GetRequiredService(service);

    static object Keyed(IServiceProvider provider, Type key, Type service)
        => ((IKeyedServiceProvider)provider).GetRequiredKeyedService(service, key);

    static object? Many(IServiceProvider provider, Type type)
        => provider.GetServices(type).Single();

    static Type GetService(Type identity) => identity;

    static void Main()
    {
        var services = new ServiceCollection();
        services.AddTransient(typeof(IItem<>), typeof(Item<>));
        services.AddTransient(typeof(IConsumer<>), typeof(Consumer<>));
        services.AddTransient(typeof(IOther<>), typeof(Other<>));
        services.AddKeyedTransient(typeof(ITag<>), typeof(IItem<Cold>), typeof(Tag<>));
        var instance = new Existing();
        services.AddSingleton(instance);
        using var provider = services.BuildServiceProvider();
        IServiceProvider scoped = provider;
        var first = Pick(scoped, typeof(IOther<First>), typeof(IConsumer<First>));
        var second = Pick(scoped, typeof(IConsumer<Second>), typeof(IOther<Second>));
        var keyed = Keyed(scoped, typeof(IItem<Cold>), typeof(ITag<Third>));
        if (first is not IConsumer<First> || second is not IOther<Second> || keyed is not ITag<Third>
            || !ReferenceEquals(scoped.GetRequiredService<Existing>(), instance))
            throw new InvalidOperationException("Forwarding or instance mismatch");
        if (scoped.GetServices<IItem<Fourth>>().Single().Kind != typeof(Fourth)
            || scoped.GetKeyedServices<ITag<Fifth>>(typeof(IItem<Cold>)).Count() != 1
            || scoped.GetService<IItem<Sixth>>()?.Kind != typeof(Sixth))
            throw new InvalidOperationException("Generic request mismatch");
        if (Many(scoped, typeof(IItem<Seventh>)) is not IItem<Seventh>
            || scoped.GetKeyedServices(typeof(ITag<Eighth>), typeof(IItem<Cold>)).Single() is not ITag<Eighth>)
            throw new InvalidOperationException("Type request mismatch");
        if (provider.GetService(typeof(IItem<Ninth>)) is not IItem<Ninth>
            || GetService(typeof(IItem<Unused>)) != typeof(IItem<Unused>))
            throw new InvalidOperationException("Provider or shadow mismatch");
        // Invoke the concrete methods. The incoming Type reaches the provider
        // through a mutable field, outside the usual direct forwarding path.
        var relay = new ServiceRelay(provider);
        if (relay.GetService(typeof(IItem<Tenth>)) is not IItem<Tenth>
            || relay.GetRequiredKeyedService(typeof(ITag<Eleventh>), typeof(IItem<Cold>)) is not ITag<Eleventh>)
            throw new InvalidOperationException("Provider slot mismatch");
        if (new Unrelated().GetService(typeof(IItem<Shadowed>)) is not null
            || typeof(Item<Shadowed>) == typeof(Item<Cold>) || typeof(Item<Cold>) == typeof(Item<Unused>))
            throw new InvalidOperationException("Shadowed request");
        Console.WriteLine("Service requests OK");
    }
}

sealed class ServiceRelay(IServiceProvider inner) : IKeyedServiceProvider
{
    private Type? _request;

    public object? GetService(Type serviceType)
    {
        _request = serviceType;
        return Resolve();
    }

    public object? GetKeyedService(Type serviceType, object? serviceKey)
    {
        _request = serviceType;
        return ResolveKeyed(serviceKey);
    }

    public object GetRequiredKeyedService(Type serviceType, object? serviceKey)
        => GetKeyedService(serviceType, serviceKey) ?? throw new InvalidOperationException();

    private object? Resolve() => inner.GetService(_request!);
    private object? ResolveKeyed(object? key) => ((IKeyedServiceProvider)inner).GetKeyedService(_request!, key);
}

class Unrelated : IServiceProvider
{
    object? IServiceProvider.GetService(Type serviceType) => throw new NotSupportedException();
    public virtual object? GetService(Type ignored) => null;
}

interface IItem<T> { Type Kind { get; } }
sealed class Item<T> : IItem<T> { public Type Kind => typeof(T); }
interface IConsumer<T>;
sealed class Consumer<T> : IConsumer<T> { public Consumer(IItem<T> item) => ArgumentNullException.ThrowIfNull(item); }
interface IOther<T>;
sealed class Other<T> : IOther<T>;
interface ITag<T>;
sealed class Tag<T> : ITag<T>;
sealed class Existing
{
    public Existing() { }
    public Existing(IItem<Cold> item) => throw new InvalidOperationException("Unexpected activation");
}
sealed class First;
sealed class Second;
sealed class Third;
sealed class Fourth;
sealed class Fifth;
sealed class Sixth;
sealed class Seventh;
sealed class Eighth;
sealed class Ninth;
sealed class Tenth;
sealed class Eleventh;
sealed class Shadowed;
sealed class Cold;
sealed class Unused;
