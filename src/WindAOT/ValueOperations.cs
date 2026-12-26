using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly Dictionary<(string, string), string> valueFunctions = [];
    private readonly List<(string Prototype, string Body)> valueBodies = [];

    internal string Shared(TypeReference type, string tag = "0")
    {
        string key = "single:" + type.Key() + ":" + tag;
        if (!globals.TryGetValue(key, out var global))
        {
            global = ("single_" + globals.Count, type);
            globals.Add(key, global);
        }
        return $"shared_instance({global.Name}, {Describe(type).Name}, {tag})";
    }

    internal string ValueOp(string op, TypeReference type, string x, string? y = null, string ignore = "false")
    {
        var kind = Category(type);
        bool hash = op == "hash", equal = op is "eq" or "field_eq";
        if (kind == Kind.Reference)
        {
            if (type.MetadataType == MetadataType.String)
            {
                if (hash) return $"key_text_hash({x}, {ignore})";
                if (equal) return $"(compare_text({x}, {y}, {ignore}) == 0)";
                return $"compare_text({x}, {y}, {ignore})";
            }
            if (hash) return $"({x} && {x}->type == string_type ? text_hash({x}) : integer_hash(reinterpret_cast<uintptr_t>({x})))";
            if (equal) return $"reference_equal({x}, {y})";
            return $"object_order({x}, {y})";
        }
        if (kind != Kind.Value)
        {
            if (hash) return kind is Kind.F4 or Kind.F8 ? $"decimal_hash({x})" : $"integer_hash(uint64_t({x}))";
            string Cast(string v) => $"static_cast<{Storage(type)}>({v})";
            if (equal) return $"scalar_equal({Cast(x)}, {Cast(y!)})";
            bool signed = Underlying(type).MetadataType is MetadataType.SByte or MetadataType.Int16 or
                MetadataType.Int32 or MetadataType.Int64 or MetadataType.IntPtr;
            string Arg(string v) => signed ? $"signed_bits({Cast(v)})" : Cast(v);
            return $"scalar_order({Arg(x)}, {Arg(y!)})";
        }
        var key = (op, type.Key());
        if (!valueFunctions.TryGetValue(key, out var name))
        {
            var layout = Describe(type);
            type = layout.Type;
            name = op + "_" + layout.Name;
            valueFunctions.Add(key, name);
            string ret = hash ? "uint32_t" : equal ? "bool" : "int32_t";
            var sb = new StringBuilder();
            string second = hash ? "" : $", {layout.ValueName} y";
            string prototype = $"WA_API {ret} {name}({layout.ValueName} x{second})";
            sb.AppendLine(prototype + " {");
            var methodName = hash ? "GetHashCode" : equal ? "Equals" : "CompareTo";
            var env = new Binding(type);
            var method = type.Framework() || op == "field_eq" ? null : type.Definition().Methods.FirstOrDefault(m =>
                m.Name == methodName && !m.IsStatic && m.HasBody && m.Parameters.Count == (hash ? 0 : 1) &&
                (hash || env.Bind(m.Parameters[0].ParameterType).Key() == type.Key()));
            if (method != null)
            {
                string call = $"{Request(method, env).Name}(addr(x){(hash ? "" : ", y")})";
                sb.AppendLine($"    return {(op == "order" ? $"signed_bits({call})" : call)};");
            }
            else
            {
                if (hash) sb.AppendLine("    uint32_t h = 0;");
                foreach (var (offset, field) in layout.Fields.Values)
                {
                    string Get(string v) => $"load<{Storage(field)}>(addr({v}) + {offset})";
                    string expression = ValueOp(op, field, Get("x"), Get("y"));
                    if (hash) sb.AppendLine($"    h = h * 16777619u ^ {expression};");
                    else if (equal) sb.AppendLine($"    if (!({expression})) return false;");
                    else sb.AppendLine($"    if (auto k = {expression}) return k;");
                }
                sb.AppendLine($"    return {(hash ? "h" : equal ? "true" : "0")};");
            }
            sb.AppendLine("}");
            valueBodies.Add((prototype, sb.ToString()));
        }
        return $"{name}({x}{(hash ? "" : ", " + y)})";
    }

    private void WriteTypeInfo(StringBuilder sb)
    {
        sb.AppendLine($"WA_API Ref type_objects[{layouts.Count + 1}] = {{}};");
        sb.AppendLine($"WA_API Ref assembly_objects[{layouts.Count + 1}] = {{}};");
        if (!ArrayElementTypes) return;
        sb.AppendLine("WA_API uint32_t array_element_type(uint32_t id) {");
        sb.AppendLine("    switch (id) {");
        foreach (var layout in layouts.Values)
            if (layout.Type is ArrayType array)
                sb.AppendLine(array.ElementType.IsPointer
                    ? $"    case {layout.Name}: raise(E_NotSupportedException); return 0u;"
                    : $"    case {layout.Name}: return {Describe(array.ElementType).Name};");
        sb.AppendLine("    default: return 0u;\n    }\n}");
    }
}

internal sealed partial class MethodEmitter
{
    // A constrained call to Object.Equals selects an object override, not
    // Equals(T). The default implementation compares values of the same type.
    private void ConstrainedEquals(TypeReference type, Value receiver, Value other)
    {
        NotNull(receiver);
        string address = Pointer(receiver);
        string? hasValue = null;
        if (type is GenericInstanceType g && g.ElementType.FullName == "System.Nullable`1")
        {
            hasValue = $"load<uint8_t>({address})";
            address += $" + {c.Describe(type).Fields["value"].Offset}";
            type = g.GenericArguments[0];
        }
        var method = type.Framework() ? null : type.Definition().Methods.FirstOrDefault(m =>
            m.IsVirtual && !m.IsNewSlot && m.Name == "Equals" && m.Parameters.Count == 1 &&
            m.Parameters[0].ParameterType.MetadataType == MetadataType.Object &&
            m.ReturnType.MetadataType == MetadataType.Boolean);
        string expression;
        if (method != null)
            expression = $"{c.Request(method, new Binding(type)).Name}({address}, {other.Name})";
        else
        {
            string a = $"load<{c.Storage(type)}>({address})", b = $"load<{c.Storage(type)}>(data({other.Name}))";
            expression = $"{other.Name} && {other.Name}->type == {c.Describe(type).Name} && ({c.ValueOp("field_eq", type, a, b)})";
        }
        Push(Core.Boolean, hasValue == null ? expression : $"{hasValue} ? ({expression}) : !{other.Name}");
        Check();
    }

    private bool ValueIntrinsic(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        var owner = env.Owner;
        string type = owner.GetElementType().FullName;
        string receiver = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr) { Push(result, expr); Check(); return true; }
        string TypeOf(string id) => $"shared_instance(type_objects[{id}], {c.Describe(result).Name}, {id})";
        if (type == "System.Type")
        {
            switch (name)
            {
                case "GetTypeFromHandle" when a[0].Token == "type":
                    stack.Add(Temp(result, TypeOf(X())) with { Represented = a[0].Type });
                    Check();
                    return true;
                case "get_IsValueType" when self?.Represented is { } rt:
                    bool value = c.Category(rt) != Kind.Reference;
                    stack.Add(Temp(result, value ? "1u" : "0u") with { KnownTruth = value });
                    return true;
                case "get_IsEnum" when self?.Represented is { } et:
                    return Return(et.Definition().IsEnum ? "1u" : "0u");
                case "GetEnumUnderlyingType" when self?.Represented is { } enumType:
                    return Return(TypeOf(c.Describe(c.Underlying(enumType)).Name));
                case "GetElementType" when c.Windows:
                    c.ArrayElementTypes = true;
                    var element = Temp(Core.UInt32, $"array_element_type({receiver}->length)");
                    return Return($"{element.Name} ? {TypeOf(element.Name)} : nullptr");
                case "op_Equality" when a[0].Represented is { } lt && a[1].Represented is { } rt2:
                    bool same = lt.Key() == rt2.Key();
                    stack.Add(Temp(result, same ? "1u" : "0u") with { KnownTruth = same });
                    return true;
                case "op_Equality": return Return($"{X()} == {X(1)}");
                case "op_Inequality": return Return($"{X()} != {X(1)}");
                case "IsAssignableFrom": return Return($"{X()} && instance({X()}->length, {receiver}->length)");
                case "IsInstanceOfType": return Return($"{X()} && instance({X()}->type, {receiver}->length)");
                case "get_FullName": return Return($"text_from_utf8(type_name({receiver}->length))");
                case "get_Assembly":
                    var id = $"assembly_id({receiver}->length)";
                    return Return($"shared_instance(assembly_objects[{id}], {c.Describe(result).Name}, {id})");
            }
        }
        if (type == "System.Reflection.MemberInfo" && name == "get_Name")
            return Return($"type_simple_name({receiver}->length)");
        if (type == "System.Object")
        {
            if (name == "GetType") return Return(TypeOf($"{receiver}->type"));
            if (name == "GetHashCode") return Return(c.ValueOp("hash", Core.Object, receiver));
            if (name == "MemberwiseClone") return Return($"object_copy({receiver})");
            if (name == "Equals" && a.Length == 2) return Return($"reference_equal({X()}, {X(1)})");
            if (name == "Equals" && a.Length == 1) return Return($"reference_equal({receiver}, {X()})");
        }
        if (type == "System.Array" && name == "Clone") return Return($"object_copy({receiver})");
        if (type == "System.Array" && name == "get_MaxLength") return Return("0x7fffffc7u");
        if (type == "System.Runtime.CompilerServices.RuntimeHelpers")
        {
            if (c.Windows && name == "TryEnsureSufficientExecutionStack") return Return("stack_available()");
            if (c.Windows && name == "EnsureSufficientExecutionStack")
            {
                var failure = c.Describe(c.SystemType("System.InsufficientExecutionStackException"));
                Line($"if (!stack_available()) {{ raise({failure.Name}); goto {Failure(current)}; }}");
                return true;
            }
            if (name == "AllocateTypeAssociatedMemory")
            {
                Guard($"signed_bits({X(1)}) < 0", "ArgumentOutOfRangeException");
                return Return($"reinterpret_cast<uintptr_t>(std::calloc(1, {X(1)}))");
            }
        }
        if (type is "System.Collections.Generic.EqualityComparer`1" or "System.Collections.Generic.Comparer`1" &&
            owner is GenericInstanceType ct)
        {
            if (name == "get_Default") return Return(c.Shared(owner));
            var item = ct.GenericArguments[0];
            if (name == "Equals") return Return(c.ValueOp("eq", item, X(), X(1)));
            if (name == "GetHashCode") return Return(c.ValueOp("hash", item, X()));
            if (name == "Compare") return Return(c.ValueOp("order", item, X(), X(1)));
        }
        if (type == "System.StringComparer")
        {
            if (name is "get_Ordinal" or "get_CurrentCulture" or "get_InvariantCulture") return Return(c.Shared(owner));
            if (name == "get_OrdinalIgnoreCase") return Return(c.Shared(owner, "1"));
            if (name == "Compare") return Return($"compare_text({X()}, {X(1)}, {receiver}->length != 0)");
        }
        if (type == "System.Collections.Generic.ReferenceEqualityComparer" && name == "get_Instance")
            return Return(c.Shared(owner, "2"));
        if (type == "System.HashCode" && name == "Combine")
        {
            string hash = "0u";
            for (int i = 0; i < a.Length; i++) hash = $"(({hash}) * 16777619u ^ {c.ValueOp("hash", p[i], X(i))})";
            return Return(hash);
        }
        if (type.StartsWith("System.ValueTuple`", StringComparison.Ordinal))
        {
            if (name == ".ctor")
            {
                string address = receiver;
                if (create)
                {
                    var temp = Temp(owner);
                    stack.Add(temp);
                    address = $"addr({temp.Name})";
                }
                var fields = c.Describe(owner).Fields;
                for (int i = 0; i < p.Length; i++) Write(p[i], $"{address} + {fields["Item" + (i + 1)].Offset}", a[i]);
                return true;
            }
            if (name is "CompareTo" or "Equals" && p.Length == 1 && p[0].Key() == owner.Key())
                return Return(c.ValueOp(name == "CompareTo" ? "order" : "eq", owner, $"load<{c.Storage(owner)}>({receiver})", X()));
        }
        return false;
    }
}
