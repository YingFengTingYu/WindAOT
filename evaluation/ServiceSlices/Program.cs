using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddSingleton(typeof(IColor<>), typeof(Color<>));
services.AddKeyedScoped(typeof(IShade<>), "ink", typeof(Shade<>));
using var provider = services.BuildServiceProvider();
Palette.Read(provider, typeof(Poster), false);
Palette.Read(provider, typeof(Card), true);
Palette.Choose(provider, typeof(Swatch), false);
Palette.Choose(provider, typeof(Swatch), true);
// Constructor availability must come from a request, not a type identity.
Console.WriteLine(typeof(Color<Supplied>) != typeof(Color<Unselected>)
    && typeof(Color<NotPublic>) != typeof(Color<StaticOnly>));

public static class Palette
{
    public static void Choose(IServiceProvider provider,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type owner,
        bool second)
    {
        var constructor = owner.GetConstructors()[0];
        // The join precedes ParameterType. Both arms supply a service and
        // neither uses the first parameter.
        var parameter = second ? constructor.GetParameters()[2] : constructor.GetParameters()[1];
        var color = provider.GetRequiredService(parameter.ParameterType);
        if (second ? color is not IColor<Blue> : color is not IColor<Red>)
            throw new InvalidOperationException();
        Console.WriteLine(second ? "Blue OK" : "Red OK");
    }

    public static void Read(IServiceProvider provider,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors |
            DynamicallyAccessedMemberTypes.PublicMethods)] Type owner, bool keyed)
    {
        MethodInfo? match = null;
        foreach (var m in owner.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            if (string.Equals(m.Name, "Paint", StringComparison.Ordinal)
                || string.Equals(m.Name, "Tint", StringComparison.Ordinal))
                match = match == null ? m : throw new AmbiguousMatchException();
        if (match == null) throw new MissingMethodException();
        new Plan(owner, match, match.GetParameters()).Run(provider, keyed);
    }

    private sealed class Plan
    {
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        private readonly Type _owner;
        private readonly MethodInfo _method;
        private readonly ParameterInfo[] _parameters;

        public Plan([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type owner,
            MethodInfo method, ParameterInfo[] parameters)
        {
            _owner = owner;
            _method = method;
            _parameters = parameters;
        }

        public void Run(IServiceProvider provider, bool keyed)
        {
            var item = ActivatorUtilities.CreateInstance(provider, _owner);
            Prepare<object>(_method, _parameters, keyed)(item, provider);
        }
    }

    private static Action<T, IServiceProvider> Prepare<T>(MethodInfo method, ParameterInfo[] parameters, bool keyed)
        => (instance, provider) =>
        {
            var values = new object?[parameters.Length];
            values[0] = new Manual();
            for (int i = 1; i < parameters.Length; i++)
            {
                var type = parameters[i].ParameterType;
                values[i] = keyed ? ((IKeyedServiceProvider)provider).GetKeyedService(type, "ink")
                    : provider.GetService(type);
            }
            method.Invoke(instance, values);
        };
}

public interface IColor<T> { Type Kind { get; } }
public sealed class Color<T> : IColor<T> { public Type Kind => typeof(T); }
public interface IShade<T> : IColor<T>;
public sealed class Shade<T> : IShade<T> { public Type Kind => typeof(T); }
public sealed class Supplied;
public sealed class Red;
public sealed class Blue;
public sealed class Swatch
{
    public Swatch(IColor<Supplied> supplied, IColor<Red> red, IColor<Blue> blue) { }
}
public sealed class Manual : IColor<Supplied> { public Type Kind => typeof(Supplied); }
public sealed class Unselected;
public sealed class NotPublic;
public sealed class StaticOnly;
public sealed class Back;
public sealed class Ink;
public sealed class Poster(IColor<Back> backing) : Page<Poster>(backing);
public abstract class Page<T>(IColor<Back> backing)
{
    public void Paint(IColor<Supplied> supplied, IColor<T> color)
    {
        if (supplied is not Manual || color.Kind != typeof(T) || backing.Kind != typeof(Back))
            throw new InvalidOperationException();
        Console.WriteLine("Paint OK");
    }

    public void paint(IColor<Supplied> supplied, IColor<Unselected> other) { }
    public static void Tint(IColor<Supplied> supplied, IColor<StaticOnly> other) { }
}
public sealed class Card
{
    public void Tint(IColor<Supplied> supplied, IShade<Ink> shade)
    {
        if (supplied is not Manual || shade.Kind != typeof(Ink)) throw new InvalidOperationException();
        Console.WriteLine("Tint OK");
    }

    private void Paint(IColor<Supplied> supplied, IColor<NotPublic> other) { }
}
