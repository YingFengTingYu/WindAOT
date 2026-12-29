using AccessedMembers = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

namespace Dn2Cpp;

// Each consumer supplies its own method identity. ILDiet binds a Cecil definition and
// later projects its symbolic types. Admission binds the exact closed MethodInfo.
// Only a reachable use can demand members of a Type argument, or turn a
// member lookup into an invocation. Their parameter origins are distinct.
internal sealed class TypeParameterFlow<TMethod>(Func<TMethod, int, TMethod?> localDefinition) where TMethod : class
{
    internal TMethod? Owner(TMethod caller, MemberSource source) =>
        source.MethodToken == 0 ? caller : localDefinition(caller, source.MethodToken);

    internal sealed class Parameter
    {
        public AccessedMembers Members;
        public List<Parameter>? Sources;
        public List<Input>? Inputs;
        public List<Action<Input>>? Observers;
    }

    internal readonly record struct Input(TMethod Caller, ReflectionSummary Summary,
        RValue Argument, AccessedMembers Declared);

    // A union of independent parameter sources loses the association between
    // arguments of a single call. Keep the original group for consumers that
    // need to substitute several formals at once. Indices refer to the shared
    // summary, not a copy of the arguments.
    internal readonly record struct Call(TMethod Caller, ReflectionSummary Summary, int Start, int End)
    {
        public RValue Argument(int position)
        {
            for (int i = Start; i < End; i++)
            {
                var site = Summary.TypeArgumentSites[i];
                if (site.Parameter == position && !site.MemberInput && !site.ByReference)
                    return site.Argument;
            }
            return RValue.None;
        }
    }

    private sealed class Callers
    {
        public readonly List<Call> Calls = new();
        public Action<Call>? Observers;
    }

    private readonly Dictionary<TMethod, Callers> _callers = new();

    private Callers CallsTo(TMethod method)
    {
        if (!_callers.TryGetValue(method, out var callers))
            _callers.Add(method, callers = new());
        return callers;
    }

    internal void ObserveCall(TMethod caller, ReflectionSummary summary, int index, TMethod exactTarget)
    {
        var sites = summary.TypeArgumentSites;
        var first = sites[index];
        bool SameCall(RTypeArgumentSite other) => other.Offset == first.Offset && other.Token == first.Token;
        if (index > 0 && SameCall(sites[index - 1])) return;
        int end = index;
        bool hasValue = false;
        do
        {
            if (!sites[end].MemberInput && !sites[end].ByReference) hasValue = true;
            end++;
        } while (end < sites.Length && SameCall(sites[end]));
        if (!hasValue) return;
        var call = new Call(caller, summary, index, end);
        var slot = CallsTo(exactTarget);
        slot.Calls.Add(call);
        slot.Observers?.Invoke(call);
    }

    internal void WatchCalls(TMethod method, Action<Call> observer)
    {
        var slot = CallsTo(method);
        slot.Observers += observer;
        foreach (var call in slot.Calls) observer(call);
    }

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

    internal void NoteIntrinsic(TMethod caller, ReflectionSummarizer module, ReflectionSummary summary, RSite site)
    {
        if (!site.Api.Recognized) return;
        if (site.Api.Op is ReflectionOp.PropertyGet or ReflectionOp.PropertySet)
        {
            if (module.IsCoreCall(site.Token, "PropertyInfo", "System.Reflection"))
                WatchMembers(caller, site.Receiver.MemberParameters, site.Api);
            return;
        }
        if (site.Api.Op is ReflectionOp.MethodInvoke or ReflectionOp.CreateDelegate or ReflectionOp.ExpressionCall)
        {
            var position = site.Api.Target;
            var target = position == ReflectionApi.Receiver ? site.Receiver
                : (uint)position < (uint)site.Operands.Length ? site.Operands[position] : default;
            if (!(site.Api.Op == ReflectionOp.ExpressionCall
                 || module.IsCoreCall(site.Token, "MethodBase", "System.Reflection")
                 || module.IsCoreCall(site.Token, "MethodInfo", "System.Reflection")
                 || module.IsCoreCall(site.Token, "MethodInvoker", "System.Reflection")
                 || module.IsCoreCall(site.Token, "Delegate")))
                return;
            NoteMethods(caller, summary, target, site.Api.Kind);
            WatchMembers(caller, target.MemberParameters, site.Api);
            return;
        }
        if (site.Api.Op == ReflectionOp.GetMethod && site.Api.Target == ReflectionApi.Receiver
            && site.Api.Types < 0 && site.Api.Arity < 0 && site.Api.Name >= 0
            && site.Operands[site.Api.Name] is { IsKnown: true, Alternatives: [var name] }
            && summary.Terms[name] is { Kind: TermKind.Str, Text: { } text }
            && module.IsCoreCall(site.Token, "Type"))
        {
            int flags = site.Api.DefaultFlags;
            if (site.Api.Flags >= 0)
            {
                if (site.Operands[site.Api.Flags] is not { IsKnown: true, Alternatives: [var id] }
                    || summary.Terms[id] is not { Kind: TermKind.Int } flag) return;
                flags = (int)flag.Number;
            }
            NoteGenericOwner(caller, summary, site.Receiver, new(text, flags, ReflectionOpKind.Lookup));
        }
        if (site.Api.Op == ReflectionOp.GetInterfaces && site.Receiver.TypeParameters is not null
            && module.IsCoreCall(site.Token, "Type"))
            Require(caller, site.Receiver, AccessedMembers.Interfaces);
        else if (site.Api.Op == ReflectionOp.ActivatorCreate && site.Operands is [var type]
            && module.IsCoreCall(site.Token, "Activator"))
        {
            Require(caller, type, AccessedMembers.PublicParameterlessConstructor);
            NoteGenericOwner(caller, summary, type, null);
        }
    }

    private void WatchMembers(TMethod caller, MemberSource[]? positions, ReflectionApi api)
    {
        if (positions is null) return;
        foreach (var source in positions)
            if (Owner(caller, source) is { } method
                && (_memberObservers ??= new()).Add((method, source.Position, api)))
                Watch(method, source.Position, input =>
                {
                    if (api.Op is not (ReflectionOp.PropertyGet or ReflectionOp.PropertySet))
                        NoteMethods(input.Caller, input.Summary, input.Argument, api.Kind);
                    (_memberInputs ??= new()).Enqueue((api, input));
                });
    }

    private void NoteMethods(TMethod caller, ReflectionSummary summary, RValue value, ReflectionOpKind kind)
    {
        var terms = summary.Terms;
        foreach (int id in value.Alternatives ?? [])
        {
            // A projected accessor can itself cross a MethodInfo parameter.
            // Follow the original property slot only for the selected accessor.
            if (terms[id] is { Kind: TermKind.Accessor, MemberSources: { } sources,
                    Children: [_, var visibility] } accessor && visibility >= 0
                && terms[visibility] is { Kind: TermKind.Int } mask)
            {
                var op = accessor.Number == (long)ReflectionAccessor.Getter
                    ? ReflectionOp.PropertyGet : ReflectionOp.PropertySet;
                WatchMembers(caller, sources, new ReflectionApi(op, kind) { DefaultFlags = (int)mask.Number });
            }
            // Follow only GetMethod(string[, BindingFlags]). A typed overload must
            // keep its own signature constraints and cannot be widened to this form.
            if (terms[id] is { Kind: TermKind.Lookup, Number: (long)ReflectionOp.GetMethod,
                    Children: [var owner, var name, var flags, < 0, < 0, ..] }
                && owner >= 0 && name >= 0 && flags >= 0
                && terms[name] is { Kind: TermKind.Str, Text: { } text }
                && terms[flags] is { Kind: TermKind.Int } flag)
                NoteGenericOwner(caller, summary, summary.ValueOf(owner), new(text, (int)flag.Number, kind));
        }
    }

    private void NoteGenericOwner(TMethod caller, ReflectionSummary summary, RValue type, GenericMethodUse? method)
    {
        foreach (var owner in GenericActivation.For(summary, type))
        {
            var factory = owner with { Method = method };
            if ((_watchedFactories ??= new()).Add((caller, factory)))
                Watch(caller, factory.Parameter, input => (_factoryInputs ??= new()).Enqueue((caller, factory, input)));
        }
    }

    internal void Observe(TMethod caller, ReflectionSummary summary, RTypeArgumentSite site,
        TMethod? exactTarget, AccessedMembers declared)
    {
        var value = site.Argument;
        if (!site.MemberInput)
            Require(caller, value, declared);
        // Virtual and unresolved calls still apply the declared contract. A body
        // selected at run time cannot supply an inferred contract for its slot.
        // A ref input is a snapshot, not a stable binding for a later read.
        if (exactTarget is null || site.ByReference) return;

        ObserveInput(caller, summary, exactTarget, site.Parameter, value, declared, site.MemberInput);
    }

    // An out parameter receives the value stored by the callee. Its input
    // belongs to that method, independently of the caller's prior local.
    internal bool ObserveOutput(TMethod method, ReflectionSummary summary, RTypeWriteSite site)
    {
        if (site.ConstructorOutput < 0) return false;
        ObserveInput(method, summary, method, site.ConstructorOutput, site.Value, default, true);
        return true;
    }

    private void ObserveInput(TMethod caller, ReflectionSummary summary, TMethod exactTarget, int position,
        RValue value, AccessedMembers declared, bool member)
        => ObserveInput(caller, summary, At(exactTarget, position), value, declared, member);

    internal void ObserveInput(TMethod caller, ReflectionSummary summary, Parameter target, RValue value,
        AccessedMembers declared, bool member)
    {
        // A private readonly Type getter can forward an argument of the
        // constructor that populated the field, across a method boundary.
        foreach (var origin in value.MemberParameters ?? [])
            if (Owner(caller, origin) is { } method)
                Forward(At(method, origin.Position));
        if (!member && value.TypeParameters is { } parameters)
            foreach (int source in parameters) Forward(At(caller, source));

        void Forward(Parameter source)
        {
            if (source == target || (target.Sources ??= new()).Contains(source)) return;
            target.Sources.Add(source);
            Grow(source, target.Members);
            if (target.Observers is not null)
                foreach (var observer in target.Observers) Watch(source, observer);
        }

        if (value.Count == 0) return;
        var input = new Input(caller, summary, value, declared);
        (target.Inputs ??= new()).Add(input);
        Schedule(input, target.Members);
        if (target.Observers is not null)
            foreach (var observer in target.Observers) observer(input);
    }

    internal bool ObservedBy(TMethod method, int position, HashSet<Action<Input>> observers) =>
        _parameters.TryGetValue((method, position), out var p) && p.Observers is { } uses && uses.Any(observers.Contains);

    // Consumers that need the actual type can arrive before or after an input.
    // Propagate subscriptions through the same direct edges as member contracts.
    internal void Watch(TMethod method, int position, Action<Input> observer) =>
        Watch(At(method, position), observer);

    internal static void Watch(Parameter parameter, Action<Input> observer)
    {
        var pending = new Queue<Parameter>();
        pending.Enqueue(parameter);
        while (pending.TryDequeue(out var slot))
        {
            if ((slot.Observers ??= new()).Contains(observer)) continue;
            slot.Observers.Add(observer);
            if (slot.Inputs is not null)
                foreach (var input in slot.Inputs) observer(input);
            if (slot.Sources is not null)
                foreach (var source in slot.Sources) pending.Enqueue(source);
        }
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

    private HashSet<(TMethod, GenericActivation)>? _watchedFactories;
    private Queue<(TMethod Method, GenericActivation Factory, Input Source)>? _factoryInputs;
    private HashSet<(TMethod Method, int Position, ReflectionApi Api)>? _memberObservers;
    private Queue<(ReflectionApi Api, Input Source)>? _memberInputs;
    internal bool HasPending => _ready.Count != 0 || _factoryInputs is { Count: > 0 } || _memberInputs is { Count: > 0 };
    internal bool TryReadMember(out (ReflectionApi Api, Input Source) input)
    {
        input = default;
        return _memberInputs is not null && _memberInputs.TryDequeue(out input);
    }
    internal bool TryReadActivation(out (TMethod Method, GenericActivation Factory, Input Source) input)
    {
        input = default;
        return _factoryInputs is not null && _factoryInputs.TryDequeue(out input);
    }
    internal bool TryRead(out (TMethod Caller, ReflectionSummary Summary, RValue Argument, AccessedMembers Members) request)
        => _ready.TryDequeue(out request);
}
