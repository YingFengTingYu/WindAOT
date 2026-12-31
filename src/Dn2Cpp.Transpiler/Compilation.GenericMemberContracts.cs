using System.Reflection.Metadata;
using AccessedMembers = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly Dictionary<(Module, EntityHandle), (int Index, AccessedMembers Members)[]> _genericParameterContracts = new();
    private readonly Dictionary<(Module, TypeDefinitionHandle), AccessedMembers> _typeMemberContracts = new();
    private readonly HashSet<ClassInfo> _contractTypes = new();
    private readonly Queue<ClassInfo> _pendingContractTypes = new();
    private readonly HashSet<ClassInfo> _getTypeReceivers = new();
    private readonly HashSet<ClassInfo> _appliedTypeContracts = new();
    private int _typeAllocationCursor;
    private readonly HashSet<(ClassInfo, AccessedMembers, bool)> _genericMemberDemands = new();
    private readonly Queue<(ClassInfo Owner, AccessedMembers Members, bool Inherited)> _pendingGenericParameterContracts = new();

    private void NoteMethodContracts(MethodInfo method)
    {
        NoteTypeContracts(method.DeclaringClass);
        if (method.Handle.IsNil)
            return;
        NoteDynamicDependencySource(method.DeclaringClass, method.Handle);
        var signature = method.Signature;
        NoteTypeContracts(signature.ReturnType);
        foreach (var parameter in signature.ParameterTypes)
            NoteTypeContracts(parameter);
        var args = method.Context.MethodArgs;
        if (args.Length != 0)
            NoteGenericParameterContracts(method.Module, method.Handle, args);
    }

    private void NoteTypeContracts(ClassInfo type)
    {
        if (!type.Handle.IsNil && _contractTypes.Add(type))
        {
            NoteEmbeddedOwnerUse(type.Module.Index);
            _pendingContractTypes.Enqueue(type);
        }
    }

    private void NoteDeclaringTypeContracts(ClassInfo nested)
    {
        // DeclaringType exposes the enclosing definition even when no call names it.
        var module = nested.Module;
        var row = module.Reader.GetTypeDefinition(nested.Handle);
        for (var owner = row.GetDeclaringType(); !owner.IsNil; owner = module.Reader.GetTypeDefinition(owner).GetDeclaringType())
            if (module.ClassMap.TryGetValue(owner, out var declaring) && TypeMemberContract(module, owner) != AccessedMembers.None)
                NoteForceEmit(declaring);
    }

    private AccessedMembers TypeMemberContract(Module module, TypeDefinitionHandle handle)
    {
        var key = (module, handle);
        if (_typeMemberContracts.TryGetValue(key, out var members))
            return members;
        var reader = module.Reader;
        var type = reader.GetTypeDefinition(handle);
        members = ReflectionCoreContracts.GetDeclaredTypeAccessedMembers(reader, handle);
        _typeMemberContracts.Add(key, members);
        // Substitution changes member signatures, but each annotation belongs to a definition.
        if (ResolveTypeDefRefSpec(module, type.BaseType) is ({ } baseModule, var baseType))
            members |= TypeMemberContract(baseModule, baseType);
        foreach (var row in type.GetInterfaceImplementations())
            if (ResolveTypeDefRefSpec(module, reader.GetInterfaceImplementation(row).Interface) is ({ } itfModule, var itf))
                members |= TypeMemberContract(itfModule, itf);
        _typeMemberContracts[key] = members;
        return members;
    }

    private void NoteGenericParameterContracts(Module module, EntityHandle owner, TypeDesc[] args)
    {
        // Canonical instances may share a body, but only a concrete argument
        // carries a preservation obligation. Model formation alone is not use.
        if (!_genericParameterContracts.TryGetValue((module, owner), out var contracts))
        {
            var reader = module.Reader;
            var parameters = owner.Kind == HandleKind.TypeDefinition
                ? reader.GetTypeDefinition((TypeDefinitionHandle)owner).GetGenericParameters()
                : reader.GetMethodDefinition((MethodDefinitionHandle)owner).GetGenericParameters();
            List<(int, AccessedMembers)>? annotated = null;
            foreach (var handle in parameters)
            {
                var row = reader.GetGenericParameter(handle);
                var members = ReflectionCoreContracts.GenericParameterMembers(reader, row);
                if (members != AccessedMembers.None)
                    (annotated ??= new()).Add((row.Index, members));
            }
            _genericParameterContracts[(module, owner)] = contracts = annotated?.ToArray()
                ?? Array.Empty<(int, AccessedMembers)>();
        }

        foreach (var arg in args)
            NoteTypeContracts(arg);
        foreach (var (index, members) in contracts)
        {
            if ((uint)index >= (uint)args.Length)
                continue;
            var arg = args[index];
            if (ContainsCanonPlaceholder(arg) || ContainsGenericVar(arg)
                || AccessedTypeOwner(arg, out bool inherited) is not { } target)
                continue;
            var demand = (target, members, inherited);
            if (_genericMemberDemands.Add(demand))
                _pendingGenericParameterContracts.Enqueue(demand);
        }
    }

    private void NoteTypeContracts(TypeDesc type)
    {
        if (type.TemplateModule is { } module) NoteEmbeddedOwnerUse(module.Index);
        if (type.Class is { } cls)
            NoteTypeContracts(cls);
        else if (type.FunctionSignature is { } function)
            foreach (var part in function.Types)
                NoteTypeContracts(part);
        else if (type.Element is { } element)
            NoteTypeContracts(element);
    }

    // Object.GetType applies the annotation of its static receiver to
    // allocated implementations. A typeof, field or signature alone does
    // not imply that a class or one of its subtypes was instantiated.
    private void NoteGetTypeReceiver(ReflectionApplication app, RSite site)
    {
        var method = app.Method;
        if (ReflectionMembers != ReflectionMemberPolicy.Roots
            || !GetReflectionSummarizer(method.Module).IsCoreCall(site.Token, "Object")) return;
        // Like NativeAOT's IntrinsicId.Object_GetType, a bare identity helper
        // does not itself request a reflection scan. A member operation (e.g.
        // Type.BaseType), a type argument or an annotated output can do so.
        var summary = app.Summary;
        if (summary.TypeArgumentSites.Length == 0 && summary.TypeWrites.Length == 0
            && !summary.Sites.Any(s => s.Api.Op is not (ReflectionOp.ObjectGetType
                or ReflectionOp.GetTypeFromHandle or ReflectionOp.MemberFromHandle)))
            return;
        void Observe(ClassInfo? receiver)
        {
            // Sealed static types already have an exact typeof-style result.
            if (receiver is { Handle.IsNil: false, IsSealed: false }
                && TypeMemberContract(receiver.Module, receiver.Handle) != AccessedMembers.None
                && _getTypeReceivers.Add(receiver))
                _typeAllocationCursor = 0;
        }
        void ObserveToken(int token)
        {
            if (token != 0)
                Observe(ResolveTypeTokenForScan(method.Module, System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(token),
                    method.Context)?.Class);
        }
        ObserveToken(site.StaticReceiverType);
        if (site.Receiver.Unknown >= 0 && app.Summary.Unknowns[site.Receiver.Unknown].Reason == UnknownReason.ThisType)
            Observe(method.DeclaringClass);
        foreach (int id in site.Receiver.Alternatives ?? [])
            if (app.Summary.Terms[id] is { Kind: TermKind.ExactObject, Token: var token })
                ObserveToken(token);
    }

    private bool ApplyGetTypeContracts()
    {
        if (_getTypeReceivers.Count == 0) return false;
        int before = _appliedTypeContracts.Count;
        int end = _allocatedTypeOrder.Count;
        while (_typeAllocationCursor < end)
        {
            var type = _allocatedTypeOrder[_typeAllocationCursor++];
            if (type.Handle.IsNil || !IsUserModule(type.Module) || _appliedTypeContracts.Contains(type)
                || TypeMemberContract(type.Module, type.Handle) == AccessedMembers.None)
                continue;
            var bases = BaseChain(type);
            if (!bases.Any(_getTypeReceivers.Contains) && !ReflectedInterfaces(type).Any(_getTypeReceivers.Contains))
                continue;
            // GetType never returns an interface. Its annotation flows to
            // the concrete class. Annotated bases have their own private rows.
            foreach (var owner in bases)
                if (!owner.Handle.IsNil && IsUserModule(owner.Module) && _appliedTypeContracts.Add(owner))
                {
                    var members = TypeMemberContract(owner.Module, owner.Handle);
                    if (members != AccessedMembers.None) ReachAccessedMembers(owner, members);
                }
        }
        return before != _appliedTypeContracts.Count;
    }

    internal bool ApplyPendingMemberContracts()
    {
        bool appliedDependencies = ApplyPendingDynamicDependencies();
        appliedDependencies |= ApplyListedAttributeContracts();
        appliedDependencies |= ReplayMethodAttributeReads();
        appliedDependencies |= ReplayDescriptorAttributeReads();
        appliedDependencies |= ReplayReceiverMethodLookups();
        appliedDependencies |= ReplayInterfaceMaps();
        appliedDependencies |= ReplayGenericReflectionCalls();
        appliedDependencies |= ApplyPendingServiceCalls();
        appliedDependencies |= ApplyGetTypeContracts();
        if (_pendingContractTypes.Count == 0 && _pendingGenericParameterContracts.Count == 0)
            return appliedDependencies;
        while (_pendingContractTypes.Count > 0)
        {
            // A newly named specialization learns its projected base and interfaces
            // when its shape is completed. Only reachable uses enter this queue.
            var type = EnsureShape(_pendingContractTypes.Dequeue());
            ApplyDynamicDependencyTemplates(type);
            NoteDynamicInterfaceImplementation(type);
            if (type.GenericArity != 0)
                NoteGenericParameterContracts(type.Module, type.Handle, type.Context.TypeArgs);
            if (type.BaseClass is { } parent)
                NoteTypeContracts(parent);
            foreach (var contract in type.Interfaces)
                NoteTypeContracts(contract);
            var members = TypeMemberContract(type.Module, type.Handle);
            if (members != AccessedMembers.None
                && (ReflectionMembers != ReflectionMemberPolicy.Roots || !IsUserModule(type.Module)))
                ReachAccessedMembers(type, members);
        }
        while (_pendingGenericParameterContracts.Count > 0)
        {
            var request = _pendingGenericParameterContracts.Dequeue();
            ReachAccessedMembers(request.Owner, request.Members, request.Inherited);
        }
        return true;
    }
}
