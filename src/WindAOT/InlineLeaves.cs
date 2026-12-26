using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly Dictionary<int, string?> leaves = [];

    internal bool InlineLeaf(MethodPlan target, Value[] arguments)
    {
        if (CheckOnly || Trace || target.Definition.Parameters.Count != arguments.Length) return false;
        // This proof belongs to the call site. A cached helper may be used
        // with a local's address and still be unsafe for a later null byref.
        foreach (var parameter in target.Definition.Parameters)
            if (Meta.Strip(parameter.ParameterType).IsByReference && !arguments[parameter.Index].NonNull)
                return false;
        if (!leaves.TryGetValue(target.Id, out string? code))
        {
            var method = target.Definition;
            // Use the same IL lowering as a normal call. The whitelist excludes
            // allocations, type initializers, handlers and unbounded work.
            // Reachable calls are checked during lowering, after target-specific
            // branch folding. Any failure edge also disqualifies the candidate.
            if (method.Body.CodeSize <= 64 && !method.Body.HasExceptionHandlers &&
                method.DeclaringType.IsBeforeFieldInit && method.Name != ".cctor" &&
                (method.ImplAttributes & (MethodImplAttributes.NoInlining | MethodImplAttributes.NoOptimization |
                    MethodImplAttributes.Synchronized)) == 0 && !Unmanaged(method) &&
                method.Body.Instructions.All(LeafInstruction))
                code = new MethodEmitter(this, target, inlineLeaf: true).Emit();
            leaves.Add(target.Id, code);
        }
        return !string.IsNullOrEmpty(code);
    }

    internal static bool LeafInstruction(Instruction i) => i.OpCode.Code switch
    {
        Code.Nop or Code.Ret or Code.Dup or Code.Pop or Code.Ldnull or Code.Call or
        Code.Ldarg_0 or Code.Ldarg_1 or Code.Ldarg_2 or Code.Ldarg_3 or Code.Ldarg or Code.Ldarg_S or
        Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3 or Code.Ldloc or Code.Ldloc_S or
        Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3 or Code.Stloc or Code.Stloc_S or
        Code.Ldfld or Code.Stfld or >= Code.Ldc_I4_M1 and <= Code.Ldc_I4_8 or
        Code.Ldc_I4 or Code.Ldc_I4_S or Code.Ldc_I8 or Code.Ldc_R4 or Code.Ldc_R8 or
        Code.Add or Code.Sub or Code.Mul or Code.Neg or Code.Not or Code.Or or Code.And or Code.Xor or
        Code.Shl or Code.Shr or Code.Shr_Un or Code.Ceq or Code.Clt or Code.Clt_Un or Code.Cgt or Code.Cgt_Un or
        Code.Conv_I4 or Code.Conv_U4 or Code.Conv_I8 or Code.Conv_U8 => true,
        _ => i.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch &&
            i.Operand is Instruction dest && dest.Offset > i.Offset && i.OpCode.Code is not (Code.Leave or Code.Leave_S)
    };

    private void WriteLeaves(StringBuilder sb)
    {
        if (Windows) sb.AppendLine("#if !defined(WINDAOT_DIAGNOSTICS)");
        foreach (string? leaf in leaves.Values)
            if (!string.IsNullOrEmpty(leaf)) sb.AppendLine(leaf);
        foreach (string? path in valuePaths.Values)
            if (!string.IsNullOrEmpty(path)) sb.AppendLine(path);
        if (Windows) sb.AppendLine("#endif");
    }
}

internal sealed partial class MethodEmitter
{
    private bool hasFailureEdge;
    private bool? shareEntryPoll;

    private bool LeafArgumentNonNull(int index)
    {
        if (Method.HasThis && index == 0) return true;
        var parameter = Method.Parameters[index - (Method.HasThis ? 1 : 0)];
        return Meta.Strip(parameter.ParameterType).IsByReference;
    }

    private bool LeafIntrinsic(MethodReference call)
    {
        if (call.HasThis || call is GenericInstanceMethod || !call.DeclaringType.Framework()) return false;
        string owner = call.DeclaringType.FullName;
        if (owner is "System.IntPtr" or "System.UIntPtr")
            return call.Name == "get_Size" && !call.HasParameters && call.ReturnType.MetadataType == MetadataType.Int32;

        // Only the 64 x 64 -> high, out low overloads. A byref reloaded from
        // a field or a local can still be null even with non-null inputs.
        var p = call.Parameters;
        var word = call.ReturnType.MetadataType;
        return owner == "System.Math" && call.Name == "BigMul" && p.Count == 3 &&
            word is MetadataType.Int64 or MetadataType.UInt64 &&
            p[0].ParameterType.MetadataType == word && p[1].ParameterType.MetadataType == word &&
            p[2].ParameterType is ByReferenceType low && low.ElementType.MetadataType == word &&
            stack.Count >= 3 && stack[^1].NonNull;
    }

    private bool CanShareEntryPoll()
    {
        // Every non-inlined method still polls on entry, including recursive
        // calls. Even a loop whose only call is inlined must keep polling.
        var il = Method.Body;
        if (il.CodeSize > 256 || il.HasExceptionHandlers || Compiler.Unmanaged(Method) ||
            (Method.ImplAttributes & (MethodImplAttributes.NoOptimization | MethodImplAttributes.Synchronized)) != 0)
            return false;
        bool returns = false;
        foreach (var i in il.Instructions)
        {
            if (i.Operand is Instruction dest && dest.Offset <= i.Offset ||
                i.Operand is Instruction[] targets && targets.Any(t => t.Offset <= i.Offset))
                return false;
            if (i.OpCode.Code == Code.Ret) returns = true;
        }
        return returns;
    }

    private void LeafCall(TypeReference result, string call)
    {
        string assign = "";
        if (c.Category(result) != Kind.Void)
        {
            var value = Temp(result);
            stack.Add(value);
            assign = value.Name + " = ";
        }
        if (c.Windows)
        {
            // The normal method remains available to indirect calls and tracing.
            // Only short, acyclic callers share the existing entry poll.
            Line("#if defined(WINDAOT_DIAGNOSTICS)");
            Line($"{assign}{call};");
            Check();
            Line("#else");
            if (!(shareEntryPoll ??= CanShareEntryPoll())) Line("thread_checkpoint();");
        }
        Line($"{assign}leaf_{call};");
        if (c.Windows) Line("#endif");
    }
}
