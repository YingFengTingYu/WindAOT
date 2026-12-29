using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

var registrations = new ServiceCollection();
registrations.AddTransient(typeof(IItem<>), typeof(Item<>));
using var provider = registrations.BuildServiceProvider();
Lookup(provider, typeof(Methods<Named>));
Selected(provider, typeof(Derived));
Filtered(provider, typeof(Options), true);
Filtered(provider, typeof(Options), false);
int count = 0;
foreach (var method in typeof(Branches).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
{
    if (!string.Equals(method.Name, "Left", StringComparison.Ordinal))
        Check(provider, method.GetParameters()[1].ParameterType, typeof(FalsePath));
    else
        Check(provider, method.GetParameters()[0].ParameterType, typeof(TruePath));
    var expected = string.Equals(method.Name, "Left", StringComparison.Ordinal) ? typeof(First) : typeof(Second);
    Check(provider, method.GetParameters()[2].ParameterType, expected);
    if (string.Equals("Right", method.Name, StringComparison.Ordinal))
        Check(provider, method.GetParameters()[3].ParameterType, typeof(Reversed));
    if (string.Equals(method.Name, "rIgHt", StringComparison.OrdinalIgnoreCase))
        Check(provider, method.GetParameters()[4].ParameterType, typeof(MixedCase));

    var local = method;
    Replace(ref local);
    if (string.Equals(local.Name, "Right", StringComparison.Ordinal))
        Check(provider, local.GetParameters()[0].ParameterType, typeof(Cold));
    count++;
}
if (count != 2 || typeof(Item<Cold>) == typeof(Item<Ignored>)) throw new InvalidOperationException();
try
{
    var ambiguous = typeof(Overloads).GetMethod("Run")!;
    Check(provider, ambiguous.GetParameters()[0].ParameterType, typeof(Cold));
    throw new InvalidOperationException("Expected an ambiguous lookup");
}
catch (AmbiguousMatchException) { }
var exact = typeof(Overloads).GetMethod("Run", [typeof(IItem<Specific>)])!;
Check(provider, exact.GetParameters()[0].ParameterType, typeof(Specific));
Console.WriteLine("Service projections OK");

static void Replace(ref MethodInfo method) => method = typeof(Branches).GetMethod("Left")!;

static void Lookup(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type)
{
    var selected = type.GetMethod("Run")!;
    Check(provider, selected.GetParameters()[1].ParameterType, typeof(Named));
}

static void Selected(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type)
{
    MethodInfo? selected = null;
    foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
    {
        if (string.Equals(method.Name, "Begin", StringComparison.Ordinal)
            || string.Equals(method.Name, "Run", StringComparison.Ordinal))
        {
            if (selected is not null) throw new InvalidOperationException("Ambiguous method");
            selected = method;
        }
    }
    Check(provider, selected!.GetParameters()[1].ParameterType, typeof(Inherited));
}

// The SDK trimmer requires both visibilities when flags depend on control flow.
static void Filtered(IServiceProvider provider,
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods |
        DynamicallyAccessedMemberTypes.NonPublicMethods)] Type type, bool instance)
{
    const BindingFlags local = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    const BindingFlags statics = BindingFlags.Public | BindingFlags.Static;
    var exact = type.GetMethod("Apply", [typeof(IItem<Exact>)])!;
    Check(provider, exact.GetParameters()[0].ParameterType, typeof(Exact));
    var generic = type.GetMethod("Apply", 1, local, null, [typeof(IItem<Generic>)], null)!;
    if (generic.GetGenericArguments().Length != 1) throw new InvalidOperationException("Wrong generic overload");
    Check(provider, generic.GetParameters()[0].ParameterType, typeof(Generic));
    var pick = type.GetMethod("Pick", instance ? local : statics | BindingFlags.FlattenHierarchy)!;
    Check(provider, pick.GetParameters()[0].ParameterType, instance ? typeof(Local) : typeof(Lifted));
    var access = type.GetMethod("Access", instance ? local : BindingFlags.NonPublic | BindingFlags.Static)!;
    Check(provider, access.GetParameters()[0].ParameterType, instance ? typeof(Local) : typeof(Hidden));
    try
    {
        var ambiguous = type.GetMethod("Pick")!;
        Check(provider, ambiguous.GetParameters()[0].ParameterType, typeof(Cold));
        throw new InvalidOperationException("Expected an ambiguous inherited lookup");
    }
    catch (AmbiguousMatchException) { }
    var wider = type.GetMethod("Widen", local | BindingFlags.ExactBinding, null,
        [typeof(IItem<Cold>), typeof(int)], null);
    if (wider is not null)
    {
        Check(provider, wider.GetParameters()[0].ParameterType, typeof(Cold));
        throw new InvalidOperationException("Exact binding widened a parameter");
    }
    int found = 0;
    // IgnoreCase on GetMethods does not change the subsequent ordinal comparison.
    foreach (var method in type.GetMethods(instance ? local : local | BindingFlags.IgnoreCase))
        if (string.Equals(method.Name, "Å键Ω", StringComparison.Ordinal))
        {
            Check(provider, method.GetParameters()[0].ParameterType, typeof(Ordinal));
            found++;
        }
    foreach (var method in type.GetMethods(statics))
        if (string.Equals("sEnD", method.Name, StringComparison.OrdinalIgnoreCase))
        {
            Check(provider, method.GetParameters()[0].ParameterType, typeof(Folded));
            found++;
        }
    // Intersect both tests on the same method. The folded test alone also
    // matches a different service. The contradictory branch is unreachable.
    foreach (var method in type.GetMethods(local))
        if (string.Equals(method.Name, "nEsT", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals("Nest", method.Name, StringComparison.Ordinal))
            {
                Check(provider, method.GetParameters()[0].ParameterType, typeof(Nested));
                found++;
            }
            if (string.Equals(method.Name, "Pick", StringComparison.Ordinal))
                Check(provider, method.GetParameters()[0].ParameterType, typeof(Cold));
        }
    if (found != 3) throw new InvalidOperationException("Missing projected method");
}

static void Check(IServiceProvider provider, Type service, Type expected)
{
    if (((IValue)provider.GetRequiredService(service)).Kind != expected)
        throw new InvalidOperationException("Wrong service argument");
}

interface IValue { Type Kind { get; } }
interface IItem<T> : IValue;
sealed class Item<T> : IItem<T> { public Type Kind => typeof(T); }
class Methods<T>
{
    public void Run(IItem<Ignored> first, IItem<T> requested) { }
    public void Ignore(IItem<Ignored> first, IItem<Cold> unused) { }
}
sealed class Derived : Methods<Inherited>;
sealed class Branches
{
    public void Left(IItem<TruePath> left, object unused, IItem<First> joined, IItem<Cold> ignored, object unused2) { }
    public void Right(IItem<Cold> unused, IItem<FalsePath> right, IItem<Second> joined,
        IItem<Reversed> selected, IItem<MixedCase> folded) { }
}
sealed class Overloads
{
    public void Run(IItem<Specific> service) { }
    public void Run(IItem<Cold> unavailable, int unused) { }
}
class BaseOptions
{
    public void Pick(IItem<Cold> ignored) { }
    public static void Send(IItem<Cold> ignored) { }
    public static void Pick(IItem<Lifted> service) { }
}
sealed class Options : BaseOptions
{
    public void Apply(IItem<Exact> service) { }
    public void Apply<T>(IItem<Generic> service) { }
    public void Apply<T, U>(IItem<Generic> service) { }
    public void Nest(IItem<Nested> service) { }
    public void nest(IItem<Cold> ignored) { }
    public void Widen(IItem<Cold> ignored, long value) { }
    public void Apply(IItem<Ignored> ignored) { }
    public void Pick(IItem<Local> service) { }
    public void Access(IItem<Local> service) { }
    private static void Access(IItem<Hidden> service) { }
    public static void Access(IItem<Cold> ignored) { }
    private void Access(IItem<Ignored> ignored) { }
    public void Å键Ω(IItem<Ordinal> service) { }
    public void å键Ω(IItem<Cold> ignored) { }
    public static void Send(IItem<Folded> service) { }
}
sealed class Exact;
sealed class Generic;
sealed class Nested;
sealed class Local;
sealed class Hidden;
sealed class Lifted;
sealed class Ordinal;
sealed class Folded;
sealed class Named;
sealed class Inherited;
sealed class Cold;
sealed class Ignored;
sealed class TruePath;
sealed class FalsePath;
sealed class First;
sealed class Second;
sealed class Reversed;
sealed class MixedCase;
sealed class Specific;
