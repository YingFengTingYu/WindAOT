using ILCompiler.DependencyAnalysisFramework;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly ReachabilityGraph _dependencyGraph = new();

    internal IEnumerable<(string Name, long Count)> DependencyCounts()
    {
        yield return ("modelTypes", Classes.Count);
        yield return ("reachableIlMethods", Reachable.Count(m => m.Rva != 0));
        yield return ("scannedMethods", _scanned.Count);
        yield return ("scanRoots", _dependencyGraph.ScanRoots);
        yield return ("scanDependencies", _dependencyGraph.ScanDependencies);
        yield return ("importedBodies", _dependencyGraph.ImportedBodies);
        yield return ("sharedScans", _dependencyGraph.SharedScans);
        yield return ("preservationRevisits", _dependencyGraph.PreservationRevisits);
        yield return ("constructedTypes", _allocatedTypeOrder.Count);
        yield return ("reflectionOwners", _reflectionMetadataOwnersSeen.Count);
        yield return ("dispatchIdentities", _dependencyGraph.Identities);
        yield return ("activeSlots", _dependencyGraph.ActiveUses);
        yield return ("waitingSlots", _dependencyGraph.PendingUses);
        yield return ("virtualCandidates", _virtualCandidatePairs);
        yield return ("genericVirtualSlots", _usedGvms.Count);
        yield return ("genericVirtualDensePairs", (long)_usedGvms.Count * _allocatedTypeOrder.Count);
        yield return ("genericVirtualCandidates", _genericVirtualCandidatePairs);
        yield return ("genericVirtualCases", _usedGvms.Values.Sum(d => (long)d.Cases.Count));
        yield return ("provisionalLookups", _virtualIndexFallbacks);
        yield return ("sharedBodies", SharedStats.SharedBodies);
        yield return ("genericContextSlots", RgctxSlotCount);
        yield return ("genericContextTables", RgctxTableCount);
    }

    // The graph is monotone even when generic planning replaces a body.
    // Facts describe the CLR receiver and slot. Selection of an emittable
    // body stays with the exact class/interface/GVM resolvers.
    private sealed partial class ReachabilityGraph
    {
        private readonly DependencyAnalyzer<NoLogStrategy<ReachabilityGraph>, ReachabilityGraph> _graph;
        private readonly Dictionary<ClassInfo, Identity> _identities = new();
        private readonly Dictionary<DispatchKey, Family> _families = new();
        private readonly List<Use> _uses = new();
        private readonly Family _incomplete = new(default);
        private int _activated;

        internal ReachabilityGraph()
        {
            _graph = new(this, null);
            _graph.AddRoot(new ReceiverIndex(), "Runtime dispatch");
        }

        internal int Identities => _identities.Count;
        internal int PendingUses => _uses.Count - _activated;
        internal int ActiveUses => _activated;
        internal IReadOnlyList<Use> Uses => _uses;

        private abstract class Fact : DependencyNodeCore<ReachabilityGraph>
        {
            public sealed override bool StaticDependenciesAreComputed => true;
            public override bool HasConditionalStaticDependencies => false;
            public override bool HasDynamicDependencies => false;
            public override bool InterestingForDynamicDependencyAnalysis => false;
            public override void AddStaticDependencies(DependencySink sink, ReachabilityGraph context) { }
        }

        private sealed class Identity(ClassInfo type) : Fact
        {
            protected override string GetName(ReachabilityGraph context) => "Type identity: " + type.FullName;
        }

        private Identity IdentityOf(ClassInfo cls)
        {
            if (!_identities.TryGetValue(cls, out var node))
                _identities.Add(cls, node = new Identity(cls));
            return node;
        }

        internal void NoteMetadata(ClassInfo cls)
        {
            var identity = IdentityOf(cls);
            if (!identity.Marked)
                Require(identity, "Reflection metadata");
        }

        // This node becomes live only from a real receiver. Using definition
        // identity for the index also finds variant interfaces, array adapters
        // and runtime templates. Exact matching is still required.
        private sealed class Family(DispatchKey key) : Fact
        {
            internal readonly List<Use> Active = new();
            internal HashSet<MethodInfo>? ReceiverTests;
            protected override string GetName(ReachabilityGraph context) =>
                this == context._incomplete ? "Incomplete receiver shape" : $"Receiver family: {key}";
        }

        internal bool WatchReceiver(DispatchKey key, MethodInfo caller)
        {
            var family = FamilyOf(key);
            if (family.Marked) return false;
            (family.ReceiverTests ??= new()).Add(caller);
            return true;
        }

        private Family FamilyOf(DispatchKey key)
        {
            if (!_families.TryGetValue(key, out var node))
                _families.Add(key, node = new Family(key));
            return node;
        }

        private sealed class Constructed(ClassInfo type, List<DispatchKey> definitions, bool complete) : Fact
        {
            public override bool InterestingForDynamicDependencyAnalysis => true;
            protected override string GetName(ReachabilityGraph context) => "Constructed: " + type.FullName;
            public override void AddStaticDependencies(DependencySink sink, ReachabilityGraph context) =>
                sink.Add(context.IdentityOf(type), "Constructed type identity");

            internal void Publish(DependencySink sink, ReachabilityGraph context)
            {
                if (!complete) sink.Add(context._incomplete, "Provisional interface closure");
                foreach (var key in definitions)
                {
                    var family = context.FamilyOf(key);
                    if (!family.Marked) sink.Add(family, "Constructed base or interface");
                }
            }
        }

        // One dynamic subscriber walks the newly marked nodes only once for
        // all GVMs. A node per closed GVM would rescan unrelated receivers.
        private sealed class ReceiverIndex : Fact
        {
            public override bool HasDynamicDependencies => true;
            protected override string GetName(ReachabilityGraph context) => "Constructed receiver index";
            public override void SearchDynamicDependencies(List<DependencyNodeCore<ReachabilityGraph>> nodes,
                int firstNode, DependencySink sink, ReachabilityGraph context)
            {
                for (int i = firstNode; i < nodes.Count; i++)
                    ((Constructed)nodes[i]).Publish(sink, context);
            }
        }

        internal readonly record struct Use(MethodInfo Method, GvmDispatch? Generic, int Order);

        private sealed class Enabled(Family owner, Family? additional, Use use) : Fact
        {
            protected override string GetName(ReachabilityGraph context) => "Dispatch: " + use.Method.CppName;
            protected override void OnMarked(ReachabilityGraph context)
            {
                owner.Active.Add(use);
                additional?.Active.Add(use);
                context._activated++;
            }
        }

        private sealed class Slot(Family owner, Family? additional, Use use) : Fact
        {
            internal readonly Enabled Target = new(owner, additional, use);
            public override bool HasConditionalStaticDependencies => true;
            protected override string GetName(ReachabilityGraph context) => "Virtual use: " + use.Method.CppName;
            public override void AddStaticDependencies(DependencySink sink, ReachabilityGraph context) =>
                sink.Add(context.IdentityOf(use.Method.DeclaringClass), "Slot type identity");

            public override void AddConditionalDependencies(DependencySink sink, ReachabilityGraph context)
            {
                sink.AddConditional(Target, owner, "A compatible receiver was constructed");
                if (additional != null)
                    sink.AddConditional(Target, additional, "Array adapter or unknown argument hierarchy");
                if (!owner.Marked)
                    sink.AddConditional(Target, context._incomplete, "Defer precise matching to the resolver");
            }
        }

        // Publish one new fact at a time. Resolver callbacks occur after the
        // graph has drained, so a callback can itself discover a new fact.
        internal bool UseSlot(DispatchQuery lookup, MethodInfo method, GvmDispatch? generic = null)
        {
            var use = new Use(method, generic, _uses.Count);
            _uses.Add(use);
            var slot = new Slot(FamilyOf(lookup.Primary),
                lookup.Additional is { } extra ? FamilyOf(extra) : null, use);
            Require(slot, generic == null ? "Virtual or interface call" : "Generic virtual call");
            _graph.ProcessPendingNodes();
            return slot.Target.Marked;
        }

        internal void AddInterface(DispatchQuery lookup)
        {
            Require(FamilyOf(lookup.Primary), "Runtime-provided interface");
            _graph.ProcessPendingNodes();
        }

        internal List<Use> Construct(ClassInfo receiver, List<DispatchKey> definitions, bool complete)
        {
            Require(new Constructed(receiver, definitions, complete), "Allocated or boxed");
            _graph.ProcessPendingNodes();
            // The graph is drained before publishing new scan requests. A
            // family becomes live once, even if a replay discovers another
            // derived receiver or was triggered during its own first scan.
            foreach (var definition in definitions)
            {
                var family = _families[definition];
                if (family.ReceiverTests is not { } methods) continue;
                family.ReceiverTests = null;
                foreach (var method in methods)
                    RevisitBranch(method);
            }
            var demands = new List<Use>();
            if (!complete)
                demands.AddRange(_uses);
            else
                foreach (var definition in definitions)
                    demands.AddRange(_families[definition].Active);
            // Preserve registration order across different declaring types,
            // independently of the order the mark stack handled its edges.
            demands.Sort(static (a, b) => (a.Generic == null) == (b.Generic == null)
                ? a.Order.CompareTo(b.Order) : a.Generic == null ? -1 : 1);
            return demands;
        }
    }
}
