using System.Reflection.Metadata;

namespace Dn2Cpp;

/// <summary>A folded getter still pushes its condition. An elided window pushes nothing.</summary>
internal readonly record struct FoldedBranch(bool Taken, bool PopCondition);

/// <summary>Branch-granular liveness for a body whose branch verdict folds at compile time.
/// Reachability is method-granular with no branch pruning, so once a guard folds to a
/// constant its dead arm would still pull its callees into the tree — where an unmapped
/// icall aborts the transpile, or a typeof-chain dispatcher instantiates its generic local
/// function against the cross product of every compared type. This pass computes, per body,
/// the live IL offsets by walking edges from the entry point and taking only the live side of
/// a folded branch. The recognized shapes are:
///  - `call folded-getter; brtrue/brfalse` (<see cref="CoreIntrinsics.ConstFoldedGetter"/>);
///  - application scalar returns and ILLink field constants feeding a boolean or equality test;
///  - a verified CoreCLR binder telemetry-only arm, on a runtime without binder tracing;
///  - application isinst branches gated by construction of a matching receiver;
///  - ILC type equality, IsValueType and IsEnum tests over statically decidable types.
/// Reachability, shared-body validation and emission consume the same per-method
/// result. An entry in the middle of a producer sequence invalidates its verdict.
/// A stored result must still be computed because other code can read the local.
/// Live protected regions keep their original boundaries. A synchronous body
/// can omit all regions when no live instruction is protected or handles an
/// exception. Partial region removal still requires EH-aware rewriting.</summary>
internal sealed partial class BranchLiveness
{
    private readonly HashSet<int> _liveOffsets;
    private readonly Dictionary<int, FoldedBranch> _verdicts;
    private readonly HashSet<int>? _elided;
    private readonly HashSet<int>? _failedTypeTests;

    private BranchLiveness(HashSet<int> liveOffsets, Dictionary<int, FoldedBranch> verdicts,
        HashSet<int>? elided, HashSet<int>? failedTypeTests = null)
    {
        _liveOffsets = liveOffsets;
        _verdicts = verdicts;
        _elided = elided;
        _failedTypeTests = failedTypeTests;
    }

    internal static HashSet<int> NonFallthroughEntries(List<Instruction> insns, MethodBodyBlock body)
    {
        var targets = new HashSet<int>();
        foreach (var insn in insns)
        {
            if (insn.SwitchTargets is not null)
                foreach (int t in insn.SwitchTargets)
                    targets.Add(t);
            else if (ILDecoder.IsBranch(insn.OpCode))
                targets.Add((int)insn.Operand);
        }
        foreach (var region in body.ExceptionRegions)
        {
            targets.Add(region.HandlerOffset);
            if (region.Kind == ExceptionRegionKind.Filter)
                targets.Add(region.FilterOffset);
        }
        return targets;
    }

    public bool LiveAt(int offset) => _liveOffsets.Contains(offset);

    internal bool OmitExceptionRegions { get; private init; }

    public FoldedBranch? VerdictAt(int offset) => _verdicts.TryGetValue(offset, out var fold) ? fold : null;

    /// <summary>Whether the (live) instruction at this offset belongs to a folded
    /// window: the emitter skips it entirely — nothing is pushed,
    /// no type-info is referenced.</summary>
    public bool ElidedAt(int offset) => _elided is not null && _elided.Contains(offset);

    // The receiver is still evaluated. Drop only the unavailable target
    // handle and replace the comparison or isinst with its failure result.
    internal bool FailedTypeTestAt(int offset) => _failedTypeTests?.Contains(offset) == true;

    // Match the local spills and null comparison recognized by ILC's
    // IsInstCheckPatternAnalyzer. Fold checks every entry in the window.
    private static int? IsInstProducer(List<Instruction> code, int index)
    {
        static int SkipSpill(List<Instruction> code, int i) =>
            i > 0 && code[i].OpCode is (ILOpCode.Ldloc or ILOpCode.Ldloc_s
                or >= ILOpCode.Ldloc_0 and <= ILOpCode.Ldloc_3)
            && ILDecoder.IsStoreLocal(code[i - 1].OpCode)
            && ILDecoder.LocalIndex(code[i - 1]) == ILDecoder.LocalIndex(code[i]) ? i - 2 : i;

        index = SkipSpill(code, index);
        if (index >= 2 && code[index].OpCode == ILOpCode.Cgt_un && code[index - 1].OpCode == ILOpCode.Ldnull)
            index = SkipSpill(code, index - 2);
        return index >= 0 && code[index].OpCode == ILOpCode.Isinst ? index : null;
    }

    /// <summary>Compute liveness for one body, or null when the pass does not
    /// apply (see the class remarks). <paramref name="foldedConst"/> resolves a
    /// call token to its folded constant (null for a normal call);
    /// <paramref name="typeIdentityCall"/> classifies a call token for the type-identity
    /// window. <paramref name="typeVerdict"/> returns the result of the test,
    /// or null for an unresolved or shared shape without a uniform answer.</summary>
    public static BranchLiveness? Compute(
        MethodInfo method, List<Instruction> insns, MethodBodyBlock body, Func<int, bool?> foldedConst,
        Func<int, TypeIdentityCall> typeIdentityCall, Func<TypeBranch, bool?> typeVerdict)
    {
        // 1. Verdicts: every folded pattern whose result directly feeds the next
        // branch. The constant decides the edge; brtrue takes it when true,
        // brfalse when false.
        Dictionary<int, FoldedBranch>? verdicts = null;
        HashSet<int>? elided = null;
        HashSet<int>? failedTypeTests = null;
        HashSet<int>? targets = null;

        bool SingleEntry(int start, int end)
        {
            // Entry at the first producer is safe. Any later entry, including
            // the branch itself, can supply a different condition.
            if (targets is null)
            {
                targets = NonFallthroughEntries(insns, body);
                // A straight-line pattern must not cross a protected region.
                foreach (var r in body.ExceptionRegions)
                {
                    targets.Add(r.TryOffset);
                    targets.Add(r.TryOffset + r.TryLength);
                    targets.Add(r.HandlerOffset + r.HandlerLength);
                }
            }
            for (int k = start + 1; k <= end; k++)
                if (targets.Contains(insns[k].Offset))
                    return false;
            return true;
        }

        void Fold(int start, int branch, FoldedBranch decision)
        {
            if (!SingleEntry(start, branch)) return;
            (verdicts ??= new())[insns[branch].Offset] = decision;
            if (decision.PopCondition)
                return;
            elided ??= new();
            for (int k = start; k < branch; k++)
                elided.Add(insns[k].Offset);
        }

        void FailTypeTest(int start, int test, int end)
        {
            if (!SingleEntry(start, end)) return;
            (failedTypeTests ??= new()).Add(insns[test].Offset);
            // GetType can throw. Keep it and remove just typeof(T).
            for (int k = start + 1; k < test; k++)
                (elided ??= new()).Add(insns[k].Offset);
            int branch = end + 1;
            if (branch < insns.Count && insns[branch].OpCode is ILOpCode.Brtrue
                or ILOpCode.Brtrue_s or ILOpCode.Brfalse or ILOpCode.Brfalse_s)
                Fold(start, branch, new FoldedBranch(
                    insns[branch].OpCode is ILOpCode.Brfalse or ILOpCode.Brfalse_s, PopCondition: true));
        }

        method.Module.Owner.ScanTypeComparisons(method, insns, body, typeIdentityCall,
            (start, branch) => Fold(start, branch, new FoldedBranch(Taken: true, PopCondition: true)),
            FailTypeTest);
        var binder = CoreLibBinderTrace.ClassifyGuardCaller(method, body);
        byte[]? bytes = null;
        for (int branch = 1; branch < insns.Count; branch++)
        {
            var br = insns[branch].OpCode;
            bool isTrue = br is ILOpCode.Brtrue or ILOpCode.Brtrue_s;
            if (branch >= 2 && br is ILOpCode.Beq or ILOpCode.Beq_s or ILOpCode.Bne_un or ILOpCode.Bne_un_s)
            {
                var a = insns[branch - 2];
                var b = insns[branch - 1];
                // The right producer must not pop the left operand.
                int? left = BranchConstant(method.Module, a, standalone: false);
                int? right = BranchConstant(method.Module, b, standalone: true);
                if ((left.HasValue || right.HasValue)
                    && (left ?? ILDecoder.Int32Constant(a)) is int x
                    && (right ?? ILDecoder.Int32Constant(b)) is int y)
                {
                    bool equal = br is ILOpCode.Beq or ILOpCode.Beq_s;
                    Fold(branch - 2, branch, new FoldedBranch(equal == (x == y), PopCondition: true));
                }
                continue;
            }
            if (!isTrue && br is not (ILOpCode.Brfalse or ILOpCode.Brfalse_s))
                continue;
            int call = branch - 1;
            if (insns[call].OpCode is ILOpCode.Call or ILOpCode.Callvirt)
            {
                if (binder != CoreLibBinderTrace.Kind.None && !isTrue
                    && CoreLibBinderTrace.IsTelemetryWindow(method, binder, insns, call))
                {
                    Fold(call, branch, new FoldedBranch(Taken: true, PopCondition: false));
                    continue;
                }
                if (foldedConst(insns[call].Token) is bool c)
                {
                    Fold(call, branch, new FoldedBranch(isTrue == c, PopCondition: true));
                    continue;
                }
            }
            if (BranchConstant(method.Module, insns[call], standalone: false) is int number)
                Fold(call, branch, new FoldedBranch(isTrue == (number != 0), PopCondition: true));
            else if (IsInstProducer(insns, call) is int producer
                && method.Module.Owner.DeferInstanceTest(method, insns[producer].Token))
                Fold(producer, branch, new FoldedBranch(!isTrue, PopCondition: true));
            else if (TypeBranch.TryRead(insns, branch, body, typeIdentityCall, ref bytes, out var test)
                && typeVerdict(test) is bool value)
                Fold(test.Start, branch, new FoldedBranch(isTrue == value, PopCondition: test.HasSpill));
        }
        if (verdicts is null && failedTypeTests is null)
            return null;
        verdicts ??= new();

        // 2. As in ILImporter.Scanner.StartImportingBasicBlock, entering a
        // protected block activates all its handlers and filters. Exception
        // paths do not depend on a particular instruction known to throw.
        var byOffset = ILDecoder.IndexByOffset(insns);
        var live = new HashSet<int>();
        var work = new Stack<int>();
        void Visit(int offset)
        {
            if (byOffset.TryGetValue(offset, out int idx) && live.Add(offset))
                work.Push(idx);
        }
        Visit(0);
        var regions = body.ExceptionRegions;
        while (work.Count > 0)
        {
            var insn = insns[work.Pop()];
            foreach (var region in regions)
            {
                if (region.TryOffset != insn.Offset) continue;
                Visit(region.HandlerOffset);
                if (region.Kind == ExceptionRegionKind.Filter)
                    Visit(region.FilterOffset);
            }
            if (insn.SwitchTargets is not null)
            {
                foreach (int t in insn.SwitchTargets)
                    Visit(t);
                Visit(insn.NextOffset);
                continue;
            }
            if (verdicts.TryGetValue(insn.Offset, out var fold))
            {
                Visit(fold.Taken ? (int)insn.Operand : insn.NextOffset);
                continue;
            }
            if (ILDecoder.IsBranch(insn.OpCode))
            {
                Visit((int)insn.Operand);
                if (!ILDecoder.IsUnconditionalTransfer(insn.OpCode))
                    Visit(insn.NextOffset);
                continue;
            }
            if (insn.OpCode is ILOpCode.Ret or ILOpCode.Throw or ILOpCode.Rethrow
                or ILOpCode.Endfinally or ILOpCode.Endfilter or ILOpCode.Jmp)
                continue;
            Visit(insn.NextOffset);
        }
        if (live.Count == insns.Count && failedTypeTests is null)
            return null; // every arm reachable — nothing to prune

        // 3. Inspect whole intervals. A live branch, switch or leave targeting
        // an interior instruction would be missed by checking only the starts.
        // No live source in these ranges means no dispatch, unwind or cleanup
        // edge can enter them. Do not change async resume state or mixed EH.
        if (!regions.IsEmpty && !live.Contains(regions[0].TryOffset))
        {
            if (method.IsRuntimeAsync) return null;
            int size = insns[^1].NextOffset;
            bool Dead(int start, int length)
            {
                if (length <= 0 || start > size - length || !byOffset.TryGetValue(start, out int first))
                    return false;
                int end = start + length;
                if (end != size && !byOffset.ContainsKey(end)) return false;
                for (int i = first; i < insns.Count && insns[i].Offset < end; i++)
                    if (live.Contains(insns[i].Offset)) return false;
                return true;
            }
            foreach (var region in regions)
                if (region.Kind is not (ExceptionRegionKind.Catch or ExceptionRegionKind.Filter
                    or ExceptionRegionKind.Finally or ExceptionRegionKind.Fault)
                    || !Dead(region.TryOffset, region.TryLength)
                    || !Dead(region.HandlerOffset, region.HandlerLength)
                    || region.Kind == ExceptionRegionKind.Filter
                        && !Dead(region.FilterOffset, region.HandlerOffset - region.FilterOffset))
                    return null;
            return new BranchLiveness(live, verdicts, elided, failedTypeTests) { OmitExceptionRegions = true };
        }

        // MethodCompiler opens a try after the live-instruction check,
        // but closes it before that check. Never remove its opening. Keep all
        // filters, catches and async resume bookkeeping. Inside a synchronous
        // finally the emitter dispatches normal and exceptional leaves at
        // endfinally. A dead inner arm is safe if both entry and every such
        // dispatch survive. Nested protected regions are checked separately.
        foreach (var region in regions)
        {
            if (!live.Contains(region.TryOffset))
                return null;
            int start = region.Kind == ExceptionRegionKind.Filter ? region.FilterOffset : region.HandlerOffset;
            bool finallyBody = region.Kind == ExceptionRegionKind.Finally && !method.IsRuntimeAsync
                && live.Contains(region.HandlerOffset);
            foreach (var insn in insns)
            {
                int o = insn.Offset;
                if ((o >= start && o < region.HandlerOffset + region.HandlerLength
                     || method.IsRuntimeAsync && o >= region.TryOffset && o < region.TryOffset + region.TryLength)
                    && !live.Contains(o) && !(finallyBody && insn.OpCode != ILOpCode.Endfinally))
                    return null;
            }
        }
        return new BranchLiveness(live, verdicts, elided, failedTypeTests);
    }
}
