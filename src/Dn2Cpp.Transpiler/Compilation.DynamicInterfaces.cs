using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Managed entry points for casts and interface dispatch.  The unmanaged
    // overloads take stack handles private to CoreCLR and are not used here.
    internal (ClassInfo Contract, MethodInfo Test, MethodInfo Get)? DynamicInterfaceHelpers { get; private set; }

    private readonly List<(ClassInfo Type, CustomAttributeHandle Marker)> _dynamicInterfaceCandidates = new();
    internal readonly HashSet<ClassInfo> DynamicInterfaceImplementations = new();

    private void NoteDynamicInterfaceReceiver(ClassInfo cls)
    {
        if (DynamicInterfaceHelpers is not null || cls.IsValueType || cls.IsInterface)
            return;
        var contract = GetInterfaceClosure(cls).Ordered.FirstOrDefault(i =>
            i.Module.AssemblyName == "System.Private.CoreLib"
            && i.FullName == "System.Runtime.InteropServices.IDynamicInterfaceCastable");
        if (contract is null) return;
        var helpers = FindClassByFullName("System.Runtime.InteropServices.DynamicInterfaceCastableHelpers");
        if (helpers is null || helpers.Module != contract.Module)
            throw new NotSupportedException("Missing CoreLib DynamicInterfaceCastableHelpers");
        var methods = helpers.EnsureMembers().Methods;
        MethodInfo Select(string name, bool test) =>
            methods.SingleOrDefault(m => m.IsStatic && m.Name == name && m.Rva != 0 && m.PInvoke is null
                && m.Signature.Header.RawValue == 0 && m.Signature.GenericParameterCount == 0
                && m.Signature.ParameterTypes.Length == (test ? 3 : 2)
                && m.Signature.ParameterTypes[0].Class == contract
                && m.Signature.ParameterTypes[1].Class is { FullName: "System.RuntimeType" } runtimeType
                && runtimeType.Module == contract.Module
                && (test ? m.Signature.ParameterTypes[2].Primitive == PrimitiveTypeCode.Boolean
                    && m.Signature.ReturnType.Primitive == PrimitiveTypeCode.Boolean
                    : m.Signature.ReturnType.Class == runtimeType))
            ?? throw new NotSupportedException($"Missing managed DynamicInterfaceCastableHelpers.{name}");
        var test = Select("IsInterfaceImplemented", test: true);
        var get = Select("GetInterfaceImplementation", test: false);
        DynamicInterfaceHelpers = (contract, test, get);
        NoteReferencedType(contract);
        NoteInterfaceUse(contract);
        Reach(test);
        Reach(get);
        foreach (var (type, marker) in _dynamicInterfaceCandidates)
            ReachDynamicInterface(type, marker);
        _dynamicInterfaceCandidates.Clear();
    }

    private CustomAttributeHandle DynamicInterfaceMarker(ClassInfo type)
    {
        if (!type.IsInterface || type.Handle.IsNil || ContainsCanonPlaceholder(type) || ContainsGenericVar(type))
            return default;
        var reader = type.Module.Reader;
        var attrs = reader.GetTypeDefinition(type.Handle).GetCustomAttributes();
        foreach (var handle in attrs)
        {
            var attr = reader.GetCustomAttribute(handle);
            if (AttributeTypeName(reader, attr) !=
                "System.Runtime.InteropServices.DynamicInterfaceCastableImplementationAttribute"
                || DeclaringDefinitionOf(type.Module, attr.Constructor)?.Module.AssemblyName != "System.Private.CoreLib")
                continue;
            return handle;
        }
        return default;
    }

    private void NoteDynamicInterfaceImplementation(ClassInfo type)
    {
        var marker = DynamicInterfaceMarker(type);
        if (marker.IsNil) return;
        if (DynamicInterfaceHelpers is not null)
            ReachDynamicInterface(type, marker);
        else
            _dynamicInterfaceCandidates.Add((type, marker));
    }

    // The returned interface supplies method bodies, not an allocation.
    // Join it with actual callvirt/ldvirtftn uses in either discovery order.
    private void ReachDynamicInterface(ClassInfo impl, CustomAttributeHandle marker)
    {
        if (!DynamicInterfaceImplementations.Add(impl)) return;
        // The validation helper calls IsDefined. Only the marker identity
        // is needed for this check, so do not root its constructor here.
        _filteredFrameworkRows.Add((impl.Module, marker));
        EnsureCompleted(impl);
        NoteForceEmit(impl);
        foreach (var decl in _usedVirtualDecls.ToArray())
            if (decl.DeclaringClass.IsInterface && ImplementsInterface(impl, decl.DeclaringClass))
                ReachVirtualImpl(impl, decl);
    }

    private void ReachDynamicInterfaceSlot(MethodInfo decl)
    {
        if (!decl.DeclaringClass.IsInterface || DynamicInterfaceImplementations.Count == 0) return;
        foreach (var impl in DynamicInterfaceImplementations.ToArray())
            if (ImplementsInterface(impl, decl.DeclaringClass))
                ReachVirtualImpl(impl, decl);
    }
}
