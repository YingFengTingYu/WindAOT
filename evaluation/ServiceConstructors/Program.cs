using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddTransient(typeof(ILeaf<>), typeof(Leaf<>));
services.AddSingleton(new Ink("plain"));
services.AddKeyedSingleton("accent", new Ink("jade"));
using var provider = services.BuildServiceProvider();
CheckPreferred(provider, typeof(Preferred));
CheckDuplicate(provider, typeof(Duplicate));
var factory = ActivatorUtilities.CreateFactory<Consumer<Factory>>(Type.EmptyTypes);
Check(factory(provider, null).Leaf, typeof(Factory));
// The factory-only path uses a different set of helpers than CreateInstance.
Check(Plan.Create(typeof(Indirect))(provider), typeof(Delayed));
ReadOne(provider, typeof(Pair));
ReadAll(provider, typeof(Consumer<Loop>));
ReadCached(provider, typeof(Consumer<Cached>));
ReadSelected(provider, typeof(Overloaded));
Inspect(typeof(Consumer<Cold>));
// Mention the closed implementations so the closure can distinguish metadata
// from a constructor used to satisfy a service request.
if (typeof(Leaf<Cold>) == typeof(Leaf<Ignored>) || typeof(Leaf<Unused>) == typeof(Leaf<Cold>))
    throw new InvalidOperationException();
Console.WriteLine("Constructor service selection OK");

static void Check(object value, Type expected)
{
    if (((IValue)value).Kind != expected) throw new InvalidOperationException();
}

// Only the library reads the marker, after passing the ConstructorInfo
// returned by GetConstructors to a separate method.
static void CheckPreferred(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
{
    var instance = (Preferred)ActivatorUtilities.CreateInstance(provider, type, "I");
    var factory = ActivatorUtilities.CreateFactory(type, [typeof(string)]);
    if (instance.Value != "jade:I:plain" || ((Preferred)factory(provider, ["F"])).Value != "jade:F:plain")
        throw new InvalidOperationException("Expected the marked constructor and its keyed argument");
}

static void CheckDuplicate(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
{
    try { ActivatorUtilities.CreateInstance(provider, type, "I"); }
    catch (InvalidOperationException) { return; }
    throw new InvalidOperationException("Two marked constructors must be rejected");
}

static void ReadOne(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
{
    var ctor = type.GetConstructors()[0];
    Check(provider.GetRequiredService(ctor.GetParameters()[0].ParameterType), typeof(First));
}

static void ReadAll(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
{
    foreach (var ctor in type.GetConstructors())
        foreach (var parameter in ctor.GetParameters())
            Check(provider.GetRequiredService(parameter.ParameterType), typeof(Loop));
}

static void ReadCached(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
{
    foreach (var ctor in type.GetConstructors())
        Check(Plan.Build(ctor).Resolve(provider, 0), typeof(Cached));
}

static void ReadSelected(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors |
        DynamicallyAccessedMemberTypes.NonPublicConstructors)] Type type)
{
    var selected = type.GetConstructor([typeof(ILeaf<Chosen>), typeof(int)])!;
    Check(provider.GetRequiredService(selected.GetParameters()[0].ParameterType), typeof(Chosen));
    var hidden = type.GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance,
        null, [typeof(ILeaf<Secret>), typeof(string)], null)!;
    Check(provider.GetRequiredService(hidden.GetParameters()[0].ParameterType), typeof(Secret));
    var missing = type.GetConstructor(BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding,
        null, [typeof(ILeaf<Unused>), typeof(int), typeof(int)], null);
    if (missing is not null)
    {
        provider.GetRequiredService(missing.GetParameters()[0].ParameterType);
        throw new InvalidOperationException("An exact constructor lookup widened an argument");
    }
}

static void Inspect([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
{
    foreach (var ctor in type.GetConstructors())
        foreach (var parameter in ctor.GetParameters())
            Console.WriteLine(parameter.ParameterType.Name);
}

public static class Plan
{
    // Follow two out parameters, a captured array and a readonly getter.
    // The second parameter is inspected but never requested.
    public static Func<IServiceProvider, object> Create(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
    {
        Forward(type, out var selected);
        var parameters = selected.GetParameters();
        return provider =>
        {
            var slot = new Slot(parameters[0].ParameterType, parameters[1].ParameterType);
            if (slot.Ignored == typeof(object)) throw new InvalidOperationException();
            return provider.GetRequiredService(slot.Service);
        };
    }

    private static void Forward(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
        out ConstructorInfo result)
    {
        Select(type, out var selected);
        result = selected;
    }

    private static void Select(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
        out ConstructorInfo result)
        => result = type.GetConstructors()[0];

    private readonly struct Slot(Type service, Type ignored)
    {
        public Type Service { get; } = service;
        public Type Ignored { get; } = ignored;
    }

    public interface IStep { object Resolve(IServiceProvider provider, int index); }
    public static IStep Build(ConstructorInfo ctor) => new Step(ctor);
    private sealed class Step : IStep
    {
        public readonly ParameterInfo[] Arguments;
        internal Step(ConstructorInfo ctor) => Arguments = ctor.GetParameters();
        public object Resolve(IServiceProvider provider, int index)
            => provider.GetRequiredService(Arguments[index].ParameterType);
    }
}

public interface IValue { Type Kind { get; } }
public interface ILeaf<T> : IValue { }
public sealed class Leaf<T> : ILeaf<T> { public Type Kind => typeof(T); }
public sealed class Consumer<T>(ILeaf<T> leaf) { public ILeaf<T> Leaf => leaf; }
public sealed class Pair { public Pair(ILeaf<First> first, ILeaf<Ignored> ignored) { } }
public sealed class Indirect { public Indirect(ILeaf<Delayed> service, ILeaf<Unused> ignored) { } }
public sealed class Overloaded
{
    public Overloaded(ILeaf<Chosen> service, long number) { }
    public Overloaded(ILeaf<Ignored> service, string other) { }
    public Overloaded(ILeaf<Unused> service, long number, int index) { }
    private Overloaded(ILeaf<Secret> service, string other) { }
}
public sealed class Chosen;
public sealed class Secret;
public sealed class Delayed;
public sealed class Unused;
public sealed class First;
public sealed class Loop;
public sealed class Cached;
public sealed class Cold;
public sealed class Ignored;
public sealed class Factory;
public sealed class Ink(string name) { public string Name => name; }
public sealed class Preferred
{
    public string Value { get; }

    [ActivatorUtilitiesConstructor]
    public Preferred([FromKeyedServices("accent")] Ink keyed, string tag, Ink plain)
        => Value = keyed.Name + ":" + tag + ":" + plain.Name;

    public Preferred(Ink first, string tag, Ink second, Ink third) => Value = "longer";
}
public sealed class Duplicate
{
    [ActivatorUtilitiesConstructor] public Duplicate(string tag) { }
    [ActivatorUtilitiesConstructor] public Duplicate(string tag, Ink ink) { }
}
