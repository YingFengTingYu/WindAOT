using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // ILC owns the reflection roots. Reuse the signature decoder shared
    // with the compatibility frontend, without constructing RValues, DAM
    // flow or a ReflectionSummary for an ILC application body.
    private ReflectionSummarizer.CallInfo? IlcCall(Module module, in Instruction instruction) =>
        instruction.OpCode is ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj or ILOpCode.Ldftn or ILOpCode.Ldvirtftn
            ? GetReflectionSummarizer(module).Call(instruction.Token)
            : null;

    private static bool NeedsReflectionContext(ReflectionApi api) => api.Kind is
        ReflectionOpKind.Execute or ReflectionOpKind.Bind or ReflectionOpKind.Construct
        or ReflectionOpKind.Instantiate or ReflectionOpKind.AttributeInstances;

    // These facts affect the C++ lowering of non-generic array operations.
    // Store only the operand tokens, resolved separately for each instantiation.
    private Dictionary<(Module, MethodDefinitionHandle, int), (int[]? Source, int[]? Destination)>?
        _ilcArrayOperands;

    private void NoteIlcArrayOperands(MethodInfo method, MethodBodyBlock body, List<Instruction> code,
        int index, ReflectionSummarizer.CallInfo call, ref HashSet<int>? entries)
    {
        if (code[index].OpCode is not (ILOpCode.Call or ILOpCode.Callvirt)) return;
        var key = (method.Module, method.Handle, code[index].Offset);
        _ilcArrayOperands ??= new();
        if (_ilcArrayOperands.ContainsKey(key)) return;
        entries ??= BranchLiveness.NonFallthroughEntries(code, body);
        var reader = method.Module.Reader;
        int count = call.Parameters.Length;
        var source = CppEmitter.ArrayOperandTokens(reader, body, code, index, call.HasThis ? count : count - 1, entries);
        var destination = call.CopyDestination < 0 ? null
            : CppEmitter.ArrayOperandTokens(reader, body, code, index, count - call.CopyDestination - 1, entries);
        _ilcArrayOperands.Add(key, (source, destination));
    }
}

internal sealed partial class CppEmitter
{
    // Follow an array operand back to newarr, using the same C++ stack
    // effects as receiver analysis. Keep a union only if every incoming
    // arm is proved. Backedges, handler entries and escaped locals use
    // the ordinary unknown-receiver boxing and equality paths.
    internal static int[]? ArrayOperandTokens(MetadataReader reader, MethodBodyBlock body,
        List<Instruction> code, int index, int depth, HashSet<int> entries)
    {
        var tokens = new List<int>();
        int paths = 0;
        return Follow(index, depth, null) && tokens.Count != 0 ? tokens.ToArray() : null;

        bool Follow(int cursor, int above, int? local)
        {
            if (++paths > ReflectionSummarizer.MaxAlternatives) return false;
            for (int i = cursor - 1; i >= 0; i--)
            {
                var instruction = code[i];
                var op = instruction.OpCode;
                int next = code[i + 1].Offset;
                bool joined = entries.Contains(next);
                if (joined)
                {
                    foreach (var region in body.ExceptionRegions)
                        if (region.HandlerOffset == next || region.Kind == ExceptionRegionKind.Filter && region.FilterOffset == next)
                            return false;
                    bool found = false;
                    for (int j = 0; j < code.Count; j++)
                    {
                        var branch = code[j];
                        if (branch.SwitchTargets is { } cases ? !cases.Contains(next)
                            : !ILDecoder.IsBranch(branch.OpCode) || branch.Operand != next)
                            continue;
                        if (j > i || branch.OpCode is ILOpCode.Leave or ILOpCode.Leave_s) return false;
                        if (!Follow(j, above + (ConditionalBranchPops(branch.OpCode) ?? 0), local)) return false;
                        found = true;
                    }
                    if (!found) return false;
                }
                if (ILDecoder.IsUnconditionalTransfer(op) || op is ILOpCode.Endfinally or ILOpCode.Endfilter)
                    return joined;
                if (local is not null)
                {
                    if (op is (>= ILOpCode.Stloc_0 and <= ILOpCode.Stloc_3 or ILOpCode.Stloc or ILOpCode.Stloc_s)
                        && ILDecoder.LocalIndex(instruction) == local)
                    {
                        local = null;
                        above = 0;
                    }
                    continue;
                }
                if (ConditionalBranchPops(op) is { } tested)
                {
                    above += tested;
                    continue;
                }
                if (!StackEffect(reader, instruction, out int pop, out int push)) return false;
                if (above >= push)
                {
                    above += pop - push;
                    continue;
                }
                if (op == ILOpCode.Newarr)
                {
                    if (!tokens.Contains(instruction.Token)) tokens.Add(instruction.Token);
                    return true;
                }
                if (op is ILOpCode.Dup or ILOpCode.Castclass or ILOpCode.Isinst)
                {
                    above = 0;
                    continue;
                }
                if (op is not (>= ILOpCode.Ldloc_0 and <= ILOpCode.Ldloc_3 or ILOpCode.Ldloc or ILOpCode.Ldloc_s))
                    return false;
                local = ILDecoder.LocalIndex(instruction);
                if (local is null || code.Any(insn => insn.OpCode is (ILOpCode.Ldloca or ILOpCode.Ldloca_s)
                        && ILDecoder.LocalIndex(insn) == local))
                    return false;
            }
            return false;
        }
    }
}
