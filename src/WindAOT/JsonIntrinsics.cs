using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private void JsonWrite(Value writer, TypeReference type, Value value)
    {
        string argument = c.ReadValue(type, As(value, type));
        Line($"{c.JsonWriter(type)}({writer.Name}, {argument});");
        Check();
    }

    private bool JsonOperation(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName;
        string r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }
        switch (owner)
        {
            case "System.Text.Json.JsonWriterHelper" when name == "ValidateIndentCharacter" && p.Length == 1:
                Guard($"{X()} != 9u && {X()} != 32u", "ArgumentOutOfRangeException");
                return true;
            case "System.Text.Json.JsonWriterHelper" when name == "ValidateIndentSize" && p.Length == 1:
                Guard($"uint32_t({X()}) > 127u", "ArgumentOutOfRangeException");
                return true;
            case "System.Text.Json.JsonEncodedText" when name == "Encode" && p[0].MetadataType == MetadataType.String:
                var text = Temp(result);
                var fields = c.Describe(result).Fields;
                Line($"store<Ref>(addr({text.Name}) + {fields["_value"].Offset}, {X()});");
                Line($"store<Ref>(addr({text.Name}) + {fields["_utf8Value"].Offset}, encode_string({X()}, CP_UTF8, {c.Describe(new ArrayType(Core.Byte)).Name}));");
                Check();
                stack.Add(text);
                return true;
            case "System.Text.Json.JsonNamingPolicy" when name == "get_CamelCase": return Return(c.Shared(result, "1"));
            case "System.Text.Json.JsonSerializerOptions":
                // The opaque options descriptor stores camel case, string enums,
                // indentation and read-only state in bits 0..3, then ignore mode.
                if (name.StartsWith("set_", StringComparison.Ordinal))
                    Guard($"({r}->length & 8u) != 0", "InvalidOperationException");
                switch (name)
                {
                    case ".ctor" when create && p.Length == 0: return Return($"allocate({c.Describe(env.Owner).Name}, 0)");
                    case ".ctor" when create && p.Length == 1 && p[0].FullName == owner:
                        Guard($"!{X()}", "ArgumentNullException");
                        return Return($"allocate({c.Describe(env.Owner).Name}, 0, {X()}->length & ~8u)");
                    case "get_Default": return Return(c.Shared(result, "8u"));
                    case "get_IsReadOnly": return Return($"({r}->length & 8u) != 0");
                    case "get_WriteIndented": return Return($"({r}->length & 4u) != 0");
                    case "get_PropertyNamingPolicy": return Return($"({r}->length & 1u) ? {c.Shared(result, "1")} : nullptr");
                    case "get_DefaultIgnoreCondition": return Return($"({r}->length >> 4) & 15u");
                    case "set_PropertyNamingPolicy":
                        Guard($"{X()} && ({X()}->type != {c.Describe(p[0]).Name} || {X()}->length != 1u)", "NotSupportedException");
                        return Return($"{r}->length = ({r}->length & ~1u) | ({X()} ? 1u : 0u)");
                    case "set_DefaultIgnoreCondition":
                        Guard($"{X()} == 1u || {X()} > 5u", "ArgumentException");
                        return Return($"{r}->length = ({r}->length & ~0xf0u) | ({X()} << 4)");
                    case "set_WriteIndented": return Return($"{r}->length = ({r}->length & ~4u) | ({X()} ? 4u : 0u)");
                    case "GetTypeInfo" when current.Next?.OpCode.Code == Code.Castclass:
                        var target = Bind((TypeReference)current.Next.Operand);
                        if (target is not GenericInstanceType ti || ti.ElementType.FullName != "System.Text.Json.Serialization.Metadata.JsonTypeInfo`1") return false;
                        Guard($"{X()}->length != {c.Describe(ti.GenericArguments[0]).Name}", "InvalidOperationException");
                        return Return($"allocate({c.Describe(target).Name}, 0, {r}->length)");
                }
                break;
            case "System.Text.Json.Serialization.JsonSerializerContext":
                if (name == ".ctor" && !create && p.Length == 1)
                {
                    // A parameterless generated context passes null. Its options
                    // use the framework defaults, unlike the generated Default
                    // instance which passes an explicit copy of the attribute options.
                    var options = Temp(p[0], X());
                    Line($"if (!{options.Name}) {options.Name} = allocate({c.Describe(p[0]).Name}, 0);");
                    Check();
                    Line($"store<Ref>(data({r}), {options.Name});");
                    bool enums = Method.DeclaringType.CustomAttributes.Any(attr =>
                        attr.AttributeType.FullName == "System.Text.Json.Serialization.JsonSourceGenerationOptionsAttribute" &&
                        attr.Properties.Any(v => v.Name == "UseStringEnumConverter" && v.Argument.Value is true));
                    Line($"{options.Name}->length |= {(enums ? "10u" : "8u")};");
                    return true;
                }
                if (name == "get_Options") return Return($"load<Ref>(data({r}))");
                break;
            case "System.Text.Json.JsonSerializer" when name == "Serialize" && env.MethodArgs.Length == 1 &&
                result.MetadataType == MetadataType.String && p.Length == 2:
                if (p[1].FullName == "System.Text.Json.JsonSerializerOptions")
                    Line($"if ({X(1)}) {X(1)}->length |= 8u;");
                else if (p[1] is GenericInstanceType info &&
                    info.ElementType.FullName == "System.Text.Json.Serialization.Metadata.JsonTypeInfo`1" &&
                    info.GenericArguments[0].Key() == p[0].Key())
                    Guard($"!{X(1)}", "ArgumentNullException");
                else return false;
                var serialize = c.SupportMethod("JsonOutput", [], "Serialize", p[0]);
                return Return($"{serialize.Name}({As(a[0], p[0])}, {X(1)} ? {X(1)}->length & ~8u : 0u)");
            case "System.Text.Json.JsonSerializer" when name == "Deserialize" && p.Length == 2 &&
                (p[1].Name == "JsonTypeInfo`1" || p[1].FullName == "System.Text.Json.JsonSerializerOptions") &&
                (p[0].MetadataType == MetadataType.String || Meta.Span(p[0])):
                if (p[1].FullName == "System.Text.Json.JsonSerializerOptions")
                    Line($"if ({X(1)}) {X(1)}->length |= 8u;");
                var parse = c.SupportMethod("JsonInput", [], Meta.Span(p[0]) ? "ReadBytes" : "ReadText");
                var tree = Temp(parse.Result, $"{parse.Name}({X()})");
                Check();
                if (p[1].Name == "JsonTypeInfo`1") NotNull(a[1]);
                return Return($"{c.JsonReader(result).Name}({tree.Name}, {X(1)} ? {X(1)}->length : 0u)");
        }
        return false;
    }
}
