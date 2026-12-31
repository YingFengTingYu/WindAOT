using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private sealed partial class ReachabilityGraph
    {
        // The graph owns admission to the scanner. The existing IL importer
        // resolves operands using the actual type-system and runtime policies.
        // A nested reachability drain suspends the caller's scan.
        private readonly Queue<Scan> _pending = new();
        private readonly Stack<Scan> _scanning = new();
        private readonly Dictionary<(Module, MethodDefinitionHandle), Dictionary<TypeDesc[], Scan>?> _summaries = new();
        private Fact? _edge;
        private string _reason = "";

        internal int ScanRoots { get; private set; }
        internal int ScanDependencies { get; private set; }
        internal int PreservationRevisits { get; private set; }
        internal int SharedScans { get; private set; }
        internal int ImportedBodies { get; private set; }
        internal bool HasWork => _pending.Count != 0;
        internal MethodInfo? ActiveImporter => _scanning.TryPeek(out var scan) ? scan.Method : null;

        private sealed class Scan(MethodInfo method) : Fact
        {
            internal MethodInfo Method => method;
            protected override string GetName(ReachabilityGraph context) => "Scan: " + method.CppName;
            protected override void OnMarked(ReachabilityGraph context) => context._pending.Enqueue(this);

            public override void AddStaticDependencies(DependencySink sink, ReachabilityGraph context)
            {
                if (context._edge is { } edge)
                {
                    sink.Add(edge, context._reason);
                    return;
                }
                var owner = context.IdentityOf(method.DeclaringClass);
                if (!owner.Marked) sink.Add(owner, "Method declaring type");
            }
        }

        // DependencyAnalyzer consumes an incremental edge synchronously. Keep
        // only this edge instead of retaining every call site for the entire
        // compilation. ReachableSet and the type caches intern the targets.
        private void Require(Fact fact, string reason)
        {
            if (_scanning.Count == 0)
            {
                _graph.AddRoot(fact, reason);
                return;
            }
            _edge = fact;
            _reason = reason;
            try { _graph.RevisitStaticDependencies(_scanning.Peek()); }
            finally { _edge = null; }
        }

        internal void RevisitBranch(MethodInfo method)
        {
            var owner = method.Module.Owner;
            if (owner.Phase is EmitPhase.Finalized or EmitPhase.Emission)
                throw new InvalidOperationException($"Late branch dependency after planning for {method.CppName}");
            BranchLiveness.Invalidate(method);
            if (owner._scanned.Remove(method))
                RequestScan(method, branchRevisit: true);
        }

        internal void RequestScan(MethodInfo method, bool revisit = false, bool branchRevisit = false)
        {
            method.Module.Owner.ClosureReport?.Scan(method, ActiveImporter, revisit || branchRevisit);
            // A preservation-only body can become executable. The stronger
            // request is a new fact and must run the IL importer again.
            if (revisit) PreservationRevisits++;
            if (_scanning.Count == 0) ScanRoots++;
            else ScanDependencies++;
            Require(new Scan(method), branchRevisit ? "Newly feasible branch"
                : revisit ? "Executable preservation demand"
                : method.IsUnmanagedCallersOnly ? "Native entry point"
                : method.Name == ".cctor" ? "Type or module initializer"
                : _scanning.Count != 0 ? "IL dependency"
                : method.Module.Owner.EntryPoint == method ? "Managed entry point"
                : "Runtime, reflection, backend or planning root");
        }

        internal void ResetPendingScans() => _pending.Clear();
        internal void DrainFacts() => _graph.ProcessPendingNodes();

        internal MethodInfo BeginScan()
        {
            var scan = _pending.Dequeue();
            _scanning.Push(scan);
            return scan.Method;
        }

        internal void EndScan() => _scanning.Pop();

        internal void BeginImport() => ImportedBodies++;

        // Like a shadow concrete method, a closed method has its own identity
        // and initializer even when its outgoing IL dependencies are shared.
        // The dictionary key retains ALL method arguments. Only the declaring
        // type parameters may be erased, and only with a proof from metadata.
        internal bool TryReuseScan(MethodInfo method)
        {
            if (!_summaries.TryGetValue((method.Module, method.Handle), out var family) || family == null
                || !family.TryGetValue(method.Context.MethodArgs, out var representative))
                return false;
            Require(representative, "Identical IL dependencies for the exact method arguments");
            method.Module.Owner.ClosureReport?.Reuse(method, representative.Method);
            SharedScans++;
            return true;
        }

        internal void RecordScan(MethodInfo method, MethodBodyBlock body, List<Instruction> code)
        {
            var key = (method.Module, method.Handle);
            if (!_summaries.TryGetValue(key, out var family))
            {
                bool independent;
                try { independent = IndependentOfOwner(method, body, code); }
                catch (BadImageFormatException) { independent = false; }
                catch (NotSupportedException ex) when (!IsMustEscape(ex)) { independent = false; }
                family = independent ? new(TypeArgsComparer.Instance) : null;
                _summaries.Add(key, family);
            }
            family?.TryAdd(method.Context.MethodArgs, _scanning.Peek());
        }

        // Prove the complete static edge set, not equivalence of source names or
        // a sample of emitted functions. Calls, fields, reflection and control
        // flow can carry extra per-site state. Leave those to the full importer.
        private static bool IndependentOfOwner(MethodInfo method, MethodBodyBlock body, List<Instruction> code)
        {
            var reader = method.Module.Reader;
            if (body.ExceptionRegions.Length != 0 ||
                ClassTypeParameters.UsesOwnerInSignature(reader, method.Handle, body.LocalSignature))
                return false;
            foreach (var instruction in code)
            {
                var op = instruction.OpCode;
                if (ILDecoder.IsBranch(op) || op == ILOpCode.Switch) return false;
                if (!method.IsStatic && (op == ILOpCode.Ldarg_0 ||
                    instruction.Operand == 0 && op is (ILOpCode.Ldarg or ILOpCode.Ldarg_s or ILOpCode.Ldarga
                        or ILOpCode.Ldarga_s or ILOpCode.Starg or ILOpCode.Starg_s)))
                    return false;
                if (instruction.Token == 0 || op == ILOpCode.Ldstr) continue;
                if (op is not (ILOpCode.Newobj or ILOpCode.Newarr or ILOpCode.Box or ILOpCode.Unbox or
                    ILOpCode.Unbox_any or ILOpCode.Castclass or ILOpCode.Isinst or ILOpCode.Ldobj or
                    ILOpCode.Stobj or ILOpCode.Initobj or ILOpCode.Sizeof or ILOpCode.Ldelem or
                    ILOpCode.Ldelema or ILOpCode.Stelem))
                    return false;
                var handle = SRME.EntityHandle(instruction.Token);
                // Direct MethodDefs may bind implicitly to the enclosing type.
                if (op == ILOpCode.Newobj && handle.Kind != HandleKind.MemberReference) return false;
                if (ClassTypeParameters.Of(reader, handle) != 0) return false;
            }
            return true;
        }
    }

    private bool CanShareScan(MethodInfo method) =>
        method.Context.TypeArgs.Length != 0 && !method.Handle.IsNil && !method.IsRuntimeAsync
        && method.Name is not (".ctor" or ".cctor") && !_scanningPreserveOnlyBody
        && !_strippingLevel.UsesTypeWideRetention() && !_hotUpdateBase && _godotClassTrim == null
        && !ObfuscationEnabled && IsUserModule(method.Module) && !IsCanonicalMethod(method)
        && !_reflectedTemplateBodies.Contains(method) && !ContainsGenericVar(method.DeclaringClass)
        && !method.Context.MethodArgs.Any(ContainsOpenGenerics);
}
