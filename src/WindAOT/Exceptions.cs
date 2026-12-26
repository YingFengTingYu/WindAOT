using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    // A failing instruction branches to an exception landing pad for its lexical try region.
    // Normal leave edges and exceptional unwinds share the same generated finally body.
    private readonly Dictionary<ExceptionHandler, string> pads = [];
    private static string Pad(ExceptionHandler h) => $"handle_{h.HandlerStart.Offset:x4}";
    private static string Rejected(ExceptionHandler h) => $"reject_{h.HandlerStart.Offset:x4}";
    private readonly Dictionary<ExceptionHandler, List<string>> continuations = [];
    private static string Saved(ExceptionHandler h) => $"saved_{h.HandlerStart.Offset:x4}";
    private static string Resume(ExceptionHandler h) => $"resume_{h.HandlerStart.Offset:x4}";
    private static bool Contains(Instruction start, Instruction? end, Instruction i) =>
        i.Offset >= start.Offset && (end == null || i.Offset < end.Offset);

    private void PrepareHandlers()
    {
        foreach (var h in Method.Body.ExceptionHandlers)
        {
            leaders.Add(h.TryStart);
            leaders.Add(h.HandlerStart);
            if (h.TryEnd != null) leaders.Add(h.TryEnd);
            if (h.HandlerEnd != null) leaders.Add(h.HandlerEnd);
            Declare(Core.Object, Saved(h));
            if (h.HandlerType == ExceptionHandlerType.Filter)
            {
                leaders.Add(h.FilterStart);
                Discover(h.FilterStart, [new Value(Core.Object, Saved(h))]);
                Discover(h.HandlerStart, [new Value(Core.Object, Saved(h))]);
                Failure(h.TryStart);
            }
            else if (h.HandlerType == ExceptionHandlerType.Catch)
            {
                var catchType = Bind(h.CatchType);
                c.Describe(catchType);
                Discover(h.HandlerStart, [new Value(catchType, Saved(h))]);
            }
            else
            {
                continuations[h] = [];
                declarations.AppendLine($"    unsigned {Resume(h)} = 0;");
                Discover(h.HandlerStart, []);
            }
        }
    }

    private IEnumerable<ExceptionHandler> Active(Instruction site) => Method.Body.ExceptionHandlers
        .Where(h => Contains(h.TryStart, h.TryEnd, site))
        .OrderByDescending(h => h.TryStart.Offset)
        .ThenBy(h => h.TryEnd?.Offset ?? int.MaxValue);

    private string Failure(Instruction site)
    {
        hasFailureEdge = true;
        if (!Method.Body.HasExceptionHandlers) return "propagate";
        var filter = FilterAt(site);
        string next = filter == null ? "propagate" : Rejected(filter);
        foreach (var h in Active(site).Reverse())
        {
            if (filter != null && !Contains(filter.FilterStart, filter.HandlerStart, h.TryStart)) continue;
            pads.TryAdd(h, next);
            next = Pad(h);
        }
        return next;
    }

    private ExceptionHandler? FilterAt(Instruction site) => Method.Body.ExceptionHandlers
        .FirstOrDefault(h => h.HandlerType == ExceptionHandlerType.Filter && Contains(h.FilterStart, h.HandlerStart, site));

    private void EndFilter()
    {
        var h = FilterAt(current) ?? throw new Diagnostic("endfilter outside filter.");
        var result = Pop();
        Line($"if ({result.Name} != 1u) goto {Rejected(h)};");
        Line($"{entries[h.HandlerStart][0].Name} = {Saved(h)};");
        Line($"goto {Label(h.HandlerStart)};");
    }

    private void Check() => Line($"if (error) goto {Failure(current)};");
    private void Guard(string condition, string exception) =>
        Line($"if ({condition}) {{ raise(E_{exception}); goto {Failure(current)}; }}");
    private void NotNull(Value v)
    {
        if (!v.NonNull) Guard($"!{v.Name}", "NullReferenceException");
    }

    private void Throw(Value v)
    {
        if (c.Category(v.Type) != Kind.Reference) throw new Diagnostic("throw expects an object.");
        Line($"if ({v.Name}) error = {v.Name}; else raise(E_NullReferenceException);");
        Line($"goto {Failure(current)};");
    }

    private ExceptionHandler Enclosing(bool isCatch) => Method.Body.ExceptionHandlers
        .Where(h => (h.HandlerType is ExceptionHandlerType.Catch or ExceptionHandlerType.Filter) == isCatch &&
            Contains(h.HandlerStart, h.HandlerEnd, current))
        .OrderByDescending(h => h.HandlerStart.Offset).FirstOrDefault()
        ?? throw new Diagnostic("Instruction outside an appropriate handler.");

    private void Rethrow()
    {
        Line($"error = {Saved(Enclosing(true))};");
        Line($"goto {Failure(current)};");
    }

    private void Leave(Instruction dest)
    {
        stack.Clear();
        Discover(dest, []);
        string next = Label(dest);
        foreach (var h in Active(current).Where(h => h.HandlerType == ExceptionHandlerType.Finally &&
                     !Contains(h.TryStart, h.TryEnd, dest)).Reverse())
        {
            var targets = continuations[h];
            if (!targets.Contains(next)) targets.Add(next);
            Line($"{Resume(h)} = {targets.IndexOf(next) + 1};");
            Line($"{Saved(h)} = nullptr;");
            next = Label(h.HandlerStart);
        }
        Line($"goto {next};");
    }

    private void EndFinally() => Line($"goto finish_{Resume(Enclosing(false))};");

    private void WriteHandlers()
    {
        foreach ((var h, var targets) in continuations)
        {
            body.AppendLine($"finish_{Resume(h)}:");
            Line($"switch ({Resume(h)}) {{");
            for (int i = 0; i < targets.Count; i++) Line($"case {i + 1}: goto {targets[i]};");
            Line($"default: error = {Saved(h)}; goto {Failure(h.HandlerStart)};");
            Line("}");
        }
        foreach ((var h, var next) in pads)
        {
            body.AppendLine(Pad(h) + ":");
            if (h.HandlerType == ExceptionHandlerType.Catch)
            {
                var l = c.Describe(Bind(h.CatchType));
                Line($"if (!instance(error->type, {l.Name})) goto {next};");
                Line($"{entries[h.HandlerStart][0].Name} = {Saved(h)} = error;");
                Line("error = nullptr;");
                Line($"goto {Label(h.HandlerStart)};");
            }
            else if (h.HandlerType == ExceptionHandlerType.Filter)
            {
                Line($"{entries[h.FilterStart][0].Name} = {Saved(h)} = error;");
                Line("error = nullptr;");
                Line($"goto {Label(h.FilterStart)};");
                body.AppendLine(Rejected(h) + ":");
                Line($"error = {Saved(h)}; goto {next};");
            }
            else
            {
                Line($"{Saved(h)} = error; error = nullptr; {Resume(h)} = 0;");
                Line($"goto {Label(h.HandlerStart)};");
            }
        }
    }
}
