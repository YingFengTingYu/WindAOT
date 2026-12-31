using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class BranchLiveness
{
    /// <summary>The value cached on a <see cref="MethodInfo"/> whose body the pass
    /// does not apply to (<see cref="Compute"/> answered null): one reference field
    /// then distinguishes "computed, nothing to prune" from "never computed".
    /// Never escapes — <see cref="ComputeCached"/> maps it back to null.</summary>
    private static readonly BranchLiveness s_notApplicable = new(new(), new(), null);

    /// <summary><see cref="Compute"/> memoized per method on
    /// <see cref="MethodInfo.LivenessCache"/>. The reachability scan fills it.
    /// Planning and emission reuse the decisions after reachability converges.
    ///
    /// <para>The local proofs depend on inputs fixed for the run: the IL bytes,
    /// <see cref="MethodInfo.Context"/> (fixed at construction), and the three callbacks'
    /// answers — token classification reads metadata and the type test
    /// resolves tokens in that same context over an assembly set closed before any body
    /// compiles. Skipping the recompute perturbs no state either: the callbacks' only side
    /// effect is minting closed generics, which is idempotent and already done by whoever
    /// filled the cache. <see cref="Compilation.GetBranchLiveness"/> binds those callbacks
    /// to the method's module and context for every caller.</para>
    ///
    /// <para>The decoded instruction list is deliberately NOT cached beside the verdict: the
    /// cache holds only IL offsets and branch decisions for bodies with pruning, whereas
    /// instruction lists would retain every compiled body from planning through
    /// emission.</para></summary>
    public static BranchLiveness? ComputeCached(
        MethodInfo m,
        List<Instruction> insns, MethodBodyBlock body, Func<int, bool?> foldedConst,
        Func<int, TypeIdentityCall> typeIdentityCall, Func<TypeBranch, bool?> typeVerdict)
    {
        if (m.LivenessCache is { } cached)
            return ReferenceEquals(cached, s_notApplicable) ? null : cached;
        var result = Compute(m, insns, body, foldedConst, typeIdentityCall, typeVerdict);
        m.LivenessCache = result ?? s_notApplicable;
        return result;
    }

    // A negative receiver test is provisional. When a compatible receiver
    // appears, discard the whole verdict before reimporting the method.
    internal static void Invalidate(MethodInfo method) => method.LivenessCache = null;

}
