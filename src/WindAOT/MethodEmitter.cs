using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text;

namespace WindAOT;

internal readonly record struct Value(TypeReference Type, string Name, string? Token = null, FieldReference? Data = null, bool? KnownTruth = null, TypeReference? Represented = null,
    object? Constant = null, MethodPlan? Reflected = null, bool NonNull = false);

/// <summary>
/// Lower CIL once, at compile time. The evaluation stack is a list of typed C++ names.
/// Each control-flow edge assigns typed block arguments before a direct C++ branch.
/// </summary>
internal sealed partial class MethodEmitter(Compiler compiler, MethodPlan plan, bool inlineLeaf = false, bool valuePath = false)
{
    private readonly Compiler c = compiler;
    private readonly MethodPlan plan = plan;
    private readonly TypeReference[] parameters = plan.Arguments;
    private readonly TypeReference[] locals = plan.Definition.Body.Variables.Select(v => plan.Context.Bind(v.VariableType)).ToArray();
    private TypeSystem Core => c.Core;
    private MethodDefinition Method => plan.Definition;
    private readonly StringBuilder declarations = new();
    private readonly StringBuilder body = new();
    private readonly List<Value> stack = [];
    private readonly List<string> roots = [];
    private readonly HashSet<int> mutableArguments = [];
    private readonly HashSet<Instruction> leaders = [];
    private readonly HashSet<Instruction> loopHeaders = [];
    private readonly Queue<Instruction> pending = [];
    private readonly Dictionary<Instruction, Value[]> entries = [];
    private int serial;
    private Instruction current = null!;
    private TypeReference? constraint;

    private void Line(string code)
    {
        if (!c.CheckOnly) body.Append("    ").AppendLine(code);
    }
    private static string Label(Instruction i) => $"L_{i.Offset:x4}";
    private TypeReference Bind(TypeReference t) => plan.Context.Bind(t);

    private void Track(string variable, TypeReference t)
    {
        foreach (var root in c.Roots(variable, t))
            roots.Add($"{{ {root.Address}, {(root.Interior ? "true" : "false")} }}");
    }

    private void Declare(TypeReference t, string name, bool storage = true, bool track = true)
    {
        declarations.AppendLine($"    {(storage ? c.Storage(t) : c.Cpp(t))} {name}{{}};");
        if (track) Track(name, t);
    }

    private Value Temp(TypeReference type, string? expr = null, bool track = true)
    {
        if (track && expr != null && !inlineLeaf && !valuePath && !c.CheckOnly &&
            c.Category(type) == Kind.Reference)
        {
            string slot = TakeReferenceSlot();
            Line($"{slot} = {expr};");
            return new Value(type, slot);
        }
        string name = "v" + serial++;
        Declare(type, name, false, track);
        if (expr != null) Line($"{name} = {expr};");
        return new Value(type, name);
    }

    private void Push(TypeReference type, string expr)
    {
        if (c.Category(type) == Kind.Void) Line(expr + ";");
        else stack.Add(Temp(type, expr));
    }

    private Value Pop()
    {
        if (stack.Count == 0) throw new Diagnostic("Evaluation stack underflow.");
        var v = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        return v;
    }

    private Value[] Pop(int n)
    {
        if (n > stack.Count) throw new Diagnostic("Insufficient arguments on evaluation stack.");
        var args = stack.GetRange(stack.Count - n, n).ToArray();
        stack.RemoveRange(stack.Count - n, n);
        return args;
    }

    private string As(Value v, TypeReference target)
    {
        if (v.Token != null) throw new Diagnostic("A metadata token escaped its intrinsic.");
        var from = c.Category(v.Type);
        var to = c.Category(target);
        if (from == Kind.Value && to == Kind.Value && target.Key() == v.Type.Key()) return v.Name;
        if (from == Kind.Reference && to == Kind.Reference || from == Kind.Address && to == Kind.Address)
            return v.Name;
        if (from == Kind.Address && to == Kind.Native) return $"reinterpret_cast<uintptr_t>({v.Name})";
        if (from == Kind.Native && to == Kind.Address) return $"reinterpret_cast<byte*>({v.Name})";
        if (IsNumber(from) && IsNumber(to))
        {
            if (c.Cpp(v.Type) == c.Storage(target)) return v.Name;
            return $"static_cast<{c.Storage(target)}>({v.Name})";
        }
        throw new Diagnostic($"Cannot assign '{v.Type}' to '{target}'.");
    }

    private static bool IsNumber(Kind kind) => kind is Kind.I4 or Kind.I8 or Kind.Native or Kind.F4 or Kind.F8;

    private void Discover(Instruction first, Value[] args)
    {
        if (entries.TryGetValue(first, out var entry))
        {
            if (entry.Length != args.Length) throw new Diagnostic($"Stack height mismatch at {Label(first)}.");
            for (int i = 0; i < args.Length; i++)
            {
                Kind incomingKind = c.Category(args[i].Type), expectedKind = c.Category(entry[i].Type);
                if (incomingKind != expectedKind && !(Floating(incomingKind) && Floating(expectedKind)))
                    throw new Diagnostic($"Stack type mismatch at {Label(first)} in slot {i}: {incomingKind} / {expectedKind}.");
            }
            return;
        }
        var incoming = new Value[args.Length];
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i].Token != null) throw new Diagnostic("Metadata token across a block boundary.");
            var t = c.Category(args[i].Type) == Kind.I4 ? Core.Int32 : args[i].Type;
            incoming[i] = new Value(t, $"b{first.Offset:x4}_{i}");
            Declare(t, incoming[i].Name, false);
        }
        entries.Add(first, incoming);
        pending.Enqueue(first);
    }

    private void Edge(Instruction dest, string indent = "")
    {
        var args = stack.ToArray();
        Discover(dest, args);
        var target = entries[dest];
        // A back edge can rotate block arguments, so stage parallel copies before assigning.
        if (args.Any(a => target.Any(t => t.Name == a.Name)))
            args = args.Select(a => Temp(a.Type, a.Name)).ToArray();
        for (int i = 0; i < target.Length; i++)
            Line($"{indent}{target[i].Name} = {As(args[i], target[i].Type)};");
        // The target has its own rooted copies. Keep the lowering state
        // intact here because a conditional edge also has a fallthrough.
        for (int i = 0; i < activeReferences; i++)
            Line($"{indent}{referenceSlots[i]} = nullptr;");
        Line($"{indent}goto {Label(dest)};");
    }

    private void Condition(string expr, Instruction dest)
    {
        Line($"if ({expr}) {{");
        Edge(dest, "    ");
        Line("}");
    }

    private void FindLeaders()
    {
        void Branch(Instruction from, Instruction to)
        {
            leaders.Add(to);
            if (c.Windows && to.Offset <= from.Offset) loopHeaders.Add(to);
        }

        var code = Method.Body.Instructions;
        if (code.Count == 0) throw new Diagnostic("Empty method body.");
        leaders.Add(code[0]);
        foreach (var ins in code)
        {
            if (ins.OpCode.Code is Code.Starg or Code.Starg_S or Code.Ldarga or Code.Ldarga_S)
                mutableArguments.Add(((ParameterDefinition)ins.Operand).Index + (Method.HasThis ? 1 : 0));
            if (ins.Operand is Instruction dest) Branch(ins, dest);
            if (ins.Operand is Instruction[] targets)
                foreach (var target in targets) Branch(ins, target);
            if (ins.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw
                && ins.Next != null) leaders.Add(ins.Next);
        }
        Discover(code[0], []);
        PrepareHandlers();
    }

    internal string Emit()
    {
        if (valuePath && (!LocalData(plan.Result) || !parameters.All(LocalData) || !locals.All(LocalData))) return "";
        string prototype = c.Prototype(plan, inlineLeaf);
        for (int i = 0; i < parameters.Length; i++) Track("a" + i, parameters[i]);
        for (int i = 0; i < locals.Length; i++) Declare(locals[i], "l" + i);
        FindLeaders();
        // BeforeFieldInit types only require initialization by the first static
        // field access. Field() emits that check, including for ldsflda.
        if (Method.Name != ".cctor" && !Method.DeclaringType.IsBeforeFieldInit &&
            (Method.IsStatic || Method.IsConstructor || Method.DeclaringType.IsValueType))
        {
            if (c.Initializer(plan.Context.Owner) is { } init) Line($"{init}(); if (error) goto propagate;");
        }
        Line($"goto {Label(Method.Body.Instructions[0])};");
        while (pending.TryDequeue(out var first))
        {
            activeReferences = 0;
            stack.Clear();
            stack.AddRange(entries[first]);
            body.AppendLine($"{Label(first)}:");
            current = first;
            if (c.Windows && c.Trace) Line($"wa_frame.offset = {first.Offset}u;");
            // Every backward branch (including switch and leave) reaches a
            // registered frame with complete block arguments at this label.
            if (!inlineLeaf && !valuePath && loopHeaders.Contains(first)) Line("loop_checkpoint();");
            while (true)
            {
                if (c.Trace) Line($"// IL_{current.Offset:x4} {current.OpCode.Name}");
                try
                {
                    if (inlineLeaf && current.OpCode.Code == Code.Call &&
                        !LeafIntrinsic((MethodReference)current.Operand)) return "";
                    if (valuePath ? LowerValuePath(current) : Lower(current)) break;
                    ReleaseConsumedReferences();
                    if (current.Next == null) throw new Diagnostic("Control flow falls off the end of the method.");
                    if (leaders.Contains(current.Next)) { Edge(current.Next); break; }
                    current = current.Next;
                }
                catch (Exception ex) when (ex is Diagnostic or AssemblyResolutionException or ResolutionException or OverflowException)
                {
                    throw new Diagnostic($"IL_{current.Offset:x4} ({current.OpCode.Name}): {ex.Message}");
                }
            }
        }
        if (valuePath) return ValueDefinition();
        if (inlineLeaf)
            return hasFailureEdge ? "" : $"{prototype} {{\n{declarations}{body}}}\n";
        WriteHandlers();
        body.AppendLine("propagate:");
        if (c.Windows) Line("remember_failure();");
        Line(c.Category(plan.Result) == Kind.Void ? "return;" : "return {};");
        if (c.CheckOnly) return "";
        var sb = new StringBuilder();
        sb.AppendLine("// " + Compiler.Quoted(plan.Display));
        sb.AppendLine(prototype + " {");
        if (c.Windows) sb.AppendLine($"    CallFrame wa_frame({plan.Id}u);");
        if (c.Windows && Compiler.Unmanaged(Method)) sb.AppendLine("    ManagedExecution callback_execution;");
        if (Method.Body.Instructions.Any(i => i.OpCode.Code == Code.Localloc)) sb.AppendLine("    LocalMemory local_memory;");
        sb.Append(declarations);
        if (roots.Count > 0)
        {
            sb.AppendLine("    const Root roots[] = {");
            foreach (var root in roots) sb.AppendLine($"        {root},");
            sb.AppendLine("    };");
            sb.AppendLine("    Frame frame(roots);");
        }
        if (c.Windows) sb.AppendLine("    thread_checkpoint();");
        sb.Append(body);
        sb.AppendLine("}");
        return sb.ToString();
    }

    private void LoadVariable(bool arg, int index, bool address = false, bool store = false)
    {
        TypeReference type = (arg ? parameters : locals)[index];
        string name = (arg ? "a" : "l") + index;
        if (store) Line($"{name} = {As(Pop(), type)};");
        // ldarga/ldloca point to this native frame. Any references *inside*
        // that slot are tracked independently. A copy of a stable argument
        // also has an existing root for the entire method. An exposed or
        // overwritten argument can change while a previous copy is live.
        else if (address) stack.Add(Temp(new ByReferenceType(type), $"addr({name})", track: false) with { NonNull = true });
        else if (arg && !mutableArguments.Contains(index) && c.Category(type) is Kind.Address or Kind.Reference)
            stack.Add(Temp(type, c.ReadValue(type, name), track: false) with
            {
                NonNull = inlineLeaf && LeafArgumentNonNull(index)
            });
        else Push(type, c.ReadValue(type, name));
    }

    private bool Lower(Instruction i)
    {
        var op = i.OpCode.Code;
        int Arg() => ((ParameterDefinition)i.Operand).Index + (Method.HasThis ? 1 : 0);
        int Local() => ((VariableDefinition)i.Operand).Index;
        switch (op)
        {
            case Code.Volatile:
                Line("std::atomic_thread_fence(std::memory_order_seq_cst);");
                break;
            case Code.Nop: case Code.Break: case Code.Readonly: case Code.Tail: case Code.Unaligned: break;
            case Code.Constrained: constraint = Bind((TypeReference)i.Operand); break;
            case Code.Ldarg_0:
            case Code.Ldarg_1:
            case Code.Ldarg_2:
            case Code.Ldarg_3:
                LoadVariable(true, op - Code.Ldarg_0); break;
            case Code.Ldarg: case Code.Ldarg_S: LoadVariable(true, Arg()); break;
            case Code.Ldarga: case Code.Ldarga_S: LoadVariable(true, Arg(), true); break;
            case Code.Starg: case Code.Starg_S: LoadVariable(true, Arg(), store: true); break;
            case Code.Ldloc_0:
            case Code.Ldloc_1:
            case Code.Ldloc_2:
            case Code.Ldloc_3:
                LoadVariable(false, op - Code.Ldloc_0); break;
            case Code.Ldloc: case Code.Ldloc_S: LoadVariable(false, Local()); break;
            case Code.Ldloca: case Code.Ldloca_S: LoadVariable(false, Local(), true); break;
            case Code.Stloc_0:
            case Code.Stloc_1:
            case Code.Stloc_2:
            case Code.Stloc_3:
                LoadVariable(false, op - Code.Stloc_0, store: true); break;
            case Code.Stloc: case Code.Stloc_S: LoadVariable(false, Local(), store: true); break;
            case >= Code.Ldc_I4_M1 and <= Code.Ldc_I4_8:
            case Code.Ldc_I4: case Code.Ldc_I4_S:
                int number = op is Code.Ldc_I4 or Code.Ldc_I4_S ? Convert.ToInt32(i.Operand) : op - Code.Ldc_I4_0;
                stack.Add(Temp(Core.Int32, $"{unchecked((uint)number)}u") with { Constant = number });
                break;
            case Code.Ldc_I8: Push(Core.Int64, $"{unchecked((ulong)(long)i.Operand)}ull"); break;
            case Code.Ldc_R4: Push(Core.Single, $"float32({BitConverter.SingleToUInt32Bits((float)i.Operand)}u)"); break;
            case Code.Ldc_R8: Push(Core.Double, $"float64({BitConverter.DoubleToUInt64Bits((double)i.Operand)}ull)"); break;
            case Code.Ldnull: stack.Add(Temp(Core.Object, "nullptr", track: false)); break;
            case Code.Ldstr:
                stack.Add(Temp(Core.String, c.Literal((string)i.Operand)) with { Constant = i.Operand });
                Check();
                break;
            case Code.Dup: var v = Pop(); stack.Add(v); stack.Add(v); break;
            case Code.Pop: Pop(); break;
            case Code.Ret:
                if (c.Category(plan.Result) == Kind.Void) Line("return;");
                else Line($"return {c.ReadValue(plan.Result, As(Pop(), plan.Result))};");
                if (stack.Count != 0) throw new Diagnostic("Nonempty stack at ret.");
                return true;
            case Code.Br: case Code.Br_S: Edge((Instruction)i.Operand); return true;
            // IntPtr.Size and UIntPtr.Size are properties of the selected ABI.
            // Discard an untaken constant edge before discovering its callees.
            case Code.Ceq or Code.Beq or Code.Beq_S or Code.Bne_Un or Code.Bne_Un_S
                when stack.Count >= 2 && stack[^2].Constant is int lhs && stack[^1].Constant is int rhs &&
                     c.Category(stack[^2].Type) == Kind.I4 && c.Category(stack[^1].Type) == Kind.I4:
                Pop();
                Pop();
                bool equal = lhs == rhs;
                if (op == Code.Ceq)
                {
                    stack.Add(Temp(Core.Int32, equal ? "1u" : "0u") with { KnownTruth = equal, Constant = equal ? 1 : 0 });
                    break;
                }
                if (equal == (op is Code.Bne_Un or Code.Bne_Un_S)) break;
                Edge((Instruction)i.Operand);
                return true;
            case Code.Brfalse:
            case Code.Brfalse_S:
            case Code.Brtrue:
            case Code.Brtrue_S:
                var test = Pop();
                bool negate = op is Code.Brfalse or Code.Brfalse_S;
                if (test.KnownTruth is bool truth)
                {
                    if (truth == negate) break;
                    Edge((Instruction)i.Operand);
                    return true;
                }
                Condition((negate ? "!" : "") + test.Name, (Instruction)i.Operand); break;
            case Code.Switch:
                var targets = (Instruction[])i.Operand;
                Line($"switch ({Pop().Name}) {{");
                for (int k = 0; k < targets.Length; k++) { Line($"case {k}:"); Edge(targets[k], "    "); }
                Line("default: break;\n    }");
                break;
            case Code.Leave: case Code.Leave_S: Leave((Instruction)i.Operand); return true;
            case Code.Endfilter: EndFilter(); return true;
            case Code.Endfinally: EndFinally(); return true;
            case Code.Throw: Throw(Pop()); return true;
            case Code.Rethrow: Rethrow(); return true;
            case Code.Call:
            case Code.Callvirt:
            case Code.Newobj:
                if (c.CheckOnly) CheckCall((MethodReference)i.Operand, op);
                else Call((MethodReference)i.Operand, op);
                constraint = null;
                break;
            default:
                if (!Numeric(i) && !Memory(i)) throw new Diagnostic($"Unsupported IL instruction '{i.OpCode.Name}'.");
                break;
        }
        return false;
    }
}
