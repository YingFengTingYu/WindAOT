using System.Reflection.Metadata;
using AccessedMembers = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // ServiceDescriptor stores the two Type arguments together. CallSiteFactory
    // later closes the implementation with the requested service's *same* tuple.
    // A typeof or a model instance alone is not a request for that service.
    private const string DiAssembly = "Microsoft.Extensions.DependencyInjection.Abstractions";
    private const string DiNamespace = "Microsoft.Extensions.DependencyInjection.";

    private readonly record struct ServiceOwner(Module Module, TypeDefinitionHandle Definition, ClassInfo? Closed = null)
    {
        public ServiceOwner(ClassInfo owner) : this(owner.Module, owner.Handle, owner) { }
    }

    private sealed record ServiceRequest(ClassInfo Service, ServiceRequest? Parent);

    private sealed class ServiceSlot
    {
        public readonly HashSet<ServiceOwner> Implementations = new();
        public readonly Dictionary<ClassInfo, ServiceRequest> Requests = new();
    }

    private readonly Dictionary<ServiceOwner, ServiceSlot> _serviceSlots = new();
    private readonly Queue<(ServiceOwner Implementation, ServiceRequest Request)> _pendingServiceCalls = new();
    private readonly HashSet<ClassInfo> _activatedServices = new();

    private ServiceSlot ServiceSlotFor(ServiceOwner service)
    {
        if (!_serviceSlots.TryGetValue(service, out var slot))
            _serviceSlots.Add(service, slot = new());
        return slot;
    }

    private void RegisterService(ServiceOwner service, ServiceOwner implementation)
    {
        if ((service.Closed is null) != (implementation.Closed is null)) return;
        var slot = ServiceSlotFor(service);
        if (slot.Implementations.Add(implementation))
            foreach (var request in slot.Requests.Values)
                _pendingServiceCalls.Enqueue((implementation, request));
    }

    private void RequestService(ClassInfo service, ServiceRequest? parent = null)
    {
        if (service.Handle.IsNil || ContainsCanonPlaceholder(service) || ContainsGenericVar(service)) return;
        var request = new ServiceRequest(service, parent);
        Observe(new ServiceOwner(service));
        if (service.Context.TypeArgs.Length == 0) return;
        // A constructor can request the same service with ever deeper arguments.
        // Stop just that expansion. Explicit closed registrations and independent
        // requests for the deeper service remain eligible.
        for (var caller = parent; caller is not null; caller = caller.Parent)
            if (caller.Service.Module == service.Module && caller.Service.Handle == service.Handle
                && caller.Service.GenericDepth < service.GenericDepth)
                return;
        Observe(new ServiceOwner(service.Module, service.Handle));
        if (service.Module.AssemblyName == "System.Private.CoreLib"
            && MethodCompiler.OpenDefBacktickName(service.Module, service.Handle) == "System.Collections.Generic.IEnumerable`1"
            && service.Context.TypeArgs is [{ Class: { } element }])
            RequestService(element, parent);

        void Observe(ServiceOwner owner)
        {
            var slot = ServiceSlotFor(owner);
            if (slot.Requests.TryAdd(service, request))
                foreach (var implementation in slot.Implementations)
                    _pendingServiceCalls.Enqueue((implementation, request));
        }
    }

    // TryAdd / TryAddEnumerable receive an already assembled descriptor. Its
    // creation site is where both type operands are still visible together.
    // The key is an object between those operands. Leave key matching (including
    // null and AnyKey) to the container, retaining alternatives for the same tuple.
    private readonly record struct ServiceRegistration(int ServiceIndex, bool Keyed)
    {
        public int FixedArguments => ServiceIndex + (Keyed ? 1 : 0);
        public int ImplementationIndex => FixedArguments + 1;
    }

    private static ServiceRegistration? RegistrationShape(MethodInfo method)
    {
        if (method.Module.AssemblyName != DiAssembly) return null;
        const string collection = DiNamespace + "ServiceCollectionServiceExtensions";
        const string extensions = DiNamespace + "Extensions.ServiceCollectionDescriptorExtensions";
        const string descriptor = DiNamespace + "ServiceDescriptor";
        return (method.DeclaringClass.FullName, method.Name) switch
        {
            (collection, "AddSingleton" or "AddScoped" or "AddTransient") or
            (extensions, "TryAddSingleton" or "TryAddScoped" or "TryAddTransient") => new(1, false),
            (collection, "AddKeyedSingleton" or "AddKeyedScoped" or "AddKeyedTransient") or
            (extensions, "TryAddKeyedSingleton" or "TryAddKeyedScoped" or "TryAddKeyedTransient") => new(1, true),
            (descriptor, "Singleton" or "Scoped" or "Transient" or "Describe") => new(0, false),
            (descriptor, "KeyedSingleton" or "KeyedScoped" or "KeyedTransient" or "DescribeKeyed") => new(0, true),
            (descriptor, ".ctor") => new(0, method.Signature.ParameterTypes.Length == 4),
            _ => null,
        };
    }

    private enum ServiceUse { None, Resolve, Activate, ResolveOrActivate, Middleware }

    private static ServiceUse ServiceUseFor(MethodInfo method) =>
        (method.Module.AssemblyName, method.DeclaringClass.FullName, method.Name) switch
        {
            (DiAssembly, DiNamespace + "ServiceProviderServiceExtensions", "GetService" or "GetRequiredService" or "GetServices") or
            (DiAssembly, DiNamespace + "ServiceProviderKeyedServiceExtensions", "GetKeyedService" or "GetRequiredKeyedService" or "GetKeyedServices") or
            (DiAssembly, DiNamespace + "IKeyedServiceProvider", "GetKeyedService" or "GetRequiredKeyedService") or
            ("System.ComponentModel", "System.IServiceProvider", "GetService") or
            ("Microsoft.Extensions.DependencyInjection", DiNamespace + "ServiceProvider", "GetService" or "GetKeyedService" or "GetRequiredKeyedService")
                => ServiceUse.Resolve,
            (DiAssembly, DiNamespace + "ActivatorUtilities", "CreateInstance" or "CreateFactory") => ServiceUse.Activate,
            (DiAssembly, DiNamespace + "ActivatorUtilities", "GetServiceOrCreateInstance") => ServiceUse.ResolveOrActivate,
            // The middleware binder stores its Type in a field before calling
            // ActivatorUtilities. The public call still has the exact owner.
            ("Microsoft.AspNetCore.Http.Abstractions", "Microsoft.AspNetCore.Builder.UseMiddlewareExtensions", "UseMiddleware")
                => ServiceUse.Middleware,
            _ => ServiceUse.None,
        };

    private readonly HashSet<(MethodInfo Method, int Parameter, ServiceUse Use)> _serviceParameters = new();
    private readonly Queue<(ServiceUse Use, TypeParameterFlow<MethodInfo>.Input Input)> _serviceInputs = new();
    private readonly HashSet<ClassInfo> _middlewareTypes = new();

    private void NoteServiceUse(ServiceUse use, ClassInfo type)
    {
        if (type.Handle.IsNil || ContainsCanonPlaceholder(type) || ContainsGenericVar(type)) return;
        if (use != ServiceUse.Activate) RequestService(type);
        if (use == ServiceUse.Resolve || type.IsInterface || type.IsAbstract) return;
        // Direct activation is local to this call. It must not register the
        // class as an implementation in an unrelated service collection.
        if (use == ServiceUse.Middleware) _middlewareTypes.Add(type);
        _pendingServiceCalls.Enqueue((new(type), new(type, null)));
    }

    private void NoteServiceInputs(ReflectionApplication app, RValue value, ServiceUse use)
    {
        foreach (var item in Resolve(app, value).Items)
        {
            if (item.Inherited) continue;
            var type = item.Kind == REntityKind.Template ? ExactTemplateType(item)
                : item.Kind == REntityKind.Type ? item.Type : null;
            if (type?.Class is { } owner) NoteServiceUse(use, owner);
        }
    }

    private void NoteGenericServiceCall(MethodInfo method, TypeDesc[] args)
    {
        if (method.Module.AssemblyName is not (DiAssembly or "Microsoft.AspNetCore.Http.Abstractions")
            || ContextIsCanonical(method.Context)) return;
        var use = ServiceUseFor(method);
        if (use != ServiceUse.None && args is [{ Class: { } request }])
            NoteServiceUse(use, request);
        else if (RegistrationShape(method) is { } shape && method.Signature.ParameterTypes.Length == shape.FixedArguments
            && args is [{ Class: { } service }, ..] && args[^1].Class is { } implementation)
            RegisterService(new(service), new(implementation));
    }

    private void NoteServiceTypeArgument(ReflectionApplication app, MethodInfo method, int index)
    {
        var sites = app.Summary.TypeArgumentSites;
        var site = sites[index];
        var use = ServiceUseFor(method);
        if (use != ServiceUse.None)
        {
            NoteServiceInputs(app, site.Argument, use);
            foreach (var parameter in site.Argument.TypeParameters ?? [])
                if (_serviceParameters.Add((app.Method, parameter, use)))
                    _typeParameterFlow.Watch(app.Method, parameter, input => _serviceInputs.Enqueue((use, input)));
            return;
        }
        // Skip factory and instance overloads. Pair adjacent Type operands of
        // this one instruction, never independently collected sets of types.
        if (RegistrationShape(method) is not { } shape || site.Parameter != shape.ServiceIndex) return;
        var parameters = method.Signature.ParameterTypes;
        int impl = shape.ImplementationIndex;
        if (shape.ServiceIndex == 1 && parameters.Length == impl)
        {
            foreach (var item in Resolve(app, site.Argument).Items)
                if (Owner(item) is { } self) RegisterService(self, self);
        }
        else if (parameters.Length > impl && AttrProvider.IsSystemType(parameters[impl]) && index + 1 < sites.Length)
        {
            var next = sites[index + 1];
            if (next.Parameter != impl || next.Offset != site.Offset || next.Token != site.Token) return;
            var services = Resolve(app, site.Argument).Items;
            var implementations = Resolve(app, next.Argument).Items;
            if (services.Count != 1 && implementations.Count != 1) return;
            foreach (var left in services)
                foreach (var right in implementations)
                    if (Owner(left) is { } service && Owner(right) is { } implementation)
                        RegisterService(service, implementation);
        }

        static ServiceOwner? Owner(REntity item) => item switch
        {
            { Kind: REntityKind.Definition, Assembly: { } module, Inherited: false } => new(module, item.Definition),
            { Kind: REntityKind.Type, Type.Class: { } cls, Inherited: false } => new(cls),
            _ => null,
        };
    }

    private bool ApplyPendingServiceCalls()
    {
        bool changed = false;
        while (_serviceInputs.TryDequeue(out var forwarded))
        {
            var (use, input) = forwarded;
            NoteServiceInputs(new ReflectionApplication
            {
                Method = input.Caller, Summary = input.Summary, Canonical = ContextIsCanonical(input.Caller.Context),
            }, input.Argument, use);
        }
        while (_pendingServiceCalls.TryDequeue(out var call))
        {
            var (module, definition, closed) = call.Implementation;
            var tuple = call.Request.Service.Context.TypeArgs;
            // CallSiteFactory.VerifyOpenGenericAotCompatibility rejects value
            // arguments before MakeGenericType. Closed registrations are legal.
            if (closed is null && (module.Reader.GetTypeDefinition(definition).GetGenericParameters().Count != tuple.Length
                || tuple.Any(IsBinderValueType)))
                continue;
            var owner = closed ?? StaticReflectionType(module, definition, tuple);
            if (owner is null) continue;
            if (_middlewareTypes.Remove(owner))
            {
                // The first Invoke parameter is supplied by the request pipeline.
                // Further parameters are services resolved for each request.
                foreach (var method in EnsureShape(owner).Methods)
                {
                    if (!method.IsPublic || method.IsStatic || method.Name is not ("Invoke" or "InvokeAsync")) continue;
                    var parameters = method.EnsureSignature().Signature.ParameterTypes;
                    for (int i = 1; i < parameters.Length; i++)
                        if (parameters[i].Class is { } service) RequestService(service, call.Request);
                }
            }
            if (!_activatedServices.Add(owner)) continue;
            changed = true;
            NoteTypeIdentityClosure(TypeDesc.MakeClass(owner));
            ReachAccessedMembers(owner, AccessedMembers.PublicConstructors);
            foreach (var ctor in owner.Methods)
            {
                if (!ctor.IsPublic || ctor.IsStatic || ctor.Name != ".ctor") continue;
                foreach (var parameter in ctor.EnsureSignature().Signature.ParameterTypes)
                    if (parameter.Class is { } service)
                        RequestService(service, call.Request);
            }
        }
        return changed;
    }
}
