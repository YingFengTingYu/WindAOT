namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Only an otherwise valid allocation or closed delegate binding can be
    // absent. Malformed IL, unresolvable tokens and incompatible ABIs still
    // reject the slot for the entire group through the ordinary fill path.
    private sealed class UnreachedClassSlotException(string message) : NotSupportedException(message);

    private readonly record struct ClassSlot(ClassInfo Owner, ClassInfo User, RgctxSlot Slot);
    private readonly Dictionary<ClassSlot, MethodInfo[]?> _inactiveClassSlots = new();
    private readonly HashSet<ClassSlot> _emittedInactiveSlots = new();
    private readonly Dictionary<(ClassInfo, RgctxSlot), HashSet<MethodInfo>> _verifiedReaders = new();

    // Registration can add more readers and a forwarding slot can make
    // another real table live. Check the complete graph at every quiescence
    // point, including the final one before assigning any shared body.
    private void CheckInactiveSlots(bool final = false)
    {
        if (_inactiveClassSlots.Count == 0)
            return;
        var reads = new Dictionary<(ClassInfo Owner, RgctxSlot Slot), HashSet<MethodInfo>>();
        foreach (var key in _inactiveClassSlots.Keys)
            if (!Rgctx.Classes.SlotKnownBad(key.Owner, key.Slot))
                reads.TryAdd((key.Owner, key.Slot), new());
        if (reads.Count == 0)
            return;
        // Table storage is keyed by the C++ symbol. Two distinct model
        // instances with one physical name cannot use different proofs.
        var names = new Dictionary<string, ClassInfo>(StringComparer.Ordinal);
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var owner in reads.Keys.Select(k => k.Owner).Distinct())
            foreach (var user in owner.SharedUsers)
                if (!names.TryAdd(user.CppName, user) && names[user.CppName] != user)
                    aliases.Add(user.CppName);
        foreach (var (reader, owner, slot) in Rgctx.Classes.PlannedReads())
            if (SharedTrialCompiled.Contains(reader) && reads.TryGetValue((owner, slot), out var users))
                users.Add(reader);

        // All entrances to a shared body must either be through its real
        // method, or come from the same receiver in another proven body.
        // A virtual/indirect edge does not certify a receiver transfer.
        var targets = new HashSet<MethodInfo>();
        foreach (var edges in SharedCallEdges.Values)
            foreach (var edge in edges)
                targets.Add(edge.Callee);
        var incoming = new Dictionary<MethodInfo, List<(MethodInfo Caller, bool Own)>>();
        foreach (var (caller, edges) in SharedCallEdges)
        {
            // A partially canonical class can be scanned under its own
            // spelling and then redirect to a more general donor. Exclude
            // only a satellite with no user, incoming edge or template seed.
            var owner = caller.DeclaringClass;
            if (caller.NameSuffix == "" && owner.SharedOwner is not null
                && owner.SharedUsers.Count == 0 && caller.SharedUsers.Count == 0
                && !_runtimeTemplateLevels.Contains(owner) && !targets.Contains(caller)
                && SharedDonor(caller) != caller)
                continue;
            foreach (var edge in edges)
            {
                if (!incoming.TryGetValue(edge.Callee, out var callers))
                    incoming.Add(edge.Callee, callers = new());
                callers.Add((caller, edge.KeepsReceiver && edge.ForwardToken == 0));
            }
        }

        var blocked = new Dictionary<(ClassInfo, RgctxSlot), (string Reason, MethodInfo? Witness)>();
        foreach (var (key, methods) in reads)
        {
            var owner = key.Owner;
            if (methods.Count == 0 || owner.IsValueType || owner.IsInterface || _runtimeTemplateLevels.Contains(owner)
                || owner.Context.TypeArgs.Any(ContainsCanonAny))
            {
                blocked.TryAdd(key, ("unknown-owner", null));
                continue;
            }
            var pending = new Stack<MethodInfo>(methods);
            while (pending.TryPop(out var reader))
            {
                if (reader.DeclaringClass != owner || reader.Handle.IsNil || reader.IsSynthetic
                    || reader.NameSuffix != "" || reader.Name is ".ctor" or ".cctor"
                    || WouldNeedRgctxParam(reader) || reader.IsVirtual && !owner.IsSealed)
                {
                    blocked.TryAdd(key, ("entry", reader));
                    break;
                }
                if (!incoming.TryGetValue(reader, out var callers))
                    continue;
                foreach (var (caller, own) in callers)
                {
                    if (!own)
                    {
                        blocked.TryAdd(key, ("receiver", caller));
                        break;
                    }
                    if (methods.Add(caller))
                        pending.Push(caller);
                }
            }
        }

        foreach (var key in _inactiveClassSlots.Keys.ToArray())
        {
            var group = (key.Owner, key.Slot);
            if (!reads.TryGetValue(group, out var methods) || Rgctx.Classes.SlotKnownBad(key.Owner, key.Slot))
                continue;
            var user = key.User;
            var closed = new List<MethodInfo>();
            if (aliases.Contains(user.CppName))
                blocked.TryAdd(group, ("alias", null));
            if (!blocked.ContainsKey(group) && user.MembersReady && user.SharedOwner == key.Owner
                && !Rgctx.Classes.TableForwardedTo(user))
            {
                foreach (var method in methods)
                {
                    if (!user.MethodByTemplate.TryGetValue(method.Handle, out var real)
                        || real.DeclaringClass != user || real.Module != method.Module || Reachable.Contains(real))
                    {
                        blocked.TryAdd(group, ("real-method", real));
                        break;
                    }
                    closed.Add(real);
                }
            }
            if (closed.Count == 0 || closed.Count != methods.Count)
            {
                if (!blocked.TryGetValue(group, out var reason))
                    reason = (Rgctx.Classes.TableForwardedTo(user) ? "forwarded" : "unknown-user", null);
                ClosureReport?.InactiveRejection(key.Owner, key.User, key.Slot, reason.Reason, reason.Witness);
                Rgctx.Classes.RejectSlot(key.Owner, key.Slot);
            }
            else
            {
                _inactiveClassSlots[key] = closed.ToArray();
                if (final)
                    _verifiedReaders.TryAdd(group, methods);
            }
        }
    }

    // Registries are rebuilt for emission. A new caller or table dependency
    // here is a compiler error, never a reason to publish an unchecked slot.
    internal void ValidateInactiveSlots()
    {
        foreach (var key in _emittedInactiveSlots)
        {
            var readers = _inactiveClassSlots[key]!;
            if (key.User.SharedOwner != key.Owner || readers.Any(Reachable.Contains)
                || Rgctx.Classes.TableForwardedTo(key.User))
                throw new InvalidOperationException("An inactive dictionary slot acquired a live reader");
            ClosureReport?.InactiveSlot(key.User, key.Slot, readers.Length);
        }
    }
}
