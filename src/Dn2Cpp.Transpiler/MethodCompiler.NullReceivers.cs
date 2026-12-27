using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Argument 0 is the receiver throughout: the body neither stores to its slot nor takes
    // the slot's address.
    private bool _keepsReceiver;
    private bool _receiverNeverNull;
    // Nullability at a join is weaker than object identity. Only an actual
    // load from the fixed receiver slot can certify a dictionary transfer.
    private StackEntry? _lastThisLoad;
    private int _entryFieldRead = -1;
    private HashSet<int>? _testedLoads;
    private HashSet<int>? _directArgumentLoads;

    private void SetupReceiverFacts(List<Instruction> insns, ImmutableArray<ExceptionRegion> handlers)
    {
        _keepsReceiver = !_method.IsStatic && !_method.DeclaringClass.IsValueType
            && !insns.Exists(static insn => insn.OpCode is ILOpCode.Starg or ILOpCode.Starg_s
                or ILOpCode.Ldarga or ILOpCode.Ldarga_s && (int)insn.Operand == 0);
        _receiverNeverNull = _keepsReceiver && _c.ReceiverNeverNull(_method);
        // With a fixed receiver, an unconditional first load from this already
        // faults before any observable effect. Before that load permit only
        // argument reads, with no conversion, branch, call or exception region.
        if (!_keepsReceiver || !handlers.IsEmpty || _method.IsRuntimeAsync || _method.IsSynchronized
            || _method.Name == ".ctor" || _c.IsHotUpdate || _backend is not ConsoleBackend
            || _method.DeclaringClass.IntrinsicCppName is not null)
            return;
        foreach (var instruction in insns)
        {
            if (instruction.OpCode == ILOpCode.Nop)
                continue;
            if (LoadedSlot(instruction) is int slot && slot < 0 && (uint)~slot < (uint)_args.Count
                && (slot == ~0 || _args[~slot].Kind is StackKind.I4 or StackKind.I8))
                continue;
            if (instruction.OpCode == ILOpCode.Ldfld)
                _entryFieldRead = instruction.Offset;
            break;
        }
    }

    private void PushArg(int index, int offset)
    {
        var arg = _args[index];
        if (_directArgumentLoads?.Contains(offset) == true)
            PushEntry(new StackEntry(arg.Name, arg.Kind, arg.CppType, StaticType: arg.Type));
        else
            PushVar(arg);
        if (index == 0 && _keepsReceiver)
        {
            Top = Top with { Receiver = _receiverNeverNull ? ReceiverFact.NonNull : ReceiverFact.Own };
            if (SharedDirectCallees is not null)
                _lastThisLoad = Top;
        }
    }

    private void FinishEntryFieldRead(int offset, ClassInfo owner, FieldInfo field, StackEntry receiver)
    {
        if (offset != _entryFieldRead || receiver.Kind != StackKind.Ref || receiver.Receiver != ReceiverFact.Own
            || field.IsStatic || field.IsLiteral || field.DeclaringClass != owner || owner != _method.DeclaringClass)
            return;
        _c.NoteEntryReceiverRead(_method);
        // The first load has already been emitted with its check. Later loads
        // of the unchanged this cannot hand a null receiver to another method.
        _receiverNeverNull = true;
    }

    // Only an ordinary managed reference with its exact declared spelling
    // can be read directly. Each ldarg still produces a fresh stack entry.
    private void FindDirectArgumentLoads(List<Instruction> insns, ImmutableArray<ExceptionRegion> handlers)
    {
        if (_args.Count == 0 || handlers.Length != 0 || _method.IsRuntimeAsync || _method.IsSynchronized
            || _c.EmitWebGcLiveness || _c.ShadowStackEnabled || SharedTrial || _method.RgctxParam
            || _method.NoAlias || _method.IsObfuscationTarget || _method.InlineCppBody is not null)
            return;

        HashSet<int>? mutable = null;
        foreach (var insn in insns)
        {
            if (insn.OpCode == ILOpCode.Tail)
                return;
            if (insn.OpCode is ILOpCode.Starg or ILOpCode.Starg_s or ILOpCode.Ldarga or ILOpCode.Ldarga_s)
                (mutable ??= new()).Add((int)insn.Operand);
        }

        for (int i = 0; i + 1 < insns.Count; i++)
        {
            if (LoadedSlot(insns[i]) is not int encoded || encoded >= 0)
                continue;
            int index = ~encoded;
            if ((uint)index >= (uint)_args.Count || mutable?.Contains(index) == true)
                continue;
            var arg = _args[index];
            if (arg.Kind != StackKind.Ref || !arg.CppType.StartsWith("t_", StringComparison.Ordinal))
                continue;
            var owner = index == 0 && _keepsReceiver ? _method.DeclaringClass
                : arg.Type is { Kind: TypeKind.Class, IsCanonPlaceholder: false } ? arg.Type.Class : null;
            if (owner is not { IsValueType: false, IntrinsicCppName: null }
                || arg.CppType != owner.CppStructPtrName || Compilation.ContainsCanonPlaceholder(owner))
                continue;

            // An immediate reader must consume the entry on this path. In
            // particular, it cannot duplicate it, expose its address, suspend,
            // pass it to a call lowering, or carry it through a stack join.
            var next = insns[i + 1];
            if (!StraightLine(next))
                continue;
            bool read = next.OpCode switch
            {
                ILOpCode.Ldfld or ILOpCode.Stfld => true,
                ILOpCode.Ret => _method.Signature.ReturnType.Class == owner,
                ILOpCode.Brtrue or ILOpCode.Brtrue_s or ILOpCode.Brfalse or ILOpCode.Brfalse_s =>
                    _liveness?.VerdictAt(next.Offset) is null,
                _ => ILDecoder.IsStoreLocal(next.OpCode) && ILDecoder.LocalIndex(next) is int local
                    && (uint)local < (uint)_locals.Count && _locals[local].CppType == arg.CppType
                    && _locals[local].Kind == StackKind.Ref,
            };
            // A simple setter can load the receiver and the value back to
            // back. The second load cannot write through the first entry.
            if (!read && i + 2 < insns.Count && insns[i + 2].OpCode == ILOpCode.Stfld
                && StraightLine(insns[i + 2]) && LoadedSlot(next) is int other && other < 0
                && (uint)~other < (uint)_args.Count)
            {
                var value = _args[~other];
                read = value.Kind is StackKind.I4 or StackKind.I8 or StackKind.R8
                    || value.Kind == StackKind.Ref && value.CppType.StartsWith("t_", StringComparison.Ordinal);
            }
            if (read)
                (_directArgumentLoads ??= new()).Add(insns[i].Offset);
        }

        bool StraightLine(Instruction step) => !_labels.Contains(step.Offset)
            && _liveness?.LiveAt(step.Offset) != false && _liveness?.ElidedAt(step.Offset) != true;
    }

    /// <summary>Whether <paramref name="obj"/> needs no null check.</summary>
    private bool NeverNull(StackEntry obj) => obj.NonNull || obj.Receiver == ReceiverFact.NonNull
        || obj.Receiver == ReceiverFact.Own && _receiverNeverNull;

    /// <summary>The loads of a local or argument which the branch before them has just found
    /// not to be null: C# tests the receiver of <c>v?.M()</c> and then loads it again.</summary>
    private HashSet<int>? TestedLoads(List<Instruction> insns, ImmutableArray<ExceptionRegion> handlers)
    {
        HashSet<int>? loads = null;
        for (int i = 1; i + 1 < insns.Count; i++)
        {
            var test = insns[i];
            bool onTrue = test.OpCode is ILOpCode.Brtrue or ILOpCode.Brtrue_s;
            if (!onTrue && test.OpCode is not (ILOpCode.Brfalse or ILOpCode.Brfalse_s)
                || LoadedSlot(insns[i - 1]) is not { } slot || _labels.Contains(test.Offset))
                continue;
            int load = onTrue ? insns.FindIndex(insn => insn.Offset == (int)test.Operand) : i + 1;
            if (load > 0 && LoadedSlot(insns[load]) == slot
                && (onTrue ? EnteredOnlyBy(test, insns, load, handlers) : !_labels.Contains(insns[load].Offset)))
                (loads ??= new()).Add(insns[load].Offset);
        }
        return loads;
    }

    /// <summary>Whether control reaches the instruction at <paramref name="index"/>, the target
    /// of <paramref name="branch"/>, in no other way: no other branch, no fallthrough and no
    /// exception handler that starts there.</summary>
    private static bool EnteredOnlyBy(Instruction branch, List<Instruction> insns, int index,
        ImmutableArray<ExceptionRegion> handlers)
    {
        int target = insns[index].Offset;
        foreach (var handler in handlers)
            if (handler.HandlerOffset == target || handler.FilterOffset == target)
                return false;
        return ILDecoder.IsUnconditionalTransfer(insns[index - 1].OpCode)
            && !insns.Exists(insn => insn.Offset != branch.Offset
                && (ILDecoder.IsBranch(insn.OpCode) && (int)insn.Operand == target
                    || insn.SwitchTargets?.Contains(target) == true));
    }

    /// <summary>The local an instruction loads, or the complement of the argument.</summary>
    private static int? LoadedSlot(Instruction insn) => insn.OpCode switch
    {
        >= ILOpCode.Ldarg_0 and <= ILOpCode.Ldarg_3 => ~(int)(insn.OpCode - ILOpCode.Ldarg_0),
        ILOpCode.Ldarg_s or ILOpCode.Ldarg => ~(int)insn.Operand,
        >= ILOpCode.Ldloc_0 and <= ILOpCode.Ldloc_3 or ILOpCode.Ldloc_s or ILOpCode.Ldloc => ILDecoder.LocalIndex(insn),
        _ => null,
    };
}
