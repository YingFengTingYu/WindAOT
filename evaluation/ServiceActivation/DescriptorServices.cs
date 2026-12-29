using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

static class DescriptorServices
{
    public static void Run()
    {
        var services = new ServiceCollection();
        services.TryAdd(ServiceDescriptor.Singleton<IMarker, Marker>());
        services.TryAdd(ServiceDescriptor.Singleton(typeof(IReport<>), typeof(Report<>)));
        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPart<>), typeof(Part<>)));
        services.AddSingleton<ILifetime, Lifetime>();
        services.AddSingleton(sp => new Host(
            sp.GetRequiredService<ILifetime>(), sp.GetRequiredService<IReport<Host>>()));
        services.TryAdd(new ServiceDescriptor(typeof(ILeaf<>), typeof(Leaf<>), ServiceLifetime.Transient));
        // Preserve this implementation's constructor without requesting its ILeaf<Cold>.
        services.TryAdd(ServiceDescriptor.Transient<RegisteredOnly, RegisteredOnly>());
        services.TryAdd(ServiceDescriptor.Describe(typeof(ITree<>), typeof(Tree<>), ServiceLifetime.Singleton));
        // An open Type used as a key must not activate AnotherService<Blue>.
        services.TryAdd(ServiceDescriptor.KeyedSingleton(typeof(ITag<>), typeof(AnotherService<>), typeof(Tag<>)));
        services.TryAdd(ServiceDescriptor.DescribeKeyed(typeof(ITopic<>), "topic", typeof(Topic<>), ServiceLifetime.Transient));
        services.AddKeyedScoped(typeof(ILease<>), "lease", typeof(Lease<>));
        // Neither a Type instance, a factory key, nor a constructor that
        // inspects another type should request the cold ILeaf<Cold> service.
        services.TryAdd(new ServiceDescriptor(typeof(Type), typeof(RegisteredOnly)));
        services.TryAdd(new ServiceDescriptor(typeof(ConstructorReport), typeof(Unused),
            static (_, _) => new ConstructorReport(typeof(Type), typeof(RegisteredOnly)), ServiceLifetime.Singleton));
        ForwardedRegistrations.Add(services);

        using var provider = services.BuildServiceProvider();
        var host = provider.GetRequiredService<Host>();
        var nested = host.Lifetime.Report;
        if (nested.Part.Kind != typeof(Lifetime) || host.Report.Part.Kind != typeof(Host)
            || !ReferenceEquals(nested.Marker, host.Report.Marker))
            throw new InvalidOperationException("Wrong service descriptor activation");
        if (provider.GetRequiredService<ITree<Red>>().Leaf.Kind != typeof(Red))
            throw new InvalidOperationException("Wrong nested descriptor activation");
        var report = provider.GetRequiredKeyedService<ConstructorReport>(typeof(Unused));
        if (provider.GetRequiredService<Type>() != typeof(RegisteredOnly)
            || report.Service != typeof(Type) || report.Count != 1)
            throw new InvalidOperationException("Wrong descriptor instance or factory");
        CheckKeys(provider);
        CheckActivation(provider);
        ForwardedRegistrations.Check(provider);
        Console.WriteLine("Descriptor services OK");

        // A metadata identity alone must not activate the unused tuple.
        Console.WriteLine(typeof(Report<Cold>) != typeof(IReport<Cold>)
            && typeof(Part<Cold>) != typeof(IPart<Cold>));
        Console.WriteLine(typeof(Tree<Cold>) != typeof(Leaf<Cold>)
            && typeof(Tag<Cold>) != typeof(Topic<Cold>) && typeof(Lease<Cold>) != typeof(ILease<Cold>));
        Console.WriteLine(typeof(Unused) != typeof(Created));
    }

    static void CheckActivation(IServiceProvider provider)
    {
        // Each unregistered class needs a different ILeaf<T> constructor argument.
        var created = ActivatorUtilities.CreateInstance<Created>(provider);
        var factory = MakeFactory(typeof(Product));
        var product = (Product)factory(provider, ["explicit"]);
        var aliased = (Aliased)ActivatorUtilities.CreateInstance(provider,
            Alias(typeof(Unused), typeof(Aliased)));
        var through = (Through)ForwardedFactory(typeof(Through))(provider, null);
        var typed = ActivatorUtilities.CreateFactory<TypedProduct>(Type.EmptyTypes)(provider, null);
        var resolved = ActivatorUtilities.GetServiceOrCreateInstance<Resolved>(provider);
        var registered = ActivatorUtilities.GetServiceOrCreateInstance<ILeaf<Selected>>(provider);
        var forwarded = (Forwarded)Resolve(provider, typeof(Forwarded));
        if (aliased.Kind != typeof(Aliased) || through.Kind != typeof(Through)
            || created.Kind != typeof(Created) || product.Kind != typeof(Product) || product.Value != "explicit"
            || typed.Kind != typeof(TypedProduct) || registered.Kind != typeof(Selected)
            || resolved.Kind != typeof(Resolved) || forwarded.Kind != typeof(Forwarded))
            throw new InvalidOperationException("Wrong ActivatorUtilities injection");
    }

    // The second operand is a direct Type alias. The first must not request ILeaf<Cold>.
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
    static Type Alias(Type ignored,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type selected) => selected;

    static ObjectFactory ForwardedFactory(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type input)
        => ActivatorUtilities.CreateFactory(Alias(typeof(RegisteredOnly), input), Type.EmptyTypes);

    static ObjectFactory MakeFactory([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
        => ActivatorUtilities.CreateFactory(type, [typeof(string)]);

    static object Resolve(IServiceProvider provider,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
        => ActivatorUtilities.GetServiceOrCreateInstance(provider, type);

    static void CheckKeys(ServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var scoped = scope.ServiceProvider;
        var tag = provider.GetRequiredKeyedService(typeof(ITag<Blue>), typeof(AnotherService<>));
        var topic = scoped.GetRequiredKeyedService<ITopic<Red>>("topic");
        var lease = scoped.GetKeyedService<ILease<Green>>("lease");
        if (!ReferenceEquals(tag, scoped.GetRequiredKeyedService(typeof(ITag<Blue>), typeof(AnotherService<>)))
            || ReferenceEquals(topic, scoped.GetRequiredKeyedService<ITopic<Red>>("topic"))
            || lease is null || !ReferenceEquals(lease, scoped.GetKeyedService<ILease<Green>>("lease"))
            || scoped.GetKeyedService<ILease<Green>>("wrong") is not null)
            throw new InvalidOperationException("Wrong keyed service activation");
    }
}

sealed class ConstructorReport(Type service,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type inspected)
{
    public Type Service { get; } = service;
    public int Count { get; } = inspected.GetConstructors().Length;
}

sealed class Created(ILeaf<Created> leaf) { public Type Kind => leaf.Kind; }
sealed class Product(ILeaf<Product> leaf, string value)
{
    public Type Kind => leaf.Kind;
    public string Value { get; } = value;
}
sealed class Resolved(ILeaf<Resolved> leaf) { public Type Kind => leaf.Kind; }
sealed class Forwarded(ILeaf<Forwarded> leaf) { public Type Kind => leaf.Kind; }
sealed class Aliased(ILeaf<Aliased> leaf) { public Type Kind => leaf.Kind; }
sealed class Through(ILeaf<Through> leaf) { public Type Kind => leaf.Kind; }
sealed class TypedProduct(ILeaf<TypedProduct> leaf) { public Type Kind => leaf.Kind; }
sealed class Selected;
sealed class RegisteredOnly(ILeaf<Cold> leaf) { public Type Kind => leaf.Kind; }
sealed class Unused(ILeaf<Cold> leaf) { public Type Kind => leaf.Kind; }

interface ILeaf<T> { Type Kind { get; } }
sealed class Leaf<T> : ILeaf<T> { public Type Kind => typeof(T); }
interface ITree<T> { ILeaf<T> Leaf { get; } }
sealed class Tree<T>(ILeaf<T> leaf) : ITree<T> { public ILeaf<T> Leaf { get; } = leaf; }
interface ITag<T>;
sealed class Tag<T> : ITag<T>;
interface ITopic<T>;
sealed class Topic<T> : ITopic<T>;
interface ILease<T>;
sealed class Lease<T> : ILease<T>;

sealed class Cold;
interface IMarker;
sealed class Marker : IMarker;
interface IPart<T> { Type Kind { get; } }
sealed class Part<T> : IPart<T> { public Type Kind => typeof(T); }

interface IReport<T>
{
    IMarker Marker { get; }
    IPart<T> Part { get; }
}

sealed class Report<T>(IMarker marker, IEnumerable<IPart<T>> parts) : IReport<T>
{
    public IMarker Marker { get; } = marker;
    public IPart<T> Part { get; } = parts.Single();
}

interface ILifetime { IReport<Lifetime> Report { get; } }
sealed class Lifetime(IReport<Lifetime> report) : ILifetime { public IReport<Lifetime> Report { get; } = report; }
sealed class Host(ILifetime lifetime, IReport<Host> report)
{
    public ILifetime Lifetime { get; } = lifetime;
    public IReport<Host> Report { get; } = report;
}
