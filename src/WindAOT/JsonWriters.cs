using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text;
using System.Text.Json.Serialization;
using static WindAOT.JsonModel;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly Dictionary<string, string> jsonWriters = [];
    private readonly Dictionary<Layout, string> jsonCases = [];

    // All write methods have the same calling convention: (output, value).
    // Managed helpers handle scalar and collection types. Generate IL for
    // property access so getter exceptions and GC roots use ordinary lowering.
    internal string JsonWriter(TypeReference type)
    {
        string key = type.Key();
        if (jsonWriters.TryGetValue(key, out var writer)) return writer;
        string Helper(string name, params TypeReference[] args) => SupportMethod("JsonOutput", [], name, args).Name;
        writer = type switch
        {
            { MetadataType: MetadataType.Object } => "json_object",
            _ when JsonScalar(type) is { } scalar => type.MetadataType != Underlying(type).MetadataType
                ? JsonEnumWriter(type, Helper(scalar)) : Helper(scalar),
            ArrayType { IsVector: true, ElementType.MetadataType: MetadataType.Byte } => Helper("Bytes"),
            ArrayType { IsVector: true } vector => Helper("Vector", vector.ElementType),
            GenericInstanceType g when Meta.List(type) => Helper("Sequence", g.GenericArguments[0]),
            GenericInstanceType g when g.ElementType.FullName == "System.Collections.Generic.IReadOnlyList`1" =>
                Helper("ReadOnlyList", g.GenericArguments[0]),
            GenericInstanceType g when g.ElementType.FullName == "System.Nullable`1" => Helper("Optional", g.GenericArguments[0]),
            GenericInstanceType g when g.ElementType.FullName == "System.Collections.Generic.Dictionary`2" &&
                g.GenericArguments[0].MetadataType == MetadataType.String => Helper("Map", g.GenericArguments[1]),
            _ => JsonObjectWriter(type)
        };
        jsonWriters.Add(key, writer);
        return writer;
    }

    private string? JsonScalar(TypeReference type)
    {
        if (type.FullName == "System.DateTimeOffset") return "Timestamp";
        var raw = Underlying(type);
        // Underlying caches by metadata key. Distinct references can describe
        // the same non-enum struct, even when they came from different modules.
        if (type.MetadataType != raw.MetadataType)
        {
            CheckJsonAttributes(type.Definition());
            foreach (var field in type.Definition().Fields.Where(f => f.IsLiteral))
                CheckJsonAttributes(field);
        }
        return raw.MetadataType switch
        {
            MetadataType.String => "String",
            MetadataType.Boolean => "Boolean",
            MetadataType.Char => "Character",
            MetadataType.SByte or MetadataType.Int16 or MetadataType.Int32 => "Int32",
            MetadataType.Byte or MetadataType.UInt16 or MetadataType.UInt32 => "UInt32",
            MetadataType.Int64 => "Int64",
            MetadataType.UInt64 => "UInt64",
            MetadataType.Single => "Single",
            MetadataType.Double => "Double",
            _ => null
        };
    }

    private string JsonEnumWriter(TypeReference type, string number)
    {
        var named = SupportMethod("JsonOutput", [], "TryEnumName", type);
        string writer = "json_" + EnumLabel(type);
        string prototype = $"WA_API void {writer}(Ref output, {Storage(type)} value)";
        valueBodies.Add((prototype, $$"""
            {{prototype}} {
                if ({{named.Name}}(output, value) || error) return;
                {{number}}(output, {{ReadValue(type, "value")}});
            }
            """));
        return writer;
    }

    private static void CheckJsonAttributes(ICustomAttributeProvider item, params string[] allowed)
    {
        foreach (var attribute in item.CustomAttributes)
        {
            var type = attribute.AttributeType;
            while (!type.Framework() && type.Definition().BaseType is { } parent) type = parent;
            if (type.Namespace == "System.Text.Json.Serialization" && !allowed.Contains(type.Name))
                throw new Diagnostic($"Unsupported JSON attribute '{attribute.AttributeType}' on '{item}'.");
        }
    }

    private sealed record JsonMember(MethodDefinition Getter, TypeReference Value, string Original, string Camel,
        int Order, JsonIgnoreCondition? Ignore);

    private List<JsonMember> JsonProperties(TypeReference type)
    {
        if (type.Framework() || type.IsArray || type.IsPointer || type.IsByReference ||
            type.Definition().Module == Support || type.Definition().IsInterface ||
            Base(type)?.FullName is not ("System.Object" or "System.ValueType") ||
            Supertypes(type).Any(t => t is "System.Collections.IEnumerable" or
                "System.Text.Json.Serialization.IJsonOnSerializing" or "System.Text.Json.Serialization.IJsonOnSerialized" ||
                t.StartsWith("System.Collections.Generic.IAsyncEnumerable`1<", StringComparison.Ordinal)))
            throw new Diagnostic($"Unsupported JSON serialization type '{type}'.");
        var definition = type.Definition();
        CheckJsonAttributes(definition, "JsonUnmappedMemberHandlingAttribute", "JsonObjectCreationHandlingAttribute");
        foreach (var field in definition.Fields)
            if (!field.IsStatic && Attribute(field, "JsonInclude") != null)
                throw new Diagnostic($"Unsupported included JSON field '{field}'.");
        var binding = new Binding(type);
        List<JsonMember> properties = [];
        foreach (var p in definition.Properties)
        {
            if (p.HasParameters || p.GetMethod is { IsStatic: true }) continue;
            if (p.GetMethod is not { IsPublic: true } getter)
            {
                if (Attribute(p, "JsonInclude") != null)
                    throw new Diagnostic($"Unsupported non-public JSON getter '{p}'.");
                continue;
            }
            var value = binding.Bind(p.PropertyType);
            JsonIgnoreCondition? rule = null;
            if (Attribute(p, "JsonIgnore") is { } ignore)
            {
                var condition = ignore.Properties.FirstOrDefault(v => v.Name == "Condition");
                rule = condition.Name == null ? JsonIgnoreCondition.Always : (JsonIgnoreCondition)Convert.ToInt32(condition.Argument.Value);
                if (rule == JsonIgnoreCondition.Always) continue;
                if (rule == JsonIgnoreCondition.WhenWritingNull && Category(value) != Kind.Reference && !IsJsonNullable(value))
                    throw new Diagnostic($"Cannot ignore null on non-nullable JSON property '{p}'.");
                if (rule is not (JsonIgnoreCondition.Never or JsonIgnoreCondition.WhenWritingNull or JsonIgnoreCondition.WhenWritingDefault))
                    throw new Diagnostic($"Unsupported JSON ignore condition on '{p}'.");
            }
            CheckJsonAttributes(p, "JsonIgnoreAttribute", "JsonIncludeAttribute", "JsonPropertyNameAttribute",
                "JsonPropertyOrderAttribute", "JsonRequiredAttribute", "JsonObjectCreationHandlingAttribute");
            if (Attribute(p, "JsonPropertyName") is { } name && name.ConstructorArguments[0].Value is not string)
                throw new Diagnostic($"Invalid JSON property name on '{p}'.");
            var (original, camel) = Names(p);
            int order = Attribute(p, "JsonPropertyOrder")?.ConstructorArguments[0].Value is int n ? n : 0;
            properties.Add(new(getter, value, original, camel, order, rule));
        }
        return properties;
    }

    private static bool IsJsonNullable(TypeReference type) =>
        type is GenericInstanceType g && g.ElementType.FullName == "System.Nullable`1";

    // Test the stored getter result, without boxing or invoking the getter
    // again. A present Nullable<T> is never default, even if its payload is 0.
    private void JsonDefaultTest(ILProcessor il, VariableDefinition value)
    {
        var type = value.VariableType;
        Kind kind = Category(type);
        if (type.FullName == "System.DateTimeOffset")
        {
            // DateTimeOffset.Equals compares instants independently of offset.
            il.Emit(OpCodes.Ldloca, value);
            il.Emit(OpCodes.Call, new MethodReference("get_UtcTicks", Core.Int64, type) { HasThis = true });
            il.Emit(OpCodes.Ldc_I8, 0L);
        }
        else if (IsJsonNullable(type))
        {
            il.Emit(OpCodes.Ldloca, value);
            il.Emit(OpCodes.Call, new MethodReference("get_HasValue", Core.Boolean, type) { HasThis = true });
            il.Emit(OpCodes.Ldc_I4_0);
        }
        else if (kind == Kind.Value)
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldc_I4, (int)Managed.JsonDefaultKind.Struct);
            return;
        }
        else
        {
            il.Emit(OpCodes.Ldloc, value);
            switch (kind)
            {
                case Kind.Reference: il.Emit(OpCodes.Ldnull); break;
                case Kind.I4: il.Emit(OpCodes.Ldc_I4_0); break;
                case Kind.I8: il.Emit(OpCodes.Ldc_I8, 0L); break;
                case Kind.F4: il.Emit(OpCodes.Ldc_R4, 0f); break;
                case Kind.F8: il.Emit(OpCodes.Ldc_R8, 0d); break;
                default: throw new Diagnostic($"Unsupported JSON property type '{type}'.");
            }
        }
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ldc_I4, (int)(kind == Kind.Reference || IsJsonNullable(type) ?
            Managed.JsonDefaultKind.Null : Managed.JsonDefaultKind.Zero));
    }

    private string JsonObjectWriter(TypeReference type)
    {
        var properties = JsonProperties(type);
        var owner = new TypeDefinition("WindAOT.Generated", $"Writer_{jsonWriters.Count}_{Meta.SymbolPart(type.Name)}",
            TypeAttributes.Sealed | TypeAttributes.Abstract, Support.TypeSystem.Object);
        Support.Types.Add(owner);
        var write = new MethodDefinition("Write", MethodAttributes.Static | MethodAttributes.Public, Core.Void);
        var output = Support.GetType("WindAOT.Managed.JsonOutput");
        write.Parameters.Add(new ParameterDefinition(output));
        write.Parameters.Add(new ParameterDefinition(type));
        owner.Methods.Add(write);
        var il = write.Body.GetILProcessor();
        MethodDefinition Helper(string name) => output.Methods.Single(m => m.Name == name);
        bool reference = Category(type) == Kind.Reference;
        var start = Instruction.Create(OpCodes.Ldarg_0);
        if (reference)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Brtrue, start);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, Helper("Null"));
            il.Emit(OpCodes.Ret);
        }
        il.Append(start);
        int conflicts = properties.Select(p => p.Original).Distinct().Count() != properties.Count ? 1 : 0;
        if (properties.Select(p => p.Camel).Distinct().Count() != properties.Count) conflicts |= 2;
        il.Emit(OpCodes.Ldc_I4, conflicts);
        il.Emit(OpCodes.Call, Helper("BeginObject"));
        foreach (var member in properties.OrderBy(p => p.Order))
        {
            var next = Instruction.Create(OpCodes.Nop);
            var value = new VariableDefinition(member.Value);
            write.Body.Variables.Add(value);
            if (reference) il.Emit(OpCodes.Ldarg_1);
            else il.Emit(OpCodes.Ldarga, write.Parameters[1]);
            MethodReference getter = type is GenericInstanceType
                ? new MethodReference(member.Getter.Name, member.Getter.ReturnType, type) { HasThis = true }
                : member.Getter;
            il.Emit(reference ? OpCodes.Callvirt : OpCodes.Call, getter);
            il.Emit(OpCodes.Stloc, value);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, member.Ignore.HasValue ? (int)member.Ignore.Value : -1);
            JsonDefaultTest(il, value);
            il.Emit(OpCodes.Call, Helper("Omit"));
            il.Emit(OpCodes.Brtrue, next);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, member.Original);
            il.Emit(OpCodes.Ldstr, member.Camel);
            il.Emit(OpCodes.Call, Helper("Name"));
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, value);
            var put = new GenericInstanceMethod(Helper("Write"));
            put.GenericArguments.Add(member.Value);
            il.Emit(OpCodes.Call, put);
            il.Append(next);
        }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, Helper("EndObject"));
        il.Emit(OpCodes.Ret);
        int position = 0;
        foreach (var op in write.Body.Instructions) { op.Offset = position; position += op.GetSize(); }
        return Request(write, new Binding(owner)).Name;
    }

    // Don't make every constructor in an application pull in arbitrary getter
    // code. An object-only model is eligible when all its getters just load
    // fields and the entire shape has supported writers. A statically requested
    // model can have computed getters because its dependencies are known.
    private bool JsonCandidate(TypeReference type, HashSet<string> seen)
    {
        if (jsonWriters.ContainsKey(type.Key()) || JsonScalar(type) != null) return true;
        if (!seen.Add(type.Key())) return true;
        if (seen.Count > 64) return false;
        if (type is ArrayType array) return array.IsVector && JsonCandidate(array.ElementType, seen);
        if (type is GenericInstanceType g)
        {
            if (Meta.List(type) || g.ElementType.FullName is "System.Nullable`1" or "System.Collections.Generic.IReadOnlyList`1")
                return JsonCandidate(g.GenericArguments[0], seen);
            if (g.ElementType.FullName == "System.Collections.Generic.Dictionary`2" &&
                g.GenericArguments[0].MetadataType == MetadataType.String)
                return JsonCandidate(g.GenericArguments[1], seen);
        }
        if (type.Framework() || type.Definition().Module == Support) return false;
        var properties = JsonProperties(type);
        return properties.Count != 0 && properties.All(p => p.Getter.HasBody &&
            p.Getter.Body.Instructions.Where(i => i.OpCode.Code != Code.Nop).Select(i => i.OpCode.Code)
                .SequenceEqual([Code.Ldarg_0, Code.Ldfld, Code.Ret]) && JsonCandidate(p.Value, seen));
    }

    private void DiscoverJsonWriters()
    {
        if (!jsonWriters.ContainsKey("System.Object")) return;
        var empty = SupportMethod("JsonOutput", [], "EmptyObject");
        var unsupported = SupportMethod("JsonOutput", [], "Unsupported");
        foreach (var layout in layouts.Values.ToArray())
        {
            var type = layout.Type;
            if (jsonCases.ContainsKey(layout) || type.MetadataType == MetadataType.Object ||
                !type.IsArray && type.MetadataType != MetadataType.String && !allocated.Contains(type.Key())) continue;
            try
            {
                if (!JsonCandidate(type, [])) continue;
            }
            catch (Exception ex) when (ex is Diagnostic or AssemblyResolutionException or ResolutionException)
            {
                // Unrelated types may use unavailable converters or dependencies.
                // Only fail if one actually reaches an object slot.
                continue;
            }
            jsonCases.Add(layout, JsonWriter(type));
        }
        if (pending.Count != 0 || CheckOnly) return;
        const string prototype = "WA_API void json_object(Ref output, Ref value)";
        var body = new StringBuilder();
        body.AppendLine(prototype + " {");
        body.AppendLine($"    if (!value || value->type == {Describe(Core.Object).Name}) return {empty.Name}(output, value);");
        body.AppendLine("    switch (value->type) {");
        foreach (var (layout, writer) in jsonCases)
        {
            var type = layout.Type;
            string value = Category(type) == Kind.Reference ? "value" : ReadValue(type, $"load<{Storage(type)}>(data(value))");
            body.AppendLine($"        case {layout.Name}: return {writer}(output, {value});");
        }
        body.AppendLine($"        default: return {unsupported.Name}(output, value);");
        body.AppendLine("    }\n}");
        valueBodies.Add((prototype, body.ToString()));
    }
}
