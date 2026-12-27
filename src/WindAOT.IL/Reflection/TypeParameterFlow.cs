using AccessedMembers = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

namespace Dn2Cpp;

// Each consumer supplies its own method identity. ILDiet binds a Cecil definition and
// later projects its symbolic types. Admission binds the exact closed MethodInfo.
// Only a reachable use can demand members of a Type argument.
internal sealed class TypeParameterFlow<TMethod> where TMethod : class
{
    private sealed class Parameter
    {
        public AccessedMembers Members;
        public List<Parameter>? Sources;
        public List<Input>? Inputs;
    }

    private readonly record struct Input(TMethod Caller, ReflectionSummary Summary,
        RValue Argument, AccessedMembers Declared);

    private readonly Dictionary<(TMethod Method, int Position), Parameter> _parameters = new();
    private readonly Queue<Parameter> _changed = new();
    private readonly Queue<(TMethod Caller, ReflectionSummary Summary, RValue Argument, AccessedMembers Members)> _ready = new();

    private Parameter At(TMethod method, int position)
    {
        var key = (method, position);
        if (!_parameters.TryGetValue(key, out var parameter))
            _parameters.Add(key, parameter = new Parameter());
        return parameter;
    }

    // A use of an annotated parameter, field or return value is also a demand on
    // the Type parameters forwarded into it, including alternatives at a branch.
    internal void Require(TMethod caller, RValue value, AccessedMembers members)
    {
        if (members == AccessedMembers.None || value.TypeParameters is null) return;
        foreach (int source in value.TypeParameters)
            Grow(At(caller, source), members);
    }

    internal void NoteIntrinsic(TMethod caller, ReflectionSummarizer module, RSite site)
    {
        if (!site.Api.Recognized) return;
        if (site.Api.Op == ReflectionOp.GetInterfaces && site.Receiver.TypeParameters is not null
            && module.IsCoreCall(site.Token, "Type"))
            Require(caller, site.Receiver, AccessedMembers.Interfaces);
        else if (site.Api.Op == ReflectionOp.ActivatorCreate && site.Operands is [{ TypeParameters: not null } type]
            && module.IsCoreCall(site.Token, "Activator"))
            Require(caller, type, AccessedMembers.PublicParameterlessConstructor);
    }

    internal void Observe(TMethod caller, ReflectionSummary summary, RTypeArgumentSite site,
        TMethod? exactTarget, AccessedMembers declared)
    {
        var value = site.Argument;
        Require(caller, value, declared);
        // Virtual and unresolved calls still apply the declared contract. A body
        // selected at run time cannot supply an inferred contract for its slot.
        if (exactTarget is null || declared == AccessedMembers.All) return;

        var target = At(exactTarget, site.Parameter);
        if (value.TypeParameters is { } parameters)
            foreach (int position in parameters)
            {
                var source = At(caller, position);
                if (source == target || (target.Sources ??= new()).Contains(source)) continue;
                target.Sources.Add(source);
                Grow(source, target.Members);
            }

        if (value.Count == 0) return;
        var input = new Input(caller, summary, value, declared);
        (target.Inputs ??= new()).Add(input);
        Schedule(input, target.Members);
    }

    // Replay the full union. DAM.All also drives inherited interface and nested
    // type policies which a sequence of individual new bits would not express.
    private void Schedule(Input input, AccessedMembers members)
    {
        var combined = members | input.Declared;
        if (combined != input.Declared)
            _ready.Enqueue((input.Caller, input.Summary, input.Argument, combined));
    }

    private void Grow(Parameter parameter, AccessedMembers members)
    {
        Add(parameter, members);
        while (_changed.TryDequeue(out var changed))
        {
            if (changed.Inputs is not null)
                foreach (var input in changed.Inputs)
                    Schedule(input, changed.Members);
            if (changed.Sources is not null)
                foreach (var source in changed.Sources)
                    Add(source, changed.Members);
        }

        void Add(Parameter slot, AccessedMembers mask)
        {
            if ((slot.Members & mask) == mask) return;
            slot.Members |= mask;
            _changed.Enqueue(slot);
        }
    }

    internal bool HasPending => _ready.Count != 0;
    internal bool TryRead(out (TMethod Caller, ReflectionSummary Summary, RValue Argument, AccessedMembers Members) request)
        => _ready.TryDequeue(out request);
}
