namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Keep the actual arguments of each direct call together. Unioning the
    // inputs of a helper taking (Type definition, Type argument) would demand
    // unrelated closed types and could retain their members by mistake.
    private sealed record ReflectionConsumer(MethodInfo Method, ReflectionSummary Summary, int[] Sites)
    {
        public int Paths;
    }

    private sealed record ReflectionCall(TypeParameterFlow<MethodInfo>.Call Call, HashSet<int> Positions,
        int OwnerToken, ReflectionCall? Next);

    private readonly Queue<(ReflectionConsumer Consumer, ReflectionCall Path)> _genericReflectionCalls = new();

    // A projection (e.g. Type.GetElementType) can keep the same unknown
    // reason as its source. Only substitute an argument where its identity
    // still appears in the expression tree.
    private static void AddInputs(ReflectionSummary summary, RValue value, HashSet<MemberSource> positions, HashSet<int> seen)
    {
        if (value.MemberParameters is { } captures)
            foreach (var captured in captures)
                if (captured.MethodToken != 0) positions.Add(captured);
        if (value.TypeParameters is { } parameters)
            foreach (int position in parameters) positions.Add(new(0, position));
        if (value.Count == 0) return;
        var pending = new Stack<int>(value.Alternatives!);
        while (pending.TryPop(out int id))
        {
            if (id < 0 || !seen.Add(id)) continue;
            var term = summary.Terms[id];
            if (term is { Kind: TermKind.Set, OwnerParameters: { } sources })
                foreach (int position in sources) positions.Add(new(0, position));
            if (term is { Kind: TermKind.Element or TermKind.Set, MemberSources: { } members })
                positions.UnionWith(members);
            foreach (int child in term.Children) pending.Push(child);
        }
    }

    private void ObserveGenericReflectionCalls(ReflectionApplication app, BranchLiveness? liveness)
    {
        var method = app.Method;
        var summary = app.Summary;
        if (app.Canonical || !IsUserModule(method.Module)) return;

        // Include the consumers of the constructed type or method. Discovering
        // a method definition alone does not give an Invoke site a callable body.
        var positions = new HashSet<MemberSource>();
        var sites = new List<int>();
        for (int i = 0; i < summary.Sites.Length; ++i)
        {
            var site = summary.Sites[i];
            if (site.Api.Kind is not (ReflectionOpKind.Instantiate or ReflectionOpKind.Lookup
                or ReflectionOpKind.Enumerate or ReflectionOpKind.Construct or ReflectionOpKind.Execute
                or ReflectionOpKind.Bind) || liveness is not null && !liveness.LiveAt(site.Offset))
                continue;
            var used = new HashSet<MemberSource>();
            var seen = new HashSet<int>();
            AddInputs(summary, site.Receiver, used, seen);
            foreach (var operand in site.Operands) AddInputs(summary, operand, used, seen);
            if (used.Count == 0) continue;
            positions.UnionWith(used);
            sites.Add(i);
        }
        if (positions.Count != 0)
            WatchInputs(new ReflectionConsumer(method, summary, sites.ToArray()), method, positions, null);
    }

    private void WatchInputs(ReflectionConsumer consumer, MethodInfo target, HashSet<MemberSource> sources, ReflectionCall? next)
    {
        foreach (var source in sources.GroupBy(s => s.MethodToken))
        {
            if (_typeParameterFlow.Owner(target, source.First()) is not { } owner) continue;
            int token = source.Key;
            var positions = source.Select(p => p.Position).ToHashSet();
            _typeParameterFlow.WatchCalls(owner, call =>
            {
                if (!IsUserModule(call.Caller.Module) || ContextIsCanonical(call.Caller.Context)
                    || consumer.Paths >= ReflectionSummarizer.MaxTerms)
                    return;
                for (int i = call.Start; i < call.End; i++)
                {
                    var input = call.Summary.TypeArgumentSites[i];
                    if (!input.CanSubstitute || !positions.Contains(input.Parameter)) continue;
                    ++consumer.Paths;
                    _genericReflectionCalls.Enqueue((consumer, new ReflectionCall(call, positions, token, next)));
                    break;
                }
            });
        }
    }

    private bool ReplayGenericReflectionCalls()
    {
        bool applied = false;
        while (_genericReflectionCalls.TryDequeue(out var request))
        {
            var (consumer, first) = request;
            // A callee can receive a constructed TypeInfo from another helper
            // which itself needs arguments. Follow direct calls back to the
            // producer and apply the substitutions in forward order.
            var source = first.Call;
            var required = new HashSet<MemberSource>();
            var seen = new HashSet<int>();
            for (int i = source.Start; i < source.End; ++i)
            {
                var input = source.Summary.TypeArgumentSites[i];
                if (first.Positions.Contains(input.Parameter))
                    AddInputs(source.Summary, input.Argument, required, seen);
            }
            if (required.Count > 0 && !Recursive(consumer, first))
                WatchInputs(consumer, source.Caller, required, first);

            var app = new ReflectionApplication { Method = source.Caller, Summary = source.Summary, Canonical = false };
            for (var node = first; node is not null; node = node.Next)
            {
                var inputs = new Dictionary<MemberSource, RResolved>();
                var call = node.Call;
                for (int i = call.Start; i < call.End; ++i)
                {
                    var input = call.Summary.TypeArgumentSites[i];
                    if (!input.CanSubstitute || !node.Positions.Contains(input.Parameter)) continue;
                    try
                    {
                        var value = Resolve(app, input.Argument);
                        if (value.Items.Count > 0) inputs[new(node.OwnerToken, input.Parameter)] = value;
                    }
                    catch (NotSupportedException e) when (!IsMustEscape(e)) { }
                }
                app = new ReflectionApplication
                {
                    Method = node.Next?.Call.Caller ?? consumer.Method,
                    Summary = node.Next?.Call.Summary ?? consumer.Summary,
                    Canonical = false, TypeInputs = inputs,
                };
                if (inputs.Count == 0) break;
            }
            if (app.TypeInputs is not { Count: > 0 }) continue;
            // A caller can supply positive evidence, never a guarantee that
            // other callers or a mutable source cannot supply something else.
            foreach (int i in consumer.Sites)
            {
                try { ApplySite(app, i); }
                catch (NotSupportedException e) when (!IsMustEscape(e)) { }
            }
            applied = true;
        }
        return applied;

        static bool Recursive(ReflectionConsumer consumer, ReflectionCall first)
        {
            var caller = first.Call.Caller;
            if (consumer.Method == caller) return true;
            for (var link = first.Next; link is not null; link = link.Next)
                if (link.Call.Caller == caller) return true;
            return false;
        }
    }
}
