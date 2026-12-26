using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    // A statically known lookup can be compiled to a direct call. The MethodInfo
    // reference has ordinary object identity, but there is no runtime binder.
    private bool KnownMethod(string name, TypeReference owner, TypeReference result,
        TypeReference[] parameters, Value[] args, Value? self)
    {
        if (owner.FullName == "System.Type" && name == "GetField" && args.Length is 1 or 2 && self is { } source)
        {
            c.FieldsUsed = true;
            string flags = args.Length == 1 ? "20u" : args[1].Name;
            Push(result, $"find_instance_field({source.Name}->length, {args[0].Name}, {flags}, {c.Describe(result).Name})");
            Check();
            return true;
        }
        if (owner.FullName == "System.Reflection.FieldInfo" && name == "SetValue" && args.Length == 2 && self is { } writable)
        {
            c.FieldsUsed = true;
            c.FieldWrites = true;
            Line($"write_field({writable.Name}, {args[0].Name}, {args[1].Name});");
            Check();
            return true;
        }
        if (owner.FullName == "System.Reflection.FieldInfo" && name == "GetValue" && args.Length == 1 && self is { } field)
        {
            c.FieldsUsed = true;
            Push(result, $"field_value({field.Name}, {args[0].Name})");
            Check();
            return true;
        }
        if (owner.FullName == "System.Type" && name == "GetMethod" && self?.Represented is { } type &&
            args.Length is 1 or 2 && args[0].Constant is string member &&
            (args.Length == 1 || parameters[1].FullName == "System.Reflection.BindingFlags" && args[1].Constant is int))
        {
            var flags = args.Length == 1 ? BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public :
                (BindingFlags)(int)args[1].Constant!;
            var target = ResolveKnown(type, member, flags);
            if (target == null) Push(result, "nullptr");
            else stack.Add(Temp(result, c.Shared(result, $"{target.Id + 1}u")) with { Reflected = target });
            Check();
            return true;
        }
        if (owner.FullName == "System.Type" && name is "GetMethod" or "GetProperty" &&
            self is { } dynamicType && (args.Length == 1 || args.Length == 2 && parameters[1].FullName == "System.Reflection.BindingFlags"))
        {
            var property = name == "GetProperty";
            c.RegisterLookup(property, args[0].Constant as string, result);
            var flags = args.Length == 1 ? "28u" : args[1].Name;
            Push(result, $"lookup_member({dynamicType.Name}->length, {args[0].Name}, {flags}, {(property ? 1 : 0)})");
            Check();
            return true;
        }
        if (self?.Reflected is not { } method)
        {
            if (self is not { } info) return false;
            if (owner.FullName == "System.Reflection.PropertyInfo" && name == "GetValue" && args.Length == 1 ||
                owner.FullName == "System.Reflection.MethodBase" && name == "Invoke" && args.Length == 2)
            {
                c.IndirectInvocation = true;
                var values = args.Length == 2 ? args[1].Name : "nullptr";
                Push(result, $"invoke_member({info.Name}, {args[0].Name}, {values})");
                Check();
                return true;
            }
            return false;
        }
        if (owner.FullName == "System.Reflection.MethodInfo" && name == "CreateDelegate" && Meta.Delegate(result) &&
            args.Length == (method.Definition.IsStatic ? 0 : 1))
        {
            var invoke = result.Definition().Methods.Single(m => m.Name == "Invoke");
            var binding = new Binding(result);
            if (binding.Bind(invoke.ReturnType).Key() != method.Result.Key() ||
                !invoke.Parameters.Select(p => binding.Bind(p.ParameterType).Key()).SequenceEqual(
                    method.Definition.Parameters.Select(p => method.Context.Bind(p.ParameterType).Key())))
                throw new Diagnostic($"Incompatible delegate signature for {method.Display}.");
            var target = args.Length == 0 ? new Value(Core.Object, "nullptr") : args[0];
            if (args.Length > 0)
                Guard($"!{target.Name} || !instance({target.Name}->type, {c.Describe(method.Context.Owner).Name})", "ArgumentException");
            CreateDelegate(result, target, c.Function(method.Definition, method.Context, false));
            return true;
        }
        if (owner.FullName == "System.Reflection.MemberInfo" && name == "get_Name")
        {
            Push(result, c.Literal(method.Definition.Name));
            Check();
            return true;
        }
        if (owner.FullName != "System.Reflection.MethodBase" || name != "Invoke" || args.Length != 2) return false;
        InvokeKnown(method, args[0], args[1]);
        return true;
    }

    private MethodPlan? ResolveKnown(TypeReference owner, string name, BindingFlags flags)
    {
        var comparison = flags.HasFlag(BindingFlags.IgnoreCase) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var candidates = new List<(MethodDefinition Method, TypeReference Owner)>();
        for (TypeReference? type = owner; type != null; type = c.Base(type))
        {
            foreach (var method in type.Definition().Methods)
            {
                if (!method.Name.Equals(name, comparison) || method.IsConstructor) continue;
                if (!flags.HasFlag(method.IsStatic ? BindingFlags.Static : BindingFlags.Instance)) continue;
                if (!flags.HasFlag(method.IsPublic ? BindingFlags.Public : BindingFlags.NonPublic)) continue;
                if (type != owner && (method.IsPrivate || method.IsStatic && !flags.HasFlag(BindingFlags.FlattenHierarchy))) continue;
                candidates.Add((method, type));
            }
            if (flags.HasFlag(BindingFlags.DeclaredOnly)) break;
        }
        if (candidates.Count == 0) return null;
        var (def, declaring) = candidates[0];
        if (candidates.Count != 1 || def.HasGenericParameters || def.IsAbstract || def.IsVirtual && !def.IsFinal && !declaring.Definition().IsSealed ||
            def.ReturnType.IsByReference || def.Parameters.Any(p => p.ParameterType.IsByReference || p.ParameterType.IsPointer))
            throw new Diagnostic($"Expected a unique non-virtual reflected method without byref parameters: {owner}::{name}.");
        return c.Request(def, new Binding(declaring));
    }

    private void InvokeKnown(MethodPlan target, Value receiver, Value arguments)
    {
        var actual = new List<string>();
        string values = arguments.Name;
        var type = target.Context.Owner;
        void Require(string condition, string error)
        {
            var exception = c.Describe(c.SystemType("System.Reflection." + error));
            Line($"if ({condition}) {{ raise({exception.Name}); goto {Failure(current)}; }}");
        }
        if (!target.Definition.IsStatic)
        {
            var layout = c.Describe(type);
            Require($"!{receiver.Name} || !instance({receiver.Name}->type, {layout.Name})", "TargetException");
            actual.Add(c.Category(type) == Kind.Reference ? receiver.Name : $"data({receiver.Name})");
        }
        var pars = target.Definition.Parameters;
        Require($"({values} ? {values}->length : 0u) != {pars.Count}u", "TargetParameterCountException");
        for (int i = 0; i < pars.Count; ++i)
        {
            var item = target.Context.Bind(pars[i].ParameterType);
            var obj = Temp(Core.Object, $"load<Ref>(data({values}) + {i} * sizeof(Ref))");
            string id = c.Describe(item).Name;
            if (c.Category(item) == Kind.Reference)
            {
                Guard($"{obj.Name} && !instance({obj.Name}->type, {id})", "ArgumentException");
                actual.Add(obj.Name);
            }
            else
            {
                Guard($"{obj.Name} && {obj.Name}->type != {id}", "ArgumentException");
                string value = c.Storage(item);
                actual.Add($"({obj.Name} ? load<{value}>(data({obj.Name})) : {value}{{}})");
            }
        }
        Init(type);
        Push(target.Result, $"{target.Name}({string.Join(", ", actual)})");
        var cause = Temp(Core.Object, "error");
        var wrapped = c.Describe(c.SystemType("System.Reflection.TargetInvocationException"));
        Line($"if ({cause.Name}) {{");
        Line($"    raise({wrapped.Name});");
        Line($"    if (error != &out_of_memory) store<Ref>(data(error) + sizeof(Ref), {cause.Name});");
        Line($"    goto {Failure(current)};");
        Line("}");
        if (c.Category(target.Result) == Kind.Void) Push(Core.Object, "nullptr");
        else if (c.Category(target.Result) != Kind.Reference) Cast(target.Result, Code.Box);
    }
}
