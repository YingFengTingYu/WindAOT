using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool SpanSearch(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a)
    {
        if (p.Length == 0 || !Meta.Span(p[0])) return false;
        string X(int i = 0) => a[i].Name;
        if (name == "Reverse" && p.Length == 1 && env.MethodArgs.Length == 1)
        {
            Line($"reverse_span(span_ptr(addr({X()})), span_length(addr({X()})), {c.SizeOf(env.MethodArgs[0])}u);");
            return true;
        }
        bool Return(string expr)
        {
            Push(result, expr);
            Check();
            return true;
        }
        if (c.Windows && p.Length == 1 && name is "Trim" or "TrimEnd" or "TrimStart")
        {
            var span = Temp(result);
            Line($"trim_span(addr({span.Name}), addr({X()}), {(name == "Trim" ? 3 : name == "TrimStart" ? 1 : 2)});");
            stack.Add(span);
            return true;
        }
        int mode = name switch
        {
            "IndexOf" => 0, "LastIndexOf" => 1, "StartsWith" => 2, "EndsWith" => 3, "Contains" => 4,
            "Equals" or "SequenceEqual" => 5, "IndexOfAnyExcept" => 6, "LastIndexOfAnyExcept" => 7, _ => -1
        };
        if (c.Windows && p.Length == 3 && p[2].FullName == "System.StringComparison" && mode >= 0)
            return Return($"text_index(wide_span(addr({X()})), wide_span(addr({X(1)})), 0u, UINT32_MAX, {X(2)}, {mode})");
        if (p.Length >= 2 && env.MethodArgs.Length == 1)
        {
            string Use(string operation, string args)
            {
                var m = c.SupportMethod("Search`1", [env.MethodArgs[0]], operation);
                var call = $"{m.Name}({args})";
                return result.MetadataType == MetadataType.Boolean ? $"signed_bits({call}) >= 0" : call;
            }
            bool span = Meta.Span(p[1]);
            bool element = p[1].Key() == env.MethodArgs[0].Key();
            if (!span && !element) return false;
            if (name == "TrimStart" && p.Length == 2 && element && result.Name == "Span`1")
                return Return(Use("TrimPrefix", $"{X()}, {X(1)}"));
            if (name is "ContainsAnyInRange" or "IndexOfAnyInRange" or "IndexOfAny" or "ContainsAny" && p.Length == 3 &&
                element && p[2].Key() == p[1].Key())
                return Return(Use(name is "IndexOfAny" or "ContainsAny" ? "Any" : "Range", $"{X()}, {X(1)}, {X(2)}"));
            if (p.Length == 2 || p.Length == 3 && p[2].Name == "IEqualityComparer`1")
            {
                string cmp = p.Length == 3 ? X(2) : "nullptr";
                if (span && name is "IndexOfAny" or "ContainsAny" or "LastIndexOfAny" or
                    "IndexOfAnyExcept" or "ContainsAnyExcept" or "LastIndexOfAnyExcept")
                {
                    int reverse = name.StartsWith("Last", StringComparison.Ordinal) ? 1 : 0;
                    int except = name.EndsWith("Except", StringComparison.Ordinal) ? 1 : 0;
                    return Return(Use("InSet", $"{X()}, {X(1)}, {cmp}, {reverse}u, {except}u"));
                }
                if (mode < 0) return false;
                if (element && mode is 2 or 3)
                    return Return(Use("Endpoint", $"{X()}, {X(1)}, {cmp}, {(mode == 3 ? 1 : 0)}u"));
                return Return(span
                    ? Use("Sequence", $"{X()}, {X(1)}, {cmp}, {(mode == 4 ? 0 : mode)}u")
                    : Use("Find", $"{X()}, {X(1)}, {cmp}, {(mode is 1 or 7 ? 1 : 0)}u, {(mode >= 6 ? 1 : 0)}u"));
            }
        }
        return false;
    }
}
