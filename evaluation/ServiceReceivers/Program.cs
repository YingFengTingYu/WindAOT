using Microsoft.Extensions.DependencyInjection;

var registrations = new ServiceCollection()
    .AddSingleton(typeof(IColor<>), typeof(Color<>))
    .AddSingleton<IIgnore, SilentReader>()
    .AddSingleton<IIgnore, Silent>();
bool silentLast = args is ["reverse"];
if (silentLast)
    registrations.AddSingleton<IRead, Reader>().AddSingleton<IRead, SilentReader>();
else
    registrations.AddSingleton<IRead, SilentReader>().AddSingleton<IRead, Reader>();
using var services = registrations.BuildServiceProvider();
Read(services, silentLast);
Ignore(services);
Manual(new ManualReader());
GC.KeepAlive(new Other(services));
Console.WriteLine(typeof(Color<Cold>) != typeof(Color<ManualInput>));

static void Read(IServiceProvider services, bool silentLast)
{
    var receiver = (IRead)services.GetService(typeof(IRead))!;
    var ignored = (IIgnore)services.GetService(typeof(IIgnore))!;
    if (ignored.Lookup(typeof(IColor<Cold>)) is not null) throw new InvalidOperationException();
    var hot = receiver.Lookup(typeof(IColor<Hot>));
    var late = receiver.Lookup(typeof(IColor<Late>));
    if (silentLast ? hot is not null || late is not null : hot is not IColor<Hot> || late is not IColor<Late>)
        throw new InvalidOperationException("The last registration should handle a single request");
    Console.WriteLine(silentLast ? "Silent reader OK" : "Resolved reader OK");
}

static void Ignore(IServiceProvider services)
{
    var receiver = (IIgnore)services.GetService(typeof(IIgnore))!;
    if (receiver.Lookup(typeof(IColor<Cold>)) != null)
        throw new InvalidOperationException();
    Console.WriteLine("Unregistered implementation ignored");
}

static void Manual(IRead receiver)
{
    if (receiver.Lookup(typeof(IColor<ManualInput>)) != null)
        throw new InvalidOperationException();
    Console.WriteLine("Caller-owned receiver ignored");
}

public interface IColor<T> { Type Kind { get; } }
public sealed class Color<T> : IColor<T> { public Type Kind => typeof(T); }
public sealed class Hot;
public sealed class Late;
public sealed class Cold;
public sealed class ManualInput;
public interface IRead { object? Lookup(Type type); }
public interface IIgnore { object? Lookup(Type type); }
public sealed class Reader(IServiceProvider services) : IRead
{
    object? IRead.Lookup(Type type) => services.GetService(type);
}
public sealed class SilentReader : IRead, IIgnore
{
    public object? Lookup(Type type) => null;
}
public sealed class ManualReader : IRead
{
    public object? Lookup(Type type) => null;
}
public sealed class Silent : IIgnore
{
    public object? Lookup(Type type) => null;
}
public sealed class Other(IServiceProvider services) : IIgnore
{
    public object? Lookup(Type type) => services.GetService(type);
}
