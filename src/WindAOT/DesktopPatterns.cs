using Mono.Cecil;
using System.Drawing;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal bool Colors { get; set; }

    private static void WriteColors(StringBuilder sb)
    {
        sb.AppendLine("struct ColorInfo { const wchar_t* key; uint32_t argb; uint16_t id; bool system; };");
        sb.AppendLine("static const ColorInfo known_colors[] = {");
        foreach (var known in Enum.GetValues<KnownColor>())
        {
            var color = Color.FromKnownColor(known);
            sb.AppendLine($"    {{L\"{known.ToString().ToUpperInvariant()}\", 0x{color.ToArgb():x8}u, {(int)known}u, {(color.IsSystemColor ? "true" : "false")}}},");
        }
        sb.AppendLine("""
                {nullptr, 0u, 0u, false}
            };
            WA_API void lookup_color(Ref text, byte* bits, byte* known, byte* state) {
                Text key = map_case(wide(text), false);
                for (auto c = known_colors; c->key; ++c) if (key == c->key) {
                    store<uint64_t>(bits, c->argb);
                    store<uint16_t>(known, c->id);
                    store<uint16_t>(state, c->system ? 3 : 1);
                    return;
                }
                store<uint64_t>(bits, 0);
                store<uint16_t>(known, 0);
                store<uint16_t>(state, 0);
            }
            """);
    }
}

internal sealed partial class MethodEmitter
{
    private bool DesktopPatterns(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self)
    {
        string owner = env.Owner.FullName, r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr) { Push(result, expr); Check(); return true; }
        if (owner == "System.Drawing.Color")
        {
            c.Colors = true;
            var fields = c.Describe(env.Owner).Fields;
            int bits = fields["value"].Offset, kind = fields["knownColor"].Offset, state = fields["state"].Offset;
            if (name == "FromName")
            {
                var color = Temp(result);
                Line($"lookup_color({X()}, addr({color.Name})+{bits}, addr({color.Name})+{kind}, addr({color.Name})+{state});");
                stack.Add(color);
                return true;
            }
            if (name == "get_IsKnownColor") return Return($"load<uint16_t>({r} + {kind}) != 0");
            if (name == "get_IsSystemColor") return Return($"load<uint16_t>({r} + {state}) == 3");
            int n = name switch { "get_A" => 24, "get_R" => 16, "get_G" => 8, "get_B" => 0, _ => -1 };
            if (n >= 0) return Return($"(load<uint32_t>({r} + {bits}) >> {n}) & 255u");
        }
        if (env.Owner.Namespace != "System.Text.RegularExpressions") return false;
        string MatchType() => c.Describe(env.Owner.Definition().Module.GetType("System.Text.RegularExpressions.Match")).Name;
        switch (owner)
        {
            case "System.Text.RegularExpressions.Regex" when name == "Match":
                return Return($"pattern_search({c.Describe(result).Name}, {X()}, {X(1)}, {(p.Length > 2 ? X(2) : "0")})");
            case "System.Text.RegularExpressions.Regex" when name == "Replace":
                return Return($"pattern_replace({X()}, {X(1)}, {X(2)}, {(p.Length > 3 ? X(3) : "0")})");
            case "System.Text.RegularExpressions.Match" when name == "get_Groups": return Return(r);
            case "System.Text.RegularExpressions.Group" when name == "get_Success": return Return($"pattern_success({r}, {MatchType()})");
            case "System.Text.RegularExpressions.Capture" when name == "get_Value": return Return($"pattern_value({r}, {MatchType()})");
            case "System.Text.RegularExpressions.GroupCollection" when name == "get_Item":
                string slot = p[0].MetadataType == MetadataType.String ? $"resource<PatternMatch>({r})->index({X()})" : X();
                return Return($"pattern_group({r}, {slot}, {c.Describe(result).Name})");
        }
        return false;
    }
}
