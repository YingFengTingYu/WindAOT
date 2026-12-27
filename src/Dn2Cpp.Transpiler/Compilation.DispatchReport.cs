using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Only track successful ordinary resolutions and interface defaults absent
    // from GvmDispatch.Cases. The full closed MethodInfo is the slot key.
    private Dictionary<MethodInfo, DispatchFactsForSlot>? _dispatchFacts;

    private DispatchFactsForSlot DispatchFacts(MethodInfo slot)
    {
        _dispatchFacts ??= new();
        if (!_dispatchFacts.TryGetValue(slot, out var facts))
            _dispatchFacts.Add(slot, facts = new());
        return facts;
    }

    private sealed class DispatchFactsForSlot
    {
        internal Dictionary<ClassInfo, MethodInfo?>? Matches;
        internal HashSet<ClassInfo>? Defaults;
        internal List<(MethodInfo Caller, int Offset, ILOpCode Op)>? Sites;

        internal void Site(MethodInfo caller, int offset, ILOpCode op) =>
            (Sites ??= new()).Add((caller, offset, op));

        internal void Match(ClassInfo receiver, MethodInfo target)
        {
            Matches ??= new();
            // Partial interface shapes can be revisited. Do not choose between
            // conflicting observations or re-run a potentially mutating lookup.
            if (!Matches.TryAdd(receiver, target) && Matches[receiver] != target)
                Matches[receiver] = null;
        }
    }

    // Call once after measurement or emission. This reports static resolutions,
    // not a run-time trace. Variant and SZArray fallback walks can conservatively
    // reach multiple alternatives. No ordinary fallback edges are inferred here.
    internal void ReportResolvedDispatch(Func<GvmDispatch, bool>? emitted = null)
    {
        if (ClosureReport is not { } report) return;
        var types = Comparer<ClassInfo>.Create(ClassInfo.CompareByOrder);
        var methods = Comparer<MethodInfo>.Create(MethodInfo.CompareByOrder);

        if (_dispatchFacts is not null)
            foreach (var (slot, facts) in _dispatchFacts.OrderBy(p => p.Key, methods))
                if (facts.Matches is not null)
                    Visit(slot, facts, null);
        foreach (var gvm in UsedGvms)
            if (emitted is null || emitted(gvm))
                Visit(gvm.Gvm, _dispatchFacts?.GetValueOrDefault(gvm.Gvm), gvm);

        void Visit(MethodInfo slot, DispatchFactsForSlot? facts, GvmDispatch? gvm)
        {
            bool first = true;
            MethodInfo? caller = null;
            int? offset = null;
            bool itf = slot.DeclaringClass.IsInterface;
            if (gvm is null)
            {
                foreach (var (receiver, body) in facts!.Matches!.OrderBy(p => p.Key, types))
                    if (body is not null)
                        Record(itf ? "interface" : "class", receiver, body);
                return;
            }

            // Use the final receiver map after any stripped rows were retried.
            string kind = itf ? "gvm-interface" : "gvm-class";
            foreach (var (receiver, body) in gvm.Cases.OrderBy(p => p.Key, types))
                Record(body == slot ? kind + "-default" : kind, receiver, body);
            if (facts?.Defaults is { } defaults)
                foreach (var receiver in defaults.OrderBy(t => t, types))
                    if (!gvm.Cases.ContainsKey(receiver))
                        Record("gvm-interface-default", receiver, slot);

            void Record(string kind, ClassInfo receiver, MethodInfo target)
            {
                if (!IsAllocated(receiver) || receiver.IsInterface || receiver.IsAbstract
                    || SharedGenericsEnabled && ContainsCanonPlaceholder(receiver) && !EligibleRuntimeTemplateLevels.Contains(receiver)
                    || target.IsAbstract || !Reachable.Contains(target)
                    || gvm is not null && (target == slot && slot.Rva == 0
                        || gvm.Stripped.Contains(receiver) || gvm.Ambiguous.Contains(receiver)))
                    return;
                // Sites are normalized by slot, never multiplied by receiver count.
                // Keep the first surviving witness alongside each target.
                if (first)
                {
                    first = false;
                    if (facts?.Sites is { } sites)
                        foreach (var site in sites.Where(s => Reachable.Contains(s.Caller))
                            .Distinct().OrderBy(s => s.Caller, methods).ThenBy(s => s.Offset))
                        {
                            caller ??= site.Caller;
                            offset ??= site.Offset;
                            report.DispatchSite(site.Op == ILOpCode.Ldvirtftn ? "ldvirtftn" : "callvirt",
                                slot, site.Caller, site.Offset);
                        }
                }
                report.Dispatch(kind, slot, receiver, target, caller, offset);
            }
        }
    }
}

internal sealed partial class CppEmitter
{
    // Same gates as EmitGvmDispatchers, including only reflected stripping rows.
    internal bool ReportsGvmDispatcher(Compilation.GvmDispatch dispatch) =>
        EmitsGvmDispatcher(dispatch) && (!dispatch.Strips
            || _reflectedGvmDispatchers.Contains(Compilation.GvmDispatchName(dispatch.Gvm)));
}
