using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Keep the result of the ordinary planning path only after it selected a
    // direct instance address, with no stub, replay or delegate adapter.
    private readonly Dictionary<(MethodInfo Caller, int Offset), (MethodInfo Target, ClassInfo Delegate)> _plainDelegateLoads = new();
    private readonly Dictionary<(ClassInfo Owner, int Token),
        (MethodInfo Caller, int Offset, MethodInfo Target, ClassInfo Delegate)> _sharedDelegateSites = new();
    internal readonly Dictionary<string, MethodInfo> RgctxDelegateEntries = new(StringComparer.Ordinal);

    internal void NotePlainDelegateLoad(MethodInfo caller, int offset, MethodInfo target, ClassInfo type)
    {
        if (caller.DeclaringClass.SharedOwner is not null && caller.NameSuffix == ""
            && target.DeclaringClass.GenericArity > 0 && !target.IsStatic && !target.IsVirtual)
            _plainDelegateLoads[(caller, offset)] = (target, type);
    }

    private bool PlainDelegateTarget(MethodInfo target) =>
        !target.Handle.IsNil && target.Rva != 0 && !target.IsStatic && !target.IsVirtual
        && !target.IsAbstract && !target.IsSynthetic && !target.IsUnmanagedCallersOnly
        && target.NameSuffix == "" && target.Name != ".ctor" && target.PInvoke is null
        && !IsBoundedMethod(target.DeclaringClass.FullName, target.Name)
        && target.DeclaringClass is { IsValueType: false, IsDelegate: false, IsInterface: false, IntrinsicCppName: null }
        && !target.DeclaringClass.Context.TypeArgs.Any(ContainsCanonAny)
        && !LowersThroughIntrinsicOwner(target) && !LowersBackendCall(target)
        && !CoreIntrinsics.TryFindCallableRow(target, GenericDefFullName(target.DeclaringClass), out _, out _, out _)
        && !CoreIntrinsics.TryFindCallable(target, CallableBody.Refused, out _)
        && !MethodCompiler.NeedsNfiErasedAdapter(target);

    internal bool TrySharedDelegateSite(MethodInfo caller, Instruction load, MethodInfo target, ClassInfo type)
    {
        if (IsHotUpdate || ObfuscationEnabled || caller.NameSuffix != "" || caller.Handle.IsNil
            || caller.DeclaringClass.Context.TypeArgs.Any(ContainsCanonAny)
            || SRME.EntityHandle(load.Token).Kind != HandleKind.MemberReference
            || !IsCanonicalMethod(target) || !PlainDelegateTarget(target)
            || ContainsCanonPlaceholder(type) || ContainsGenericVar(type)
            || type.EnsureMembers().Methods.FirstOrDefault(m => m.Name == "Invoke") is not { } invoke)
            return false;
        static bool SameParameter(TypeDesc a, TypeDesc b) =>
            a.Kind is TypeKind.Primitive or TypeKind.Class && !ContainsCanonPlaceholder(a)
            && !ContainsGenericVar(a) && SameTypeArg(a, b);
        var real = target.Signature;
        var bound = invoke.Signature;
        if (real.Header.RawValue != 0x20 || bound.Header.RawValue != 0x20
            || !SameParameter(real.ReturnType, bound.ReturnType)
            || real.ParameterTypes.Length != bound.ParameterTypes.Length)
            return false;
        for (int i = 0; i < real.ParameterTypes.Length; i++)
            if (!SameParameter(real.ParameterTypes[i], bound.ParameterTypes[i]))
                return false;
        var key = (caller.DeclaringClass, load.Token);
        var site = (caller, load.Offset, target, type);
        if (_sharedDelegateSites.TryGetValue(key, out var old))
            return old == site;
        if (Phase != EmitPhase.Planning)
            return false;
        _sharedDelegateSites.Add(key, site);
        return true;
    }

    private string ClosedDelegateEntry(ClassInfo sharedScope, ClassInfo scope, int token)
    {
        // Slot fill must never introduce a target for an uncalled path. Verify
        // the actual lowering of this same IL instruction in every live owner.
        if (!_sharedDelegateSites.TryGetValue((sharedScope, token), out var site)
            || !scope.MembersReady || !scope.MethodByTemplate.TryGetValue(site.Caller.Handle, out var caller))
            throw new NotSupportedException("rgctx: unknown delegate binding site");
        if (!Reachable.Contains(caller))
            throw new UnreachedClassSlotException("rgctx: no reached delegate binding site");
        if (!_plainDelegateLoads.TryGetValue((caller, site.Offset), out var load)
            || load.Delegate != site.Delegate || load.Target.Module != site.Target.Module
            || load.Target.Handle != site.Target.Handle || IsCanonicalMethod(load.Target)
            || !Reachable.Contains(load.Target) || !PlainDelegateTarget(load.Target)
            || load.Target.DeclaringClass.CppStructName != site.Target.DeclaringClass.CppStructName)
            throw new NotSupportedException("rgctx: no identical closed delegate binding");
        var impl = load.Target.Emittable;
        if (!PlainDelegateTarget(impl) || impl.RgctxParam
            || impl.DeclaringClass.CppStructName != load.Target.DeclaringClass.CppStructName)
            throw new NotSupportedException("rgctx: incompatible delegate entry ABI");
        string identity = NoteDelegateIdentity(load.Target, false, load.Delegate);
        if (Phase == EmitPhase.Emission)
        {
            if (RgctxDelegateEntries.TryGetValue(identity, out var prior) && prior.CppName != impl.CppName)
                throw new InvalidOperationException("Conflicting delegate entry points for " + identity);
            NoteNamedBodySymbol(site.Caller, impl, ReceiverFact.NonNull);
            RgctxDelegateEntries[identity] = impl;
        }
        return "&dgent_" + identity;
    }
}
