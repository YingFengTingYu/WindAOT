using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text.Json;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly Dictionary<string, MethodPlan> jsonReaders = [];

    // Construct a typed reader at compile time. Passing it through the same CIL
    // lowering as the application gives constructors, GC roots, generics and
    // exception edges exactly the same semantics as ordinary application code.
    internal MethodPlan JsonReader(TypeReference type)
    {
        string key = type.Key();
        if (jsonReaders.TryGetValue(key, out var plan)) return plan;
        var owner = new TypeDefinition("WindAOT.Generated", $"Reader_{jsonReaders.Count}_{Meta.SymbolPart(type.Name)}",
            TypeAttributes.Sealed | TypeAttributes.Abstract, Support.TypeSystem.Object);
        Support.Types.Add(owner);
        var read = new MethodDefinition("Read", MethodAttributes.Static | MethodAttributes.Public, type);
        var node = Support.GetType("WindAOT.Managed.JsonTree");
        read.Parameters.Add(new ParameterDefinition(node));
        read.Parameters.Add(new ParameterDefinition(Core.Int32));
        owner.Methods.Add(read);
        plan = Request(read, new Binding(owner));
        jsonReaders.Add(key, plan);
        new ReaderEmitter(this, read, type, node).Emit();
        return plan;
    }

    private sealed class ReaderEmitter(Compiler compiler, MethodDefinition read, TypeReference type, TypeDefinition node)
    {
        private readonly ILProcessor il = read.Body.GetILProcessor();
        private readonly TypeDefinition shape = compiler.Support.GetType("WindAOT.Managed.JsonShape");

        private VariableDefinition Local(TypeReference t)
        {
            var v = new VariableDefinition(t);
            read.Body.Variables.Add(v);
            return v;
        }

        private void Node(string name) => il.Emit(OpCodes.Call, node.Methods.Single(m => m.Name == name));
        private void Shape(string name) => il.Emit(OpCodes.Call, shape.Methods.Single(m => m.Name == name));
        private static MethodReference Member(TypeReference owner, string name, int count)
        {
            var method = owner.Definition().Methods.Single(m => m.Name == name && !m.IsStatic && m.IsPublic && m.Parameters.Count == count);
            if (owner is not GenericInstanceType) return method;
            var reference = new MethodReference(name, method.ReturnType, owner) { HasThis = true };
            foreach (var p in method.Parameters) reference.Parameters.Add(new ParameterDefinition(p.ParameterType));
            return reference;
        }
        private void LoadValue(TypeReference t)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, compiler.JsonReader(t).Definition);
        }

        internal void Emit()
        {
            read.Body.InitLocals = true;
            var output = Local(type);
            var end = Instruction.Create(OpCodes.Ldloc, output);
            string name = type.GetElementType().FullName;
            bool nullable = name == "System.Nullable`1";
            if (compiler.Category(type) == Kind.Reference || nullable)
            {
                il.Emit(OpCodes.Ldarg_0);
                Node("get_IsNull");
                il.Emit(OpCodes.Brtrue, end);
            }
            string? scalar = type.FullName switch
            {
                "System.String" => "String", "System.Boolean" => "Boolean",
                "System.Int32" => "Integer", "System.UInt32" => "Unsigned", "System.Int64" => "Long",
                "System.Byte" => "Byte", "System.Single" => "Single", "System.Double" => "Double", _ => null
            };
            if (scalar != null)
            {
                il.Emit(OpCodes.Ldarg_0); Node(scalar);
                il.Emit(OpCodes.Stloc, output);
            }
            else if (type is ArrayType { IsVector: true } array)
                Collection(output, array.ElementType, true, false);
            else if (nullable)
            {
                il.Emit(OpCodes.Ldarg_0); LoadValue(((GenericInstanceType)type).GenericArguments[0]);
                il.Emit(OpCodes.Newobj, Member(type, ".ctor", 1));
                il.Emit(OpCodes.Stloc, output);
            }
            else if (name is "System.Collections.Generic.List`1" or "System.Collections.Generic.Dictionary`2")
            {
                var args = ((GenericInstanceType)type).GenericArguments;
                if (args.Count == 2 && args[0].MetadataType != MetadataType.String) throw new Diagnostic($"Unsupported JSON dictionary key '{args[0]}'.");
                Collection(output, args[^1], false, args.Count == 2);
            }
            else if (type.Definition().IsEnum)
            {
                var parse = new GenericInstanceMethod(shape.Methods.Single(m => m.Name == "EnumValue"));
                parse.GenericArguments.Add(type);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Call, parse);
                il.Emit(OpCodes.Stloc, output);
            }
            else if (!type.Framework()) Object(output);
            else throw new Diagnostic($"Unsupported JSON model type '{type}'.");
            il.Append(end);
            il.Emit(OpCodes.Ret);
            int position = 0;
            foreach (var op in read.Body.Instructions) { op.Offset = position; position += op.GetSize(); }
        }

        private void Collection(VariableDefinition output, TypeReference item, bool array, bool dictionary)
        {
            il.Emit(OpCodes.Ldarg_0); Shape(dictionary ? "ExpectMap" : "ExpectArray");
            var count = Local(compiler.Core.Int32);
            il.Emit(OpCodes.Ldarg_0); Node("get_Count"); il.Emit(OpCodes.Stloc, count);
            if (array)
            {
                il.Emit(OpCodes.Ldloc, count);
                il.Emit(OpCodes.Newarr, item);
            }
            else il.Emit(OpCodes.Newobj, Member(type, ".ctor", 0));
            il.Emit(OpCodes.Stloc, output);
            var i = Local(compiler.Core.Int32);
            var loop = Instruction.Create(OpCodes.Ldloc, i);
            var done = Instruction.Create(OpCodes.Nop);
            il.Append(loop); il.Emit(OpCodes.Ldloc, count); il.Emit(OpCodes.Bge, done);
            var entry = Local(node);
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldloc, i); Node("At"); il.Emit(OpCodes.Stloc, entry);
            il.Emit(OpCodes.Ldloc, output);
            if (array) il.Emit(OpCodes.Ldloc, i);
            if (dictionary) { il.Emit(OpCodes.Ldloc, entry); Shape("Name"); }
            il.Emit(OpCodes.Ldloc, entry); LoadValue(item);
            if (array) il.Emit(OpCodes.Stelem_Any, item);
            else il.Emit(OpCodes.Callvirt, Member(type, dictionary ? "set_Item" : "Add", dictionary ? 2 : 1));
            il.Emit(OpCodes.Ldloc, i); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, i);
            il.Emit(OpCodes.Br, loop);
            il.Append(done);
        }

        private static CustomAttribute? Attribute(ICustomAttributeProvider item, string name) =>
            item.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Text.Json.Serialization." + name + "Attribute");

        private static (string Original, string Camel) Names(PropertyDefinition p)
        {
            if (Attribute(p, "JsonPropertyName")?.ConstructorArguments[0].Value is string explicitName)
                return (explicitName, explicitName);
            return (p.Name, JsonNamingPolicy.CamelCase.ConvertName(p.Name));
        }

        private void Default(VariableDefinition dest, ParameterDefinition p)
        {
            if (!p.HasConstant || p.Constant == null) return;
            switch (p.Constant)
            {
                case string text: il.Emit(OpCodes.Ldstr, text); break;
                case float f: il.Emit(OpCodes.Ldc_R4, f); break;
                case double d: il.Emit(OpCodes.Ldc_R8, d); break;
                case long l: il.Emit(OpCodes.Ldc_I8, l); break;
                case uint u: il.Emit(OpCodes.Ldc_I4, unchecked((int)u)); break;
                default: il.Emit(OpCodes.Ldc_I4, Convert.ToInt32(p.Constant)); break;
            }
            il.Emit(OpCodes.Stloc, dest);
        }

        private void Object(VariableDefinition output)
        {
            var def = type.Definition();
            var constructors = def.Methods.Where(m => m.IsConstructor && !m.IsStatic && m.IsPublic).ToList();
            var ctor = constructors.FirstOrDefault(m => Attribute(m, "JsonConstructor") != null) ??
                constructors.FirstOrDefault(m => !m.HasParameters) ?? (!def.IsValueType && constructors.Count == 1 ? constructors[0] : null);
            if (ctor == null && !def.IsValueType) throw new Diagnostic($"Cannot select JSON constructor on '{type}'.");
            Dictionary<string, PropertyDefinition> props = new(StringComparer.OrdinalIgnoreCase);
            for (TypeReference? t = type; t != null && !t.Framework(); t = compiler.Base(t))
            {
                foreach (var p in t.Definition().Properties)
                {
                    if (p.GetMethod is not { IsPublic: true, IsStatic: false } || p.HasParameters) continue;
                    var ignore = Attribute(p, "JsonIgnore");
                    if (ignore != null && !ignore.Properties.Any(v => v.Name == "Condition" && Convert.ToInt32(v.Argument.Value) != 1)) continue;
                    props.TryAdd(p.Name, p);
                }
            }
            il.Emit(OpCodes.Ldarg_0);
            if (Attribute(def, "JsonUnmappedMemberHandling") is { } policy && Convert.ToInt32(policy.ConstructorArguments[0].Value) == 1)
            {
                il.Emit(OpCodes.Ldstr, "\u001f" + string.Join('\u001f', props.Values.Select(p => Names(p).Original)) + "\u001f");
                il.Emit(OpCodes.Ldstr, "\u001f" + string.Join('\u001f', props.Values.Select(p => Names(p).Camel)) + "\u001f");
                il.Emit(OpCodes.Ldarg_1); Shape("Validate");
            }
            else Shape("ExpectMap");
            var field = Local(node);
            Instruction Lookup(PropertyDefinition p)
            {
                var (original, camel) = Names(p);
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldstr, original); il.Emit(OpCodes.Ldstr, camel);
                il.Emit(OpCodes.Ldarg_1); Shape("Member"); il.Emit(OpCodes.Stloc, field);
                var after = Instruction.Create(OpCodes.Nop);
                il.Emit(OpCodes.Ldloc, field); il.Emit(OpCodes.Brfalse, after);
                return after;
            }
            if (ctor != null)
            {
                List<VariableDefinition> args = [];
                foreach (var parameter in ctor.Parameters)
                {
                    if (!props.Remove(parameter.Name, out var prop))
                        throw new Diagnostic($"No JSON property matches '{parameter.Name}' in '{type}'.");
                    var arg = Local(parameter.ParameterType); args.Add(arg);
                    Default(arg, parameter);
                    var next = Lookup(prop);
                    il.Emit(OpCodes.Ldloc, field); LoadValue(parameter.ParameterType); il.Emit(OpCodes.Stloc, arg);
                    il.Append(next);
                }
                foreach (var arg in args) il.Emit(OpCodes.Ldloc, arg);
                il.Emit(OpCodes.Newobj, ctor); il.Emit(OpCodes.Stloc, output);
            }
            foreach (var p in props.Values.Where(p => p.SetMethod is { IsPublic: true }))
            {
                var after = Lookup(p);
                il.Emit(def.IsValueType ? OpCodes.Ldloca : OpCodes.Ldloc, output);
                il.Emit(OpCodes.Ldloc, field); LoadValue(p.PropertyType);
                il.Emit(OpCodes.Call, p.SetMethod); il.Append(after);
            }
        }
    }
}
