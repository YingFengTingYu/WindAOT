using Microsoft.Extensions.DependencyInjection;

static class Program
{
    static void Main()
    {
        var services = new ServiceCollection();
        Register(services);
        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        var consumer = first.ServiceProvider.GetRequiredService<IConsumer>();
        var again = first.ServiceProvider.GetRequiredService<IConsumer>();
        var other = second.ServiceProvider.GetRequiredService<IConsumer>();
        Console.WriteLine(!ReferenceEquals(consumer, again));
        Console.WriteLine(ReferenceEquals(consumer.Writer, again.Writer));
        Console.WriteLine(!ReferenceEquals(consumer.Writer, other.Writer));
        Console.WriteLine(ReferenceEquals(consumer.Writer.Log, other.Writer.Log));
        Console.WriteLine(provider.GetService<Log<Green>>()?.Kind == typeof(Green));
        var pair = (IPair<Red, Blue>)provider.GetRequiredService(typeof(IPair<Red, Blue>));
        Console.WriteLine(pair.Left == typeof(Red) && pair.Right == typeof(Blue));

        // These identities must exist, but no service request uses these tuples.
        Console.WriteLine(typeof(Writer<Green>) != typeof(Log<Red>));
        Console.WriteLine(typeof(Pair<Blue, Red>) != typeof(IPair<Blue, Red>));
        DescriptorServices.Run();
    }

    static void Register(IServiceCollection services)
    {
        services.AddSingleton(typeof(Log<>));
        services.AddScoped(typeof(IWriter<>), typeof(Writer<>));
        services.AddTransient<IConsumer, Consumer>();
        services.AddTransient(typeof(IPair<,>), typeof(Pair<,>));
    }
}

sealed class Red;
sealed class Green;
sealed class Blue;
sealed class Log<T> { public Type Kind => typeof(T); }
interface IWriter<T> { Log<T> Log { get; } }
sealed class Writer<T>(Log<T> log) : IWriter<T> { public Log<T> Log { get; } = log; }
interface IConsumer { IWriter<Blue> Writer { get; } }
sealed class Consumer(IWriter<Blue> writer) : IConsumer { public IWriter<Blue> Writer { get; } = writer; }
interface IPair<T, U>
{
    Type Left { get; }
    Type Right { get; }
}
sealed class Pair<T, U> : IPair<T, U>
{
    public Type Left => typeof(T);
    public Type Right => typeof(U);
}
