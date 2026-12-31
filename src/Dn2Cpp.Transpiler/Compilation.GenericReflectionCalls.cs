namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Keep the actual arguments of each direct call together. Unioning the
    // inputs of a helper taking (Type definition, Type argument) would demand
    // unrelated closed types and could retain their members by mistake.
    private readonly Queue<(MethodInfo Method, ReflectionSummary Summary, int[] Sites,
        TypeParameterFlow<MethodInfo>.Call Call)> _genericReflectionCalls = new();

    private void ObserveGenericReflectionCalls(ReflectionApplication app, BranchLiveness? liveness)
    {
        var method = app.Method;
        var summary = app.Summary;
        if (app.Canonical || !IsUserModule(method.Module)
            || !summary.Sites.Any(s => s.Api.Op is ReflectionOp.MakeGenericType or ReflectionOp.MakeGenericMethod
                && (liveness is null || liveness.LiveAt(s.Offset))))
            return;

        // Include the consumers of the constructed type or method. Discovering
        // a method definition alone does not give an Invoke site a callable body.
        var sites = Enumerable.Range(0, summary.Sites.Length).Where(i =>
            summary.Sites[i].Api.Kind is ReflectionOpKind.Instantiate or ReflectionOpKind.Lookup
                or ReflectionOpKind.Enumerate or ReflectionOpKind.Construct or ReflectionOpKind.Execute
                or ReflectionOpKind.Bind
            && (liveness is null || liveness.LiveAt(summary.Sites[i].Offset))).ToArray();
        _typeParameterFlow.WatchCalls(method, call =>
            _genericReflectionCalls.Enqueue((method, summary, sites, call)));
    }

    private bool ReplayGenericReflectionCalls()
    {
        bool applied = false;
        while (_genericReflectionCalls.TryDequeue(out var request))
        {
            var (method, summary, sites, call) = request;
            var caller = new ReflectionApplication
            {
                Method = call.Caller, Summary = call.Summary, Canonical = ContextIsCanonical(call.Caller.Context),
            };
            if (caller.Canonical) continue;
            var inputs = new Dictionary<int, RResolved>();
            for (int i = call.Start; i < call.End; ++i)
            {
                var input = call.Summary.TypeArgumentSites[i];
                if (input.MemberInput || input.ByReference) continue;
                try
                {
                    var source = Resolve(caller, input.Argument);
                    if (source.Items.Count > 0)
                        inputs[input.Parameter] = source;
                }
                catch (NotSupportedException e) when (!IsMustEscape(e)) { }
            }
            if (inputs.Count == 0) continue;
            // A caller can supply positive evidence, never a guarantee that
            // other callers or a mutable source cannot supply something else.
            var app = new ReflectionApplication
            {
                Method = method, Summary = summary, Canonical = false, TypeInputs = inputs,
            };
            foreach (int i in sites)
            {
                try { ApplySite(app, i); }
                catch (NotSupportedException e) when (!IsMustEscape(e)) { }
            }
            applied = true;
        }
        return applied;
    }
}
