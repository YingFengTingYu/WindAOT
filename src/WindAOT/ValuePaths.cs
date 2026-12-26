using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly Dictionary<int, string?> valuePaths = [];

    // A small value operator may have a general case that allocates or throws.
    // Try only its bounded computation on argument copies. An unhandled path
    // restarts the ordinary method, which retains its original exception edges.
    internal bool TryValuePath(MethodPlan target)
    {
        if (CheckOnly || Trace) return false;
        var method = target.Definition;
        // Small user-defined conversions and comparisons often need a
        // constructor or a property read, which disqualifies a simple leaf.
        // Subject them to the same side-effect checks as a hinted helper.
        if ((method.ImplAttributes & MethodImplAttributes.AggressiveInlining) == 0 &&
            !(method.IsSpecialName && method.Name.StartsWith("op_", StringComparison.Ordinal) &&
              method.Body.CodeSize <= 64)) return false;
        if (!valuePaths.TryGetValue(target.Id, out string? code))
        {
            if (method.IsStatic && method.DeclaringType.IsValueType && method.DeclaringType.IsBeforeFieldInit &&
                !method.HasGenericParameters && !method.DeclaringType.HasGenericParameters &&
                !method.DeclaringType.Framework() && !Unmanaged(method) && !method.IsConstructor &&
                method.Parameters.Count is >= 1 and <= 4 && method.Body.CodeSize <= 192 &&
                !method.Body.HasExceptionHandlers && method.Body.Variables.Count <= 8 &&
                (method.ImplAttributes & (MethodImplAttributes.NoInlining | MethodImplAttributes.NoOptimization |
                    MethodImplAttributes.Synchronized)) == 0)
                code = new MethodEmitter(this, target, valuePath: true).Emit();
            valuePaths.Add(target.Id, code);
        }
        return !string.IsNullOrEmpty(code);
    }
}

internal sealed partial class MethodEmitter
{
    private bool valueReturn;

    private bool LocalData(TypeReference type) =>
        c.Category(type) is Kind.I4 or Kind.I8 or Kind.F4 or Kind.F8 ||
        c.Category(type) == Kind.Value && PlainData(type) && c.SizeOf(type) <= 64;

    private string ValueDefinition()
    {
        if (!valueReturn || hasFailureEdge) return "";
        string args = string.Join(", ", parameters.Select((t, i) => $"{c.Storage(t)} a{i}"));
        return $"static inline bool try_{plan.Name}({args}, {c.Cpp(plan.Result)}& output) {{\n{declarations}{body}}}\n";
    }

    private bool LowerValuePath(Instruction i)
    {
        var op = i.OpCode.Code;
        if (op == Code.Ret)
        {
            Line($"output = {c.ReadValue(plan.Result, As(Pop(), plan.Result))};");
            Line("return true;");
            valueReturn = true;
            return true;
        }
        if (op is Code.Call or Code.Newobj)
        {
            if (i.Operand is MethodDefinition method && ValueLeaf(method, op == Code.Newobj)) return false;
        }
        else if (op == Code.Ldfld)
        {
            var field = (FieldReference)i.Operand;
            var binding = new Binding(Bind(field.DeclaringType));
            var receiver = stack[^1];
            if ((c.Category(receiver.Type) == Kind.Value ||
                c.Category(receiver.Type) == Kind.Address && receiver.NonNull) &&
                LocalData(binding.Bind(field.FieldType)))
                return Lower(i);
        }
        // Do not convert, compare, store or otherwise expose private addresses.
        else if (!stack.Any(v => c.Category(v.Type) == Kind.Address) &&
            (op is Code.Ldarga or Code.Ldarga_S or Code.Ldloca or Code.Ldloca_S ||
             op is not (Code.Stfld or Code.Ldnull) && Compiler.LeafInstruction(i)))
            return Lower(i);
        Line("return false;");
        return true;
    }

    private bool ValueLeaf(MethodDefinition method, bool create)
    {
        // Local addresses can be mutated by a proven leaf (including a struct
        // constructor). Nothing reachable from outside this helper can change.
        if (method.Module != Method.Module || !method.HasBody || method.Body.CodeSize > 64 ||
            method.HasGenericParameters || method.DeclaringType.HasGenericParameters ||
            method.IsConstructor != create || method.HasThis && !LocalData(method.DeclaringType)) return false;
        var binding = plan.Context.For(method);
        var result = binding.Bind(method.ReturnType);
        if (result.MetadataType != MetadataType.Void && !LocalData(result)) return false;
        var actual = Pop(method.Parameters.Count);
        var formal = method.Parameters.Select(p => binding.Bind(p.ParameterType)).ToArray();
        for (int index = 0; index < actual.Length; index++)
        {
            var type = formal[index];
            if (type is ByReferenceType reference)
            {
                if (!actual[index].NonNull || actual[index].Type.Key() != type.Key() ||
                    !LocalData(reference.ElementType)) return false;
            }
            else if (!LocalData(type) || !LocalData(actual[index].Type)) return false;
        }
        var callee = c.Request(method, binding);
        if (!c.InlineLeaf(callee, actual)) return false;
        var values = new List<string>();
        Value instance = default;
        if (create)
        {
            instance = Temp(method.DeclaringType);
            values.Add($"addr({instance.Name})");
        }
        else if (method.HasThis)
        {
            var receiver = Pop();
            if (!receiver.NonNull || receiver.Type is not ByReferenceType address ||
                address.ElementType.Key() != method.DeclaringType.Key()) return false;
            values.Add(receiver.Name);
        }
        values.AddRange(actual.Select((arg, index) => As(arg, formal[index])));
        Push(result, $"leaf_{callee.Name}({string.Join(", ", values)})");
        if (create) stack.Add(instance);
        return true;
    }

    private void CallValuePath(TypeReference result, string method, List<string> args)
    {
        var operands = string.Join(", ", args);
        var value = Temp(result);
        stack.Add(value);
        if (c.Windows)
        {
            Line("#if !defined(WINDAOT_DIAGNOSTICS)");
            if (!(shareEntryPoll ??= CanShareEntryPoll())) Line("thread_checkpoint();");
        }
        Line($"if (!try_{method}({operands}, {value.Name}))");
        if (c.Windows) Line("#endif");
        Line("{");
        Line($"    {value.Name} = {method}({operands});");
        Check();
        Line("}");
    }
}
