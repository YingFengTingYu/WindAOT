using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

var registrations = new ServiceCollection();
registrations.AddTransient(typeof(IItem<>), typeof(Item<>));
using var provider = registrations.BuildServiceProvider();
Lookup(provider, typeof(Methods<Named>));
Selected(provider, typeof(Derived));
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
