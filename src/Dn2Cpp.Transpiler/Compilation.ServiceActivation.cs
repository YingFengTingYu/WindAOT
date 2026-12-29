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

    // All built-in type registrations eventually construct a ServiceDescriptor.
    // Follow its two Type parameters together through the actual call sites.
    // A constant on one side can be carried through further forwarding calls.
    private readonly record struct RegistrationOperand(int Position, ServiceOwner? Fixed = null);
    private readonly record struct Registration(RegistrationOperand Service, RegistrationOperand Implementation);
    private readonly HashSet<(MethodInfo Method, Registration Binding)> _registrations = new();
    private readonly Queue<(Registration Binding, TypeParameterFlow<MethodInfo>.Call Call)> _registrationCalls = new();

    private void BindRegistration(MethodInfo method, Registration pair)
    {
        if (pair.Service.Fixed is { } service && pair.Implementation.Fixed is { } implementation)
        {
            RegisterService(service, implementation);
            return;
        }
        if (_registrations.Add((method, pair)))
            _typeParameterFlow.WatchCalls(method, call => _registrationCalls.Enqueue((pair, call)));
    }

    private void ForwardRegistration(Registration binding, TypeParameterFlow<MethodInfo>.Call call)
    {
        var app = new ReflectionApplication
        {
            Method = call.Caller, Summary = call.Summary, Canonical = ContextIsCanonical(call.Caller.Context),
        };

        List<RegistrationOperand> ResolveOperand(RegistrationOperand operand)
        {
            if (operand.Fixed is not null) return [operand];
            var value = call.Argument(operand.Position);
            var result = new List<RegistrationOperand>();
            foreach (int position in value.TypeParameters ?? [])
                result.Add(new(position));
            foreach (var item in Resolve(app, value).Items)
            {
                if (item.Inherited) continue;
                if (item is { Kind: REntityKind.Definition, Assembly: { } module })
                    result.Add(new(-1, new ServiceOwner(module, item.Definition)));
                else if (item is { Kind: REntityKind.Type, Type.Class: { } cls })
                    result.Add(new(-1, new ServiceOwner(cls)));
            }
            return result;
        }

        var services = ResolveOperand(binding.Service);
        if (services.Count == 0) return;
        if (binding.Service == binding.Implementation)
        {
            foreach (var self in services) BindRegistration(call.Caller, new(self, self));
            return;
        }
        var implementations = ResolveOperand(binding.Implementation);
        // Merging two independent sets at a branch does not give us pairwise
        // evidence. Never form a Cartesian product of unrelated registrations.
        if (services.Count != 1 && implementations.Count != 1) return;
        foreach (var service in services)
            foreach (var implementation in implementations)
                BindRegistration(call.Caller, new(service, implementation));
    }

    private enum ServiceUse { None, Resolve, Activate, Middleware }

    private static ServiceUse ServiceUseFor(MethodInfo method) =>
        (method.Module.AssemblyName, method.DeclaringClass.FullName, method.Name) switch
        {
            // Follow Type through the actual forwarding calls. Stop at the service
            // interfaces or the concrete provider's entry points (which construct
            // a ServiceIdentifier instead of calling the interface).
            (DiAssembly, DiNamespace + "ISupportRequiredService", "GetRequiredService") or
            (DiAssembly, DiNamespace + "IKeyedServiceProvider", "GetKeyedService" or "GetRequiredKeyedService") or
            ("System.ComponentModel", "System.IServiceProvider", "GetService") or
            ("Microsoft.Extensions.DependencyInjection", DiNamespace + "ServiceProvider", "GetService" or "GetKeyedService" or "GetRequiredKeyedService")
                when method.IsPublic && !method.IsStatic => ServiceUse.Resolve,
            // The middleware binder stores its Type in a field before calling
            // ActivatorUtilities. The public call still has the exact owner.
            ("Microsoft.AspNetCore.Http.Abstractions", "Microsoft.AspNetCore.Builder.UseMiddlewareExtensions", "UseMiddleware")
                => ServiceUse.Middleware,
            _ => ServiceUse.None,
        };

    private readonly HashSet<(MethodInfo Method, int Parameter, ServiceUse Use, ServiceOwner? Wrapper)> _serviceParameters = new();
    private readonly Queue<(ServiceUse Use, TypeParameterFlow<MethodInfo>.Input Input, ServiceOwner? Wrapper)> _serviceInputs = new();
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

    private void WatchServiceInput(MethodInfo method, int parameter, ServiceUse use, ServiceOwner? wrapper = null)
    {
        if (_serviceParameters.Add((method, parameter, use, wrapper)))
            _typeParameterFlow.Watch(method, parameter, input => _serviceInputs.Enqueue((use, input, wrapper)));
    }

    private void NoteServiceInputs(ReflectionApplication app, RValue value, ServiceUse use, ServiceOwner? wrapper = null)
    {
        // Helpers can forward e.g. typeof(IEnumerable<>).MakeGenericType(serviceType).
        // Keep the definition with its own argument; the element alone would miss
        // registrations for the closed wrapper itself.
        if (use == ServiceUse.Resolve && wrapper is null && value.Count != 0)
            foreach (var shape in GenericActivation.For(app.Summary, value))
            {
                if (shape.Projection != TypeProjection.Identity) continue;
                var token = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(shape.Definition);
                if (ResolveTypeTokenForScan(app.Method.Module, token, app.Method.Context)
                    is { Kind: TypeKind.Template, TemplateModule: { } module } template
                    && module.Reader.GetTypeDefinition(template.TemplateHandle).GetGenericParameters().Count == 1)
                    WatchServiceInput(app.Method, shape.Parameter, use, new ServiceOwner(module, template.TemplateHandle));
            }
        foreach (var item in Resolve(app, value).Items)
        {
            if (item.Inherited) continue;
            var type = item.Kind == REntityKind.Template ? ExactTemplateType(item)
                : item.Kind == REntityKind.Type ? item.Type : null;
            if (wrapper is { } generic)
            {
                if (type is null || type.IsVoid || type.Kind is TypeKind.ByRef or TypeKind.Pointer
                    || ContainsCanonPlaceholder(type) || ContainsOpenGenerics(type)
                    || StaticReflectionType(generic.Module, generic.Definition, [type]) is not { } closed)
                    continue;
                type = TypeDesc.MakeClass(closed);
                NoteTypeIdentityClosure(type);
            }
            if (type?.Class is { } owner) NoteServiceUse(use, owner);
        }
    }

    private void ObserveServiceInput(ReflectionApplication app, RValue value, ServiceUse use)
    {
        NoteServiceInputs(app, value, use);
        foreach (var parameter in value.TypeParameters ?? [])
            WatchServiceInput(app.Method, parameter, use);
    }

    private void NoteServiceTypeArgument(ReflectionApplication app, MethodInfo method, RTypeArgumentSite site)
    {
        var use = ServiceUseFor(method);
        if (use != ServiceUse.None)
        {
            ObserveServiceInput(app, site.Argument, use);
            return;
        }
        if (site.Parameter != 0 || method.Module.AssemblyName != DiAssembly ||
            method.DeclaringClass.FullName != DiNamespace + "ServiceDescriptor" || method.Name != ".ctor")
            return;
        var parameters = method.Signature.ParameterTypes;
        int impl = parameters is [_, { IsObject: true }, ..] ? 2 : 1;
        // An instance or factory registration never describes a type to construct.
        if (parameters.Length > impl && AttrProvider.IsSystemType(parameters[0])
            && AttrProvider.IsSystemType(parameters[impl]))
            BindRegistration(method, new(new(0), new(impl)));
    }

    private bool ApplyPendingServiceCalls()
    {
        bool changed = false;
        while (_registrationCalls.TryDequeue(out var registration))
            ForwardRegistration(registration.Binding, registration.Call);
        while (_serviceInputs.TryDequeue(out var forwarded))
        {
            var (use, input, wrapper) = forwarded;
            NoteServiceInputs(new ReflectionApplication
            {
                Method = input.Caller, Summary = input.Summary, Canonical = ContextIsCanonical(input.Caller.Context),
            }, input.Argument, use, wrapper);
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
                // Match Type.GetMethods(Public | Instance), including inherited
                // methods with their declaring type's closed parameter types.
                foreach (var entry in SelectMembers(owner, LookupMemberKind.Method, null,
                             ReflectionApis.PublicInstance, null, -1))
                {
                    if (entry.Method is not { Name: "Invoke" or "InvokeAsync" } method) continue;
                    var parameters = method.EnsureSignature().Signature.ParameterTypes;
                    for (int i = 1; i < parameters.Length; i++)
                        if (parameters[i].Class is { } service) RequestService(service, call.Request);
                }
            }
            if (!_activatedServices.Add(owner)) continue;
            changed = true;
            // The closed input's DAM contract already preserves constructors.
            // Only an open registration introduces a new concrete owner here.
            if (closed is null)
            {
                NoteTypeIdentityClosure(TypeDesc.MakeClass(owner));
                ReachAccessedMembers(owner, AccessedMembers.PublicConstructors);
            }
            foreach (var ctor in EnsureShape(owner).Methods)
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
