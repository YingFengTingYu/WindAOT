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

    private readonly record struct ServiceImplementation(ServiceOwner Owner, AccessedMembers Members);
    private sealed record ServiceRequest(ClassInfo Service, ServiceRequest? Parent);

    private sealed class ServiceSlot
    {
        public readonly HashSet<ServiceImplementation> Implementations = new();
        public readonly Dictionary<ClassInfo, ServiceRequest> Requests = new();
    }

    private readonly Dictionary<ServiceOwner, ServiceSlot> _serviceSlots = new();
    private readonly Queue<(ServiceImplementation Implementation, ServiceRequest Request)> _pendingServiceCalls = new();
    private readonly HashSet<ClassInfo> _activatedServices = new();

    private ServiceSlot ServiceSlotFor(ServiceOwner service)
    {
        if (!_serviceSlots.TryGetValue(service, out var slot))
            _serviceSlots.Add(service, slot = new());
        return slot;
    }

    private void RegisterService(ServiceOwner service, ServiceImplementation implementation)
    {
        if ((service.Closed is null) != (implementation.Owner.Closed is null)) return;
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
    private readonly record struct Registration(RegistrationOperand Service, RegistrationOperand Implementation,
        AccessedMembers Members);
    private readonly HashSet<(MethodInfo Method, Registration Binding)> _registrations = new();
    private readonly Queue<(Registration Binding, TypeParameterFlow<MethodInfo>.Call Call)> _registrationCalls = new();

    private void BindRegistration(MethodInfo method, Registration pair)
    {
        if (pair.Service.Fixed is { } service && pair.Implementation.Fixed is { } implementation)
        {
            RegisterService(service, new(implementation, pair.Members));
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
            foreach (var self in services) BindRegistration(call.Caller, new(self, self, binding.Members));
            return;
        }
        var implementations = ResolveOperand(binding.Implementation);
        // Merging two independent sets at a branch does not give us pairwise
        // evidence. Never form a Cartesian product of unrelated registrations.
        if (services.Count != 1 && implementations.Count != 1) return;
        foreach (var service in services)
            foreach (var implementation in implementations)
                BindRegistration(call.Caller, new(service, implementation, binding.Members));
    }

    // These provider interfaces accept the service identity as their first
    // argument. A key can itself be a Type, but does not identify a request.
    // Match a direct call to a provider by its interface map. A public shadow
    // with the same signature need not implement the slot.
    private bool ResolvesService(MethodInfo method)
    {
        if (!method.IsPublic || method.IsStatic || !method.IsVirtual) return false;
        var signature = method.EnsureSignature().Signature;
        var parameters = signature.ParameterTypes;
        if (signature.GenericParameterCount != 0 || !signature.ReturnType.IsObject
            || parameters.Length is < 1 or > 2 || !AttrProvider.IsSystemType(parameters[0])
            || parameters.Length == 2 && !parameters[1].IsObject)
            return false;

        static bool MatchesContract(ClassInfo type, int arity) =>
            (type.Module.AssemblyName, type.FullName, arity) is
                ("System.ComponentModel", "System.IServiceProvider", 1) or
                (DiAssembly, DiNamespace + "ISupportRequiredService", 1) or
                (DiAssembly, DiNamespace + "IKeyedServiceProvider", 2);

        var owner = method.DeclaringClass;
        if (owner.IsInterface) return MatchesContract(owner, parameters.Length);
        foreach (var contract in GetInterfaceClosure(EnsureShape(owner)).Ordered)
        {
            if (!MatchesContract(contract, parameters.Length)) continue;
            foreach (var slot in EnsureShape(contract).Methods)
                if (slot.IsVirtual && !slot.IsStatic && ResolveItfImplOrNull(owner, slot) == method)
                    return true;
        }
        return false;
    }

    private readonly record struct ServiceSignature(MethodInfo Method, ReflectionSummary Summary, int Types);
    // Constructor lists have no member name. A nonconstant parameter
    // index selects any slot, an exact index selects just that argument.
    private readonly record struct ServiceParameter(string? Name, int Flags, int Index, bool Single,
        int Arity, ServiceSignature? Signature, int First = 0);
    private readonly record struct ServiceDemand(ServiceOwner? Wrapper = null, ServiceParameter? Member = null,
        int? ConstructorSlot = null, int? ParameterStart = null);
    private readonly HashSet<(MethodInfo Method, int Parameter, ServiceDemand Demand)> _serviceParameters = new();
    private readonly Queue<(ServiceDemand Demand, TypeParameterFlow<MethodInfo>.Input Input)> _serviceInputs = new();
    // The creation method and its delegate body can have different generic
    // contexts. Connect their reads and writes by the closed field identity.
    private readonly Dictionary<(ClassInfo, FieldInfo), TypeParameterFlow<MethodInfo>.Parameter> _serviceArrays = new();
    private readonly HashSet<(TypeParameterFlow<MethodInfo>.Parameter, int)> _serviceArrayReads = new();

    private TypeParameterFlow<MethodInfo>.Parameter ServiceArrayField(MethodInfo method, int token)
    {
        var key = RgctxResolveField(method.Module, System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(token),
            method.Context, method.DeclaringClass);
        if (!_serviceArrays.TryGetValue(key, out var input))
            _serviceArrays.Add(key, input = new());
        return input;
    }

    private readonly HashSet<Action<TypeParameterFlow<MethodInfo>.Input>> _serviceConsumers = new();
    private readonly Dictionary<(MethodInfo, int), ClassInfo> _resolvedReceivers = new();
    private readonly List<(MethodInfo Slot, MethodInfo Caller, ReflectionSummary Summary, RTypeArgumentSite Site)> _serviceCalls = new();

    private void WatchServiceInput(MethodInfo method, int parameter, ServiceDemand demand)
    {
        if (!_serviceParameters.Add((method, parameter, demand))) return;
        Action<TypeParameterFlow<MethodInfo>.Input> observer = input => _serviceInputs.Enqueue((demand, input));
        if (demand == default) _serviceConsumers.Add(observer);
        _typeParameterFlow.Watch(method, parameter, observer);
    }

    // A name-only lookup can hide an inherited method with the same
    // signature, but cannot select between different signatures. Do not
    // discard a request for a signature we cannot prove to be ambiguous.
    private bool AmbiguousServiceMethod(List<REntity> methods)
    {
        if (methods.Count < 2 || methods[0].Method is not { } first || first.Handle.IsNil) return false;
        var parameters = ReflectionSignature(first).ParameterTypes;
        for (int i = 1; i < methods.Count; i++)
        {
            if (methods[i].Method is not { } other || other.Handle.IsNil) continue;
            if (first.DeclaringClass == other.DeclaringClass && first.Handle != other.Handle) return true;
            var others = ReflectionSignature(other).ParameterTypes;
            if (parameters.Length != others.Length) return true;
            for (int n = 0; n < parameters.Length; n++)
                if (BinderDecides(parameters[n]) && BinderDecides(others[n]) && !BinderSame(parameters[n], others[n]))
                    return true;
        }
        return false;
    }

    // Only a ParameterType passed to a service consumer requests the
    // constructor input. Follow member arguments back through direct calls,
    // including when a private wrapper caches ctor.GetParameters().
    private void ObserveConstructorServices(ReflectionApplication app, RValue constructors, int index)
    {
        var summary = app.Summary;
        var terms = summary.Terms;
        foreach (var origin in constructors.MemberParameters ?? [])
            if (_typeParameterFlow.Owner(app.Method, origin) is { } method)
                WatchServiceInput(method, origin.Position, new(ConstructorSlot: index));

        foreach (int id in constructors.Alternatives ?? [])
        {
            var lookup = terms[id];
            int receiver, flags;
            ServiceSignature? signature = null;
            if (lookup is { Kind: TermKind.Lookup, Number: (long)ReflectionOp.GetConstructor,
                    Children: [var subject, < 0, var maskId, var types, ..] } && types >= 0)
            {
                // Keep the signature in its original context. In particular,
                // GetConstructor(types) is not a request for every overload.
                ArgumentTuples(ResolveTerm(app, types), out bool complete);
                if (!complete) continue;
                signature = new(app.Method, summary, types);
                (receiver, flags) = (subject, maskId);
            }
            else if (lookup is { Kind: TermKind.Element, Children: [var list] } && list >= 0
                && terms[list] is { Kind: TermKind.Enumeration, Number: (long)ReflectionOp.GetConstructors,
                    Children: [var owner, var options, ..] } enumeration)
            {
                lookup = enumeration;
                (receiver, flags) = (owner, options);
            }
            else continue;
            if (receiver < 0 || flags < 0 || lookup.Token == 0 && lookup.OwnerParameters is null) continue;
            var masks = FlagAlternatives(ResolveTerm(app, flags), ReflectionApis.PublicInstance, out bool known);
            if (!known) continue;
            foreach (int mask in masks)
            {
                if ((mask & ReflectionApis.Instance) == 0) continue;
                var needed = AccessedMembers.None;
                if ((mask & ReflectionApis.Public) != 0) needed |= AccessedMembers.PublicConstructors;
                if ((mask & ReflectionApis.NonPublic) != 0) needed |= AccessedMembers.NonPublicConstructors;
                if (needed == AccessedMembers.None) continue;
                var member = new ServiceParameter(null, mask, index, signature is not null, -1, signature);
                var demand = new ServiceDemand(Member: member);
                NoteServiceInputs(app, summary.ValueOf(receiver), demand);
                foreach (int position in lookup.OwnerParameters ?? [])
                    if ((AttributeParameterMembers(app.Method, position) & needed) == needed)
                        WatchServiceInput(app.Method, position, demand);
            }
        }
    }

    // Project the specific method parameter consumed by a service request.
    // A Type annotation or an enumeration by itself never requests a service.
    private bool ObserveServiceParameters(ReflectionApplication app, RValue value)
    {
        var summary = app.Summary;
        var terms = summary.Terms;
        foreach (int id in value.Alternatives ?? [])
        {
            if (terms[id] is not { Kind: TermKind.TypeOfMember, Number: (long)ReflectionOp.ParameterType,
                    Children: [var parameter] } || parameter < 0)
                continue;
            // A captured list can have a known constructor source as well as
            // a loop field. A join keeps both, just like conditional reads
            // from two different parameter lists.
            var slots = summary.ValueOf(parameter);
            foreach (int read in slots.Alternatives ?? [])
            {
                var slot = terms[read];
                if (slot is { Kind: TermKind.Element, Token: not 0, Children: [_, var start] }
                    && start >= 0 && terms[start] is { Kind: TermKind.Int, Number: >= 0 and <= int.MaxValue } first)
                {
                    var field = ServiceArrayField(app.Method, slot.Token);
                    if (_serviceArrayReads.Add((field, (int)first.Number)))
                    {
                        var demand = new ServiceDemand(ParameterStart: (int)first.Number);
                        TypeParameterFlow<MethodInfo>.Watch(field, input => _serviceInputs.Enqueue((demand, input)));
                    }
                    continue;
                }
                int source;
                if (slot is { Kind: TermKind.Parameter, Number: >= 0 and <= int.MaxValue, Children: [var ownerId] })
                    source = ownerId;
                else if (slot is { Kind: TermKind.Element, Children: [var sequence] } && sequence >= 0
                    && terms[sequence] is { Kind: TermKind.Enumeration, Number: (long)ReflectionOp.GetParameters,
                        Children: [var memberInput, ..] })
                    source = memberInput;
                else continue;
                if (source < 0) continue;
                var candidates = summary.ValueOf(source);
                ObserveConstructorServices(app, new RValue(candidates.Alternatives, candidates.Unknown,
                    memberParameters: terms[source].MemberSources), (int)slot.Number);
                if (slot.Kind != TermKind.Parameter) continue;
                bool soleArgument = value is { IsKnown: true, Count: 1 } && slots is { IsKnown: true, Count: 1 };
                if (!ObserveMethodServices(app, candidates, (int)slot.Number, 0, soleArgument))
                    return false;
            }
        }
        return true;
    }

    private bool ObserveMethodServices(ReflectionApplication app, RValue candidates, int index, int first,
        bool soleArgument)
    {
        var summary = app.Summary;
        var terms = summary.Terms;
        foreach (int method in candidates.Alternatives ?? [])
        {
            int owner, name, flags, signature = -1, arity = -1;
            bool single = terms[method].Kind == TermKind.Lookup;
            if (terms[method] is { Kind: TermKind.Lookup, Number: (long)ReflectionOp.GetMethod,
                    Children: [var subject, var text, var mask, var types, var count, < 0, < 0] })
                (owner, name, flags, signature, arity) = (subject, text, mask, types, count);
            else if (terms[method] is { Kind: TermKind.Element, Children: [var list] } && list >= 0
                && terms[list] is { Kind: TermKind.Enumeration, Number: (long)ReflectionOp.GetMethods,
                    Children: [var receiver, var options, var filter] })
                (owner, name, flags) = (receiver, filter, options);
            else continue;
            if (owner < 0 || name < 0 || flags < 0 || terms[name] is not { Kind: TermKind.Str, Text: { } literal })
                continue;
            var masks = FlagAlternatives(ResolveTerm(app, flags), ReflectionApis.DefaultLookup, out bool flagsKnown);
            if (!flagsKnown) continue;
            // Only a single definite lookup can rule out the entire request.
            // Retain the ordinary union if another arm can return a method.
            if (single && signature < 0 && masks.Count == 1
                && soleArgument && candidates is { IsKnown: true, Count: 1 }
                && terms[owner] is { Kind: TermKind.TypeToken, Number: 0 }
                && ResolveTerm(app, owner) is { Unknown: null, Items: [{ Type.Class: not null, Inherited: false }] }
                && ResolveTerm(app, method) is { Unknown: null } lookup
                && AmbiguousServiceMethod(lookup.Items))
                return false;
            if (terms[owner] is not { Kind: TermKind.Set, OwnerParameters: { } origins }) continue;
            ServiceSignature? operand = null;
            if (signature >= 0)
            {
                ArgumentTuples(ResolveTerm(app, signature), out bool known);
                if (!known) continue;
                operand = new(app.Method, summary, signature);
            }
            if (arity >= 0 && terms[arity].Kind != TermKind.Int) continue;
            // Preserve each complete mask. Combining Instance and Static
            // from separate alternatives can invent a lookup ambiguity.
            foreach (int option in masks)
            {
                var needed = AccessedMembers.None;
                if ((option & ReflectionApis.Public) != 0) needed |= AccessedMembers.PublicMethods;
                if ((option & ReflectionApis.NonPublic) != 0) needed |= AccessedMembers.NonPublicMethods;
                if (needed == AccessedMembers.None || (option & (ReflectionApis.Instance | ReflectionApis.Static)) == 0)
                    continue;
                var member = new ServiceParameter(literal, option, index, single,
                    arity < 0 ? -1 : (int)terms[arity].Number, operand, first);
                foreach (int position in origins)
                    if ((AttributeParameterMembers(app.Method, position) & needed) == needed)
                        WatchServiceInput(app.Method, position, new(Member: member));
            }
        }
        return true;
    }

    private void NoteServiceInputs(ReflectionApplication app, RValue value, ServiceDemand demand)
    {
        var (wrapper, member, constructorSlot, parameterStart) = demand;
        if (parameterStart is { } first)
        {
            foreach (int id in value.Alternatives ?? [])
                if (app.Summary.Terms[id] is { Kind: TermKind.Enumeration, Number: (long)ReflectionOp.GetParameters,
                        Children: [var source, ..] } && source >= 0)
                    ObserveMethodServices(app, app.Summary.ValueOf(source), -1, first, false);
            return;
        }
        if (constructorSlot is { } index)
        {
            ObserveConstructorServices(app, value, index);
            return;
        }
        // Helpers can forward e.g. typeof(IEnumerable<>).MakeGenericType(serviceType).
        // Keep the definition with its own argument; the element alone would miss
        // registrations for the closed wrapper itself.
        if (wrapper is null && member is null && value.Count != 0)
        {
            if (!ObserveServiceParameters(app, value)) return;
            foreach (var shape in GenericActivation.For(app.Summary, value))
            {
                if (shape.Projection != TypeProjection.Identity) continue;
                var token = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(shape.Definition);
                if (ResolveTypeTokenForScan(app.Method.Module, token, app.Method.Context)
                    is { Kind: TypeKind.Template, TemplateModule: { } module } template
                    && module.Reader.GetTypeDefinition(template.TemplateHandle).GetGenericParameters().Count == 1)
                    WatchServiceInput(app.Method, shape.Parameter, new(new ServiceOwner(module, template.TemplateHandle)));
            }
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
            if (type?.Class is not { } owner) continue;
            if (member is not { } selected)
            {
                RequestService(owner);
                continue;
            }
            if (owner.Handle.IsNil || ContainsCanonPlaceholder(owner) || ContainsGenericVar(owner)) continue;
            // The owner comes from the caller, but Type[] tokens belong
            // to the original lookup and its generic context.
            RResolved? types = null;
            if (selected.Signature is { } signature)
                types = ResolveTerm(new ReflectionApplication
                {
                    Method = signature.Method, Summary = signature.Summary,
                    Canonical = ContextIsCanonical(signature.Method.Context),
                }, signature.Types);
            var kind = selected.Name == null ? LookupMemberKind.Constructor : LookupMemberKind.Method;
            var methods = SelectLookupMembers(owner, new TemplateLookup(kind,
                selected.Name, selected.Flags, types, selected.Arity, MostDerived: selected.Single));
            if (selected.Single && types is null && AmbiguousServiceMethod(methods)) continue;
            foreach (var method in methods)
            {
                if (method.Method is not { } target) continue;
                var parameters = target.EnsureSignature().Signature.ParameterTypes;
                if (selected.Index < 0)
                {
                    for (int i = selected.First; i < parameters.Length; i++)
                        if (parameters[i].Class is { } itemType) RequestService(itemType);
                }
                else if (selected.Index < parameters.Length && parameters[selected.Index].Class is { } service)
                    RequestService(service);
            }
        }
    }

    private void ObserveServiceInput(ReflectionApplication app, RValue value)
    {
        var demand = new ServiceDemand();
        NoteServiceInputs(app, value, demand);
        foreach (var parameter in value.TypeParameters ?? [])
            WatchServiceInput(app.Method, parameter, demand);
        foreach (var source in value.MemberParameters ?? [])
            if (_typeParameterFlow.Owner(app.Method, source) is { } method)
                WatchServiceInput(method, source.Position, demand);
    }

    // A private Dictionary<Type, Type> can forward the same constructor
    // contract without using ServiceDescriptor. Pair each registration
    // with the reader of its own field before following either caller.
    private sealed class TypeMap
    {
        internal readonly HashSet<(MethodInfo Method, Registration Pair)> Stores = new();
        internal readonly HashSet<(MethodInfo Method, int Parameter)> Reads = new();
    }

    private readonly Dictionary<(ClassInfo, FieldDefinitionHandle), TypeMap> _typeMaps = new();

    private TypeMap TypeMapFor(ClassInfo owner, FieldDefinitionHandle field)
    {
        if (!_typeMaps.TryGetValue((owner, field), out var map))
            _typeMaps.Add((owner, field), map = new());
        return map;
    }

    private void NoteTypeMapResolver(ReflectionApplication app, RSite site)
    {
        var method = app.Method;
        if (method.Handle.IsNil || site.Receiver.TypeParameters is not [int position]
            || !app.Summary.Sites.Any(s => s.Api.Op == ReflectionOp.ActivatorCreate))
            return;
        var reader = GetReflectionSummarizer(method.Module);
        if (!reader.IsCoreCall(site.Token, "Type")) return;
        foreach (var field in reader.TypeMapReads(method.Handle))
        {
            var map = TypeMapFor(method.DeclaringClass, field);
            if (!map.Reads.Add((method, position)) || map.Stores.Count == 0) continue;
            WatchServiceInput(method, position, default);
            if (map.Reads.Count == 1)
                foreach (var store in map.Stores) BindRegistration(store.Method, store.Pair);
        }
    }

    private void NoteServiceTypeArgument(ReflectionApplication app, MethodInfo method, RTypeArgumentSite site)
    {
        if (site.Parameter == 0 && ResolvesService(method))
        {
            ObserveServiceInput(app, site.Argument);
            if (method.Signature.ParameterTypes.Length == 1
                && app.Summary.TypeArgumentSites.Any(s => s.ReceiverOffset == site.Offset)
                && Resolve(app, site.Argument) is { Unknown: null, Items: [{ Type.Class: { IsInterface: true } itf, Inherited: false }] })
                _resolvedReceivers[(app.Method, site.Offset)] = itf;
            return;
        }
        if (site.ReceiverOffset >= 0 && site.Callvirt && !site.MemberInput && !site.ByReference
            && method.IsAbstract && method.Context.MethodArgs.Length == 0
            && _resolvedReceivers.GetValueOrDefault((app.Method, site.ReceiverOffset)) == method.DeclaringClass)
            _serviceCalls.Add((method, app.Method, app.Summary, site));
        var members = AttributeParameterMembers(method, site.Parameter);
        if (!ReflectionLookupRules.MatchesAccessedMember(members, LookupMemberKind.Constructor,
                LookupVisibility.Public, inherited: false))
            return;
        // An annotation alone does not pair a service and implementation.
        if (method.Name != ".ctor" || method.Module.AssemblyName != DiAssembly
            || method.DeclaringClass.FullName != DiNamespace + "ServiceDescriptor")
        {
            if (GetReflectionSummarizer(method.Module).TypeMapStore(method.Handle) is { } store
                && site.Parameter == store.Value)
            {
                var map = TypeMapFor(method.DeclaringClass, store.Field);
                var pair = new Registration(new(store.Key), new(store.Value), members);
                if (!map.Stores.Add((method, pair)) || map.Reads.Count == 0) return;
                BindRegistration(method, pair);
                if (map.Stores.Count == 1)
                    foreach (var read in map.Reads) WatchServiceInput(read.Method, read.Parameter, default);
            }
            return;
        }
        // The object key (even a Type), factory and instance never occupy
        // either of the two formal Type slots.
        var parameters = method.Signature.ParameterTypes;
        int service = -1;
        for (int i = 0; i < parameters.Length; i++)
        {
            if (i == site.Parameter || !AttrProvider.IsSystemType(parameters[i])) continue;
            if (service >= 0 || AttributeParameterMembers(method, i) != AccessedMembers.None) return;
            service = i;
        }
        if (service >= 0)
            BindRegistration(method, new(new(service), new(site.Parameter), members));
    }

    // A receiver returned by service resolution can forward a Type through
    // an interface. Require its actual registration and dispatch target and
    // proof that this parameter forwards to another unprojected request.
    // The implementation supplies no additional DAM contract for the slot.
    private void ReplayServiceReceivers()
    {
        for (int i = _serviceCalls.Count - 1; i >= 0; i--)
        {
            var (slot, caller, summary, site) = _serviceCalls[i];
            var service = slot.DeclaringClass;
            if (!_usedVirtualDecls.Contains(slot)
                || !_serviceSlots.TryGetValue(new ServiceOwner(service), out var registration)
                || !registration.Requests.ContainsKey(service))
                continue;
            // Single-service resolution selects the last registration at
            // runtime. This set has no registration order. Any possible
            // forwarding target requires the same argument, so replay once.
            foreach (var implementation in registration.Implementations)
            {
                if (implementation.Owner.Closed is not { } owner
                    || !_activatedServices.Contains(owner) || !_allocatedRefTypes.Contains(owner)
                    || !ImplementsInterface(owner, service)
                    || ResolveItfImplOrNull(owner, slot) is not { } target || !Reachable.Contains(target)
                    || !_typeParameterFlow.ObservedBy(target, site.Parameter, _serviceConsumers))
                    continue;
                _serviceCalls.RemoveAt(i);
                ObserveServiceInput(new ReflectionApplication
                {
                    Method = caller, Summary = summary, Canonical = ContextIsCanonical(caller.Context),
                }, site.Argument);
                break;
            }
        }
    }

    private bool ApplyPendingServiceCalls()
    {
        bool changed = false;
        while (_registrationCalls.TryDequeue(out var registration))
            ForwardRegistration(registration.Binding, registration.Call);
        ReplayServiceReceivers();
        while (_serviceInputs.TryDequeue(out var forwarded))
        {
            var (demand, input) = forwarded;
            NoteServiceInputs(new ReflectionApplication
            {
                Method = input.Caller, Summary = input.Summary, Canonical = ContextIsCanonical(input.Caller.Context),
            }, input.Argument, demand);
        }
        while (_pendingServiceCalls.TryDequeue(out var call))
        {
            var (module, definition, closed) = call.Implementation.Owner;
            var tuple = call.Request.Service.Context.TypeArgs;
            // CallSiteFactory.VerifyOpenGenericAotCompatibility rejects value
            // arguments before MakeGenericType. Closed registrations are legal.
            if (closed is null && (module.Reader.GetTypeDefinition(definition).GetGenericParameters().Count != tuple.Length
                || tuple.Any(IsBinderValueType)))
                continue;
            var owner = closed ?? StaticReflectionType(module, definition, tuple);
            if (owner is null) continue;
            // Closed inputs already flow through DAM. Each open registration
            // supplies its own contract to the new concrete owner, even if
            // another service already activated that owner with a different mask.
            if (closed is null)
            {
                NoteTypeIdentityClosure(TypeDesc.MakeClass(owner));
                changed |= ReachAccessedMembers(owner, call.Implementation.Members);
            }
            if (!_activatedServices.Add(owner)) continue;
            changed = true;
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
