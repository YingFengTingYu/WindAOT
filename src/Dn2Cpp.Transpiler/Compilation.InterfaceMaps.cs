using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;
using System.Text;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Keep a map even for an empty marker interface. Dispatch alone is insufficient
    // for types which are only mentioned by typeof, and for static virtual members.
    internal readonly Dictionary<(ClassInfo Target, ClassInfo Contract),
        List<(MethodInfo Declaration, MethodInfo? Implementation)>> InterfaceMaps = new();

    private readonly record struct MapOperand(int Position, ClassInfo? Type = null);
    private readonly HashSet<(MethodInfo, MapOperand, MapOperand)> _forwardedMaps = new();
    private readonly Queue<(TypeParameterFlow<MethodInfo>.Call Call, MapOperand Target, MapOperand Contract)> _mapCalls = new();

    // Keep both Type arguments associated with the same call as they cross
    // helper methods. Combining the two unions would retain unrelated pairs.
    private void NoteInterfaceMaps(ReflectionApplication app, RValue receivers, RValue contracts,
        ClassInfo? boundTarget = null, ClassInfo? boundContract = null)
    {
        List<MapOperand> Operands(RValue value, ClassInfo? fixedType)
        {
            if (fixedType is not null) return [new(-1, fixedType)];
            var result = new List<MapOperand>();
            foreach (int position in value.TypeParameters ?? [])
                result.Add(new(position));
            var resolved = Resolve(app, value);
            foreach (var type in ClassesOf(resolved))
                result.Add(new(-1, type));
            if (resolved.Items.Any(e => e is { Kind: REntityKind.Type, Type.Kind: TypeKind.SZArray or TypeKind.MDArray })
                && FindClassByFullName("System.Array") is { } array)
                result.Add(new(-1, array));
            return result;
        }
        var types = Operands(receivers, boundTarget);
        var interfaces = Operands(contracts, boundContract);
        foreach (var target in types)
            foreach (var contract in interfaces)
            {
                if (target.Type is { } t && contract.Type is { } itf)
                    NoteInterfaceMap(t, itf);
                else if (_forwardedMaps.Add((app.Method, target, contract)))
                    _typeParameterFlow.WatchCalls(app.Method, call => _mapCalls.Enqueue((call, target, contract)));
            }
    }

    private bool ReplayInterfaceMaps()
    {
        int before = InterfaceMaps.Count;
        while (_mapCalls.TryDequeue(out var next))
        {
            var (call, target, contract) = next;
            var app = new ReflectionApplication
            {
                Method = call.Caller, Summary = call.Summary, Canonical = ContextIsCanonical(call.Caller.Context),
            };
            NoteInterfaceMaps(app, call.Argument(target.Position), call.Argument(contract.Position), target.Type, contract.Type);
        }
        return InterfaceMaps.Count != before;
    }

    private void NoteInterfaceMap(ClassInfo target, ClassInfo contract)
    {
        if (target.IsInterface || target.Handle.IsNil || !contract.IsInterface
            || contract.Handle.IsNil || InterfaceMaps.ContainsKey((target, contract)))
            return;
        EnsureCompleted(target);
        EnsureCompleted(contract);
        var implemented = ImplementsInterface(target, contract) ? contract : FirstVariantInterfaceOrNull(target, contract);
        if (implemented is null)
            return;
        EnsureCompleted(implemented);
        var slots = new List<(MethodInfo, MethodInfo?)>();
        InterfaceMaps.Add((target, contract), slots);
        NoteTypeIdentityClosure(TypeDesc.MakeClass(target));
        NoteTypeIdentityClosure(TypeDesc.MakeClass(contract));
        NoteReflectionMetadataOwner(target);
        NoteReflectionMetadataOwner(contract);
        EmitRowOwnerInFull(target);
        foreach (var declaration in LookupMethods(contract).Where(m => m.IsVirtual)
            .OrderBy(m => m.IsStatic).ThenBy(m => SRME.GetRowNumber(m.Handle)))
        {
            var selected = MapInterfaceImplementation(target, implemented, declaration);
            KeepMapMethod(declaration);
            if (selected is not null && selected != declaration)
                KeepMapMethod(selected);
            slots.Add((declaration, selected));
        }
    }

    private MethodInfo? MapInterfaceImplementation(ClassInfo target, ClassInfo implemented, MethodInfo declaration)
    {
        int arity = GenericParameterCount(declaration);
        if (arity == 0)
        {
            var slot = implemented == declaration.DeclaringClass ? declaration : MethodOf(implemented, declaration.Handle)!;
            if (!slot.IsStatic)
                return ResolveItfImplOrNull(target, slot);
            return ResolveStaticVirtualImpl(target, slot, out var ambiguous)
                ?? (ambiguous || slot.IsAbstract ? null : slot);
        }
        // Compare open signatures using the dispatch resolver, without putting
        // a synthetic instantiation containing method variables in the image.
        var method = GenericMethodDefinition(implemented, declaration.Handle);
        bool conflict;
        if (method.IsStatic)
        {
            if (StaticVirtualTemplate(target, method, arity, false, out conflict) is { } match)
                return GenericMethodDefinition(match.Owner, match.Body);
        }
        else
        {
            var slot = new GvmDispatch { Gvm = method, Decl = implemented,
                MethodArgs = Enumerable.Range(0, arity).Select(i => TypeDesc.MakeGenericVar(i, true)).ToArray() };
            if (InterfaceGvmClassImplOrNull(slot, target, definitionOnly: true) is { } impl)
                return impl;
            if (FindDerivedInterfaceGenericMethodTemplate(target, method, out conflict) is { } inherited)
                return GenericMethodDefinition(inherited.Interface, inherited.Body);
        }
        return conflict || method.IsAbstract ? null : method;
    }

    private void KeepMapMethod(MethodInfo method)
    {
        var owner = method.DeclaringClass;
        NoteReflectionMetadataOwner(owner);
        EmitRowOwnerInFull(owner);
        if (IsOpenGenericMethod(method))
        {
            if (_reflectionListedDefinitions.Add((owner, method.Handle)))
                KeepReflectionBaseChain(method);
            return;
        }
        ListReflectionRow(method);
        _reflectionNamedSelections.Add(method);
        InvokeTarget(method);
    }
}

internal sealed partial class CppEmitter
{
    private void EmitReflectionInterfaceMaps(StringBuilder sb)
    {
        if (_c.InterfaceMaps.Count == 0)
            return;
        var maps = new List<string>();
        foreach (var ((target, contract), slots) in _c.InterfaceMaps
            .OrderBy(p => p.Key.Target.CppTypeInfoName, StringComparer.Ordinal)
            .ThenBy(p => p.Key.Contract.CppTypeInfoName, StringComparer.Ordinal))
        {
            string rows = "nullptr";
            if (slots.Count > 0)
            {
                rows = "interface_map_slots_" + maps.Count;
                sb.AppendLine($"    static const Dn2CppInterfaceMapSlot {rows}[] = {{");
                foreach (var (declaration, selected) in slots)
                {
                    string owner = selected is null ? "nullptr" : TypeInfoRef(selected.DeclaringClass, "mapped implementation");
                    int token = selected is null ? 0 : SRME.GetToken(selected.Handle);
                    sb.AppendLine($"        {{ {SRME.GetToken(declaration.Handle)}, {owner}, {token} }},");
                }
                sb.AppendLine("    };");
            }
            maps.Add($"{{ {TypeInfoRef(target, "mapped receiver")}, {TypeInfoRef(contract, "mapped interface")}, {rows}, {slots.Count} }}");
        }
        sb.AppendLine("    static const Dn2CppInterfaceMap interface_maps[] = {");
        foreach (string map in maps)
            sb.AppendLine($"        {map},");
        sb.AppendLine("    };");
        sb.AppendLine($"    dn2cpp_set_interface_maps(interface_maps, {maps.Count});");
    }
}

internal sealed partial class MethodCompiler
{
    private void EmitGetInterfaceMap(TypeDesc result)
    {
        if (result.Class is not { FullName: "System.Reflection.InterfaceMapping" } map)
            throw new NotSupportedException("Type.GetInterfaceMap requires CoreLib's InterfaceMapping value type.");
        Comp.EnsureCompleted(map);
        Comp.NoteForceEmit(map);
        string contract = NewTemp("Dn2CppType*");
        string target = NewTemp("Dn2CppType*");
        Emit($"{contract} = {Cast(Pop(), "Dn2CppType*")};");
        Emit($"{target} = {Cast(Pop(), "Dn2CppType*")};");
        string declarations = NewTemp("Dn2CppArrayRef*");
        string implementations = NewTemp("Dn2CppArrayRef*");
        Emit($"dn2cpp_type_get_interface_map({target}, {contract}, &{declarations}, &{implementations});");
        var methods = map.Fields.Single(f => !f.IsStatic && f.Name == "InterfaceMethods");
        var element = methods.Type.Element!;
        Comp.NoteArrayEnumerableElement(element);
        string array = PreciseArrayTypeInfoExpr(element);
        Emit($"{declarations}->type = {array};");
        Emit($"{implementations}->type = {array};");
        string value = NewTemp(map.CppStructName);
        void Set(string name, string expr)
        {
            var field = map.Fields.Single(f => !f.IsStatic && f.Name == name);
            Emit($"{value}.{field.CppAccess} = ({CppTypes.FieldOf(field)}){expr};");
        }
        Set("TargetType", target);
        Set("InterfaceType", contract);
        Set("InterfaceMethods", declarations);
        Set("TargetMethods", implementations);
        PushEntry(new StackEntry(value, StackKind.Struct, map.CppStructName) { StaticType = result });
    }
}
