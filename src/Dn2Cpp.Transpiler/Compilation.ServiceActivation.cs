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

    private static bool ServiceRegistration(MethodInfo method) =>
        method.Module.AssemblyName == DiAssembly && (method.DeclaringClass.FullName, method.Name) is
            (DiNamespace + "ServiceCollectionServiceExtensions", "AddSingleton" or "AddScoped" or "AddTransient")
            or (DiNamespace + "Extensions.ServiceCollectionDescriptorExtensions", "TryAddSingleton" or "TryAddScoped" or "TryAddTransient");

    private static bool ServiceResolution(MethodInfo method) =>
        method.Module.AssemblyName == DiAssembly && method.DeclaringClass.FullName == DiNamespace + "ServiceProviderServiceExtensions"
            && method.Name is "GetService" or "GetRequiredService" or "GetServices";

    private void NoteGenericServiceCall(MethodInfo method, TypeDesc[] args)
    {
        if (method.Module.AssemblyName != DiAssembly || ContextIsCanonical(method.Context)) return;
        if (ServiceResolution(method) && args is [{ Class: { } request }])
            RequestService(request);
        else if (ServiceRegistration(method) && method.Signature.ParameterTypes.Length == 1
            && args is [{ Class: { } service }, ..] && args[^1].Class is { } implementation)
            RegisterService(new(service), new(implementation));
    }

    private void NoteServiceTypeArgument(ReflectionApplication app, MethodInfo method, int index)
    {
        var sites = app.Summary.TypeArgumentSites;
        var site = sites[index];
        if (ServiceResolution(method) || method.Name == "GetService" &&
            (method.Module.AssemblyName, method.DeclaringClass.FullName) is
                ("System.ComponentModel", "System.IServiceProvider") or
                ("Microsoft.Extensions.DependencyInjection", DiNamespace + "ServiceProvider"))
        {
            foreach (var item in Resolve(app, site.Argument).Items)
                if (item is { Kind: REntityKind.Type, Type.Class: { } request, Inherited: false })
                    RequestService(request);
            return;
        }
        // Skip factory and instance overloads. Pair adjacent Type operands of
        // this one instruction, never independently collected sets of types.
        if (!ServiceRegistration(method) || site.Parameter != 1) return;
        var parameters = method.Signature.ParameterTypes;
        if (parameters.Length is not (2 or 3) || !AttrProvider.IsSystemType(parameters[^1])) return;
        if (parameters.Length == 2)
        {
            foreach (var item in Resolve(app, site.Argument).Items)
                if (Owner(item) is { } self) RegisterService(self, self);
        }
        else if (index + 1 < sites.Length && sites[index + 1] is { Parameter: 2 } next
            && next.Offset == site.Offset && next.Token == site.Token)
        {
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
            if (owner is null || !_activatedServices.Add(owner)) continue;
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
