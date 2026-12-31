using System.Collections.Generic;
using System.Linq;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // A callable identity is needed for delegate equality even when none
    // of the delegate types bound to it has its Method property inspected.
    // Connect these facts after all callers and bindings have been emitted.
    private readonly Dictionary<string, HashSet<ClassInfo>> _delegateBindings = new(StringComparer.Ordinal);
    private readonly HashSet<(ClassInfo Type, bool Inexact)> _reflectedDelegateTypes = new();
    private bool _unknownDelegateRead;
    private bool _sawExtensionCall;
    private MethodInfo? _delegateMethodExtension;

    private void NoteDelegateBinding(string symbol, ClassInfo type)
    {
        if (!_delegateBindings.TryGetValue(symbol, out var types))
            _delegateBindings[symbol] = types = new();
        types.Add(type);
    }

    internal static bool IsDelegateMethodExtension(MethodInfo method) =>
        method is { Name: "GetMethodInfo", IsStatic: true, Module.AssemblyName: "System.Private.CoreLib",
            DeclaringClass.FullName: "System.Reflection.RuntimeReflectionExtensions",
            Signature.ParameterTypes: [{ Class.FullName: "System.Delegate" }],
            Signature.ReturnType.Class.FullName: "System.Reflection.MethodInfo" };

    internal void NoteDelegateMethodRead(MethodInfo caller, TypeDesc? receiver, bool extension = false)
    {
        if (Phase != EmitPhase.Emission) return;
        _delegateMethodRead = true;
        // The extension's own get_Method sees System.Delegate. Its caller
        // still has the actual declared argument type.
        if (extension)
            _sawExtensionCall = true;
        else if (IsDelegateMethodExtension(caller))
        {
            _delegateMethodExtension = caller;
            return;
        }
        if (receiver?.Class is { IsDelegate: true, IsSealed: true, Handle.IsNil: false } type)
        {
            // We see specialized IL. If the caller could have supplied
            // signature variables, keep the definition-wide dependency.
            bool inexact = type.GenericArity != 0
                && (caller.Context.MethodArgs.Length != 0 || caller.Context.TypeArgs.Length != 0);
            _reflectedDelegateTypes.Add((type, inexact));
        }
        else
            _unknownDelegateRead = true;
    }

    private bool MatchesDelegateRead(ClassInfo type)
    {
        foreach (var (read, inexact) in _reflectedDelegateTypes)
        {
            if (read == type) return true;
            if (read.Module != type.Module || read.Handle != type.Handle) continue;
            // The same open definition can be shared by different callers.
            // Without an exact context all its instantiations are candidates.
            if (inexact || ContainsCanonPlaceholder(read) || ContainsCanonPlaceholder(type)
                || ContainsGenericVar(read) || ContainsGenericVar(type))
                return true;
            if (SameCanonicalArguments(read, type)) return true;
        }
        return false;

        static bool SameCanonicalArguments(ClassInfo left, ClassInfo right)
        {
            var a = left.Context.TypeArgs;
            var b = right.Context.TypeArgs;
            if (a.Length != b.Length) return true;
            for (int i = 0; i < a.Length; i++)
            {
                if (SameTypeArg(a[i], b[i]) || IsReferenceArg(a[i]) && IsReferenceArg(b[i])) continue;
                if (a[i].Class is not { GenericArity: > 0 } x || b[i].Class is not { } y
                    || x.Module != y.Module || x.Handle != y.Handle || !SameCanonicalArguments(x, y))
                    return false;
            }
            return true;
        }
    }

    internal IEnumerable<MethodInfo> GetDelegateIdentityDeclarations() =>
        _delegateIdentities.Values.Select(entry => entry.Method);

    // Called by the metadata writer after discovery and layout are frozen.
    // The lookup mirrors DerivesFromOrIs and ImplementsInterface exactly.
    // Variant and template-specific selections already belong to disp.Cases.
    internal Dictionary<ClassInfo, List<ClassInfo>>? IndexGvmMetadataReceivers()
    {
        var owners = new Dictionary<ClassInfo, List<ClassInfo>>();
        bool classes = false, interfaces = false;
        foreach (var dispatch in _usedGvms.Values)
        {
            if (!Reachable.Contains(dispatch.Gvm)) continue;
            var owner = dispatch.Gvm.DeclaringClass;
            if (owners.ContainsKey(owner)) continue;
            owners.Add(owner, new());
            if (owner.IsInterface) interfaces = true;
            else classes = true;
        }
        foreach (var receiver in DelegateCloneReceiverTypes)
        {
            if (receiver.IsInterface) continue;
            if (classes)
                for (var level = receiver; level != null; level = level.BaseClass)
                {
                    if (!level.ShapeReady) return null;
                    if (owners.TryGetValue(level, out var derived))
                        derived.Add(receiver);
                }
            if (interfaces)
            {
                var closure = GetInterfaceClosure(receiver);
                if (!ReferenceEquals(receiver.InterfaceClosureCache, closure)) return null;
                foreach (var itf in closure.Ordered)
                    if (owners.TryGetValue(itf, out var implementations))
                        implementations.Add(receiver);
            }
        }
        return owners;
    }

    // Keep the declaration selected by a known dispatch, rather than every
    // receiver level: an inherited slot does not require its receiver's rows.
    internal IEnumerable<MethodInfo> GetDelegateSelectedMethods()
    {
        var methods = new HashSet<MethodInfo>();
        var gvms = UsedGvms.ToDictionary(g => g.Gvm.CppName, System.StringComparer.Ordinal);
        var receivers = DelegateCloneReceiverTypes.ToList();
        if (StringInterfaces is { } strings)
            receivers.Add(strings.StringClass);
        bool all = _unknownDelegateRead || _delegateMethodExtension is { } extension
            && (!_sawExtensionCall || IsReflectionListedRow(extension) || IsReflectionRoot(extension.DeclaringClass)
                || _explicitReflectionKeep.Contains(extension.DeclaringClass));
        foreach (var (symbol, (method, isVirtual)) in _delegateIdentities)
        {
            if (!all && !_delegateIdentityTargets.Contains(method.CppName)
                && _delegateBindings.TryGetValue(symbol, out var types) && !types.Any(MatchesDelegateRead))
                continue;
            methods.Add(method);
            if (!isVirtual)
                continue;
            var owner = method.DeclaringClass;
            foreach (var receiver in receivers)
            {
                if (receiver.IsInterface || ContainsCanonPlaceholder(receiver))
                    continue;
                MethodInfo? selected = null;
                if (gvms.TryGetValue(method.CppName, out var dispatch)
                    && dispatch.Cases.TryGetValue(receiver, out var gvm))
                    selected = gvm;
                else if (IsGvmCall(method)
                    && (owner.IsInterface ? ImplementsInterface(receiver, owner)
                        : DerivesFromOrIs(receiver, owner)))
                    selected = method;
                else if (owner.IsInterface)
                {
                    var interfaces = new List<ClassInfo>();
                    for (var level = receiver; level is not null; level = level.BaseClass)
                        foreach (var itf in level.Interfaces)
                            if (!interfaces.Contains(itf))
                                interfaces.Add(itf);
                    if (StringInterfaces is { } si && receiver == si.StringClass)
                        interfaces = si.Dispatches.Select(d => d.Itf).ToList();
                    selected = DelegateInterfaceTarget(receiver, method, interfaces);
                }
                else if (owner.FullName == "System.Object")
                    selected = ObjectVirtualMetadataTarget(receiver, method.Name) ?? method;
                else if (DerivesFromOrIs(receiver, owner)
                    && method.VtableSlot >= 0 && method.VtableSlot < receiver.Vtable.Count)
                    selected = receiver.Vtable[method.VtableSlot];
                if (selected is not null)
                    methods.Add(selected);
            }
            if (EnumInterfaces is { } enums)
            {
                MethodInfo? selected = owner.IsInterface
                    ? DelegateInterfaceTarget(enums.EnumClass, method,
                        enums.Dispatches.Select(d => d.Itf).ToList())
                    : owner.FullName == "System.Object" ? ObjectVirtualMetadataTarget(enums.EnumClass, method.Name)
                    : null;
                if (selected is not null)
                    methods.Add(selected);
            }
            foreach (var info in IntrinsicInterfaces)
                if (info.Itf == owner && info.SlotDecl == method && info.Target is { } target)
                    methods.Add(target);
            foreach (var (_, declaration, target) in RuntimeDelegateInterfaceTargets)
                if (declaration == method)
                    methods.Add(target);
            if (ArrayInterfaceMetadataTarget(method) is { } arrayTarget)
                methods.Add(arrayTarget);
        }
        if (NeedsReflectionDelegateBind)
            foreach (var dispatch in gvms.Values)
            {
                methods.Add(dispatch.Gvm);
                foreach (var selected in dispatch.Cases.Values)
                    methods.Add(selected);
            }
        return methods.OrderBy(m => m.CppName, System.StringComparer.Ordinal);
    }
}
