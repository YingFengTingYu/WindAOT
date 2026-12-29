using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddSingleton(typeof(ILeaf<>), typeof(Leaf<>));
services.AddKeyedScoped(typeof(IKeyedLeaf<>), "request", typeof(KeyedLeaf<>));
services.AddScoped<IMiddlewareFactory, MiddlewareFactory>();
services.AddScoped<InterfacePath>();
services.AddScoped<IRegisteredPath, RegisteredPath>();
services.AddScoped<UnusedInterfacePath>();
using var provider = services.BuildServiceProvider();

if (args.Length == 0 || args[0] == "generic")
{
    var app = new ApplicationBuilder(provider);
    app.UseMiddleware<GenericPath>();
    Check(app, 211);
    Console.WriteLine("Inherited InvokeAsync and constructor OK");
}
if (args.Length == 0 || args[0] == "typed")
{
    var app = new ApplicationBuilder(provider);
    app.UseMiddleware(typeof(TypePath));
    Check(app, 212);
    Console.WriteLine("Inherited keyed Invoke OK");
}

if (args.Length == 0 || args[0] == "factory")
{
    var app = new ApplicationBuilder(provider);
    app.UseMiddleware<InterfacePath>();
    Check(app, 213);
    Console.WriteLine("Explicit interface OK");

    var service = new ApplicationBuilder(provider);
    service.UseMiddleware<IRegisteredPath>();
    Check(service, 214);
    Console.WriteLine("Registered interface OK");
}

// Metadata identities alone must not request these services.
Console.WriteLine(typeof(Leaf<Unrelated>) != typeof(Leaf<NeverUsed>)
    && typeof(Leaf<UnusedDependency>) != typeof(Leaf<Unrelated>)
    && typeof(UnusedPath) != typeof(TypePath));

static void Check(ApplicationBuilder app, int expected)
{
    int calls = 0;
    app.Run(context =>
    {
        if (context.Response.StatusCode != expected)
            throw new InvalidOperationException("Middleware did not run");
        calls++;
        return Task.CompletedTask;
    });
    var pipeline = app.Build();
    using var scope = app.ApplicationServices.CreateScope();
    var request = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
    pipeline(request).GetAwaiter().GetResult();
    if (calls != 1) throw new InvalidOperationException("Expected one terminal call");
}

public interface ILeaf<T> { Type Kind { get; } }
public sealed class Leaf<T> : ILeaf<T> { public Type Kind => typeof(T); }
public interface IKeyedLeaf<T> : ILeaf<T> { }
public sealed class KeyedLeaf<T> : IKeyedLeaf<T> { public Type Kind => typeof(T); }
public sealed class Constructor;
public sealed class Unrelated;
public sealed class NeverUsed;

public sealed class GenericPath(RequestDelegate next, ILeaf<Constructor> ctor)
    : Inherited<GenericPath>(next, ctor);

public abstract class Inherited<T>(RequestDelegate next, ILeaf<Constructor> ctor)
{
    public Task InvokeAsync(HttpContext context, ILeaf<T> leaf)
    {
        if (leaf.Kind != typeof(T) || ctor.Kind != typeof(Constructor))
            throw new InvalidOperationException("Wrong injected service");
        context.Response.StatusCode = 211;
        return next(context);
    }

    public void Ignore(HttpContext context, ILeaf<Unrelated> unused) { }
}

public sealed class TypePath(RequestDelegate next) : KeyedBase(next);

public abstract class KeyedBase(RequestDelegate next)
{
    public Task Invoke(HttpContext context, [FromKeyedServices("request")] IKeyedLeaf<TypePath> leaf)
    {
        if (leaf.Kind != typeof(TypePath)) throw new InvalidOperationException("Wrong keyed service");
        context.Response.StatusCode = 212;
        return next(context);
    }
}

public sealed class UnusedPath(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context, ILeaf<NeverUsed> unused) => next(context);
}

public sealed class InterfaceDependency;
public sealed class RegisteredDependency;
public sealed class UnusedDependency;

public sealed class InterfacePath(ILeaf<InterfaceDependency> service) : IMiddleware
{
    Task IMiddleware.InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (service.Kind != typeof(InterfaceDependency)) throw new InvalidOperationException();
        context.Response.StatusCode = 213;
        return next(context);
    }
}

// The service identity has no constructors. Its factory must request the
// registered implementation before that constructor can require a leaf.
public interface IRegisteredPath : IMiddleware;
public sealed class RegisteredPath(ILeaf<RegisteredDependency> service) : IRegisteredPath
{
    Task IMiddleware.InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (service.Kind != typeof(RegisteredDependency)) throw new InvalidOperationException();
        context.Response.StatusCode = 214;
        return next(context);
    }
}

public sealed class UnusedInterfacePath(ILeaf<UnusedDependency> service) : IMiddleware
{
    Task IMiddleware.InvokeAsync(HttpContext context, RequestDelegate next)
        => throw new InvalidOperationException(service.Kind.Name);
}
