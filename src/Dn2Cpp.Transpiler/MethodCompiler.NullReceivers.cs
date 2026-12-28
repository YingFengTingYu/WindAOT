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
    private HashSet<int>? _directSlotLoads;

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
        PushVar(arg, offset);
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

    // A direct load still has its own evaluation-stack entry. Use the source
    // slot only when a known reader consumes it before any effect or join.
    private void FindDirectSlotLoads(List<Instruction> insns, ImmutableArray<ExceptionRegion> handlers)
    {
        if (handlers.Length != 0 || _method.IsRuntimeAsync || _method.IsSynchronized
            || _c.EmitWebGcLiveness || _c.ShadowStackEnabled || SharedTrial || _method.RgctxParam
            || _method.NoAlias || _method.IsObfuscationTarget || _method.InlineCppBody is not null)
            return;

        HashSet<int>? mutable = null;
        foreach (var insn in insns)
        {
            if (insn.OpCode == ILOpCode.Tail)
                return;
            if (insn.OpCode is ILOpCode.Starg or ILOpCode.Starg_s or ILOpCode.Ldarga or ILOpCode.Ldarga_s)
                (mutable ??= new()).Add(~(int)insn.Operand);
            if (insn.OpCode is ILOpCode.Ldloca or ILOpCode.Ldloca_s)
                (mutable ??= new()).Add((int)insn.Operand);
        }

        for (int i = 0; i + 1 < insns.Count; i++)
        {
            var next = insns[i + 1];
            if (!StraightLine(next))
                continue;
            // Decimal literals can change overload resolution or be null
            // pointer constants. Restrict them to typed stores and returns.
            if (insns[i].OpCode is >= ILOpCode.Ldc_i4_0 and <= ILOpCode.Ldc_i4)
            {
                if (CopiesTo(next, "int32_t", -1))
                    Note(i);
                continue;
            }
            if (LoadedSlot(insns[i]) is not int encoded || mutable?.Contains(encoded) == true)
                continue;
            int index = encoded < 0 ? ~encoded : encoded;
            var slots = encoded < 0 ? _args : _locals;
            if ((uint)index >= (uint)slots.Count)
                continue;
            var arg = slots[index];
            if (arg.Kind is StackKind.I4 or StackKind.I8
                && arg.CppType is "int32_t" or "uint32_t" or "int64_t" or "uint64_t")
            {
                // PushVar still performs any narrow-slot normalization. Do
                // not substitute a load when its address or conversion matters.
                if (CopiesTo(next, arg.CppType, encoded) || UnaryTest(next) || BinaryRead(next.OpCode))
                    Note(i);
                else if (i + 2 < insns.Count && StraightLine(insns[i + 2]) && BinaryRead(insns[i + 2].OpCode)
                    && (LoadedSlot(next) is not null || next.OpCode is >= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_i4))
                    Note(i);
                continue;
            }
            if (arg.Kind != StackKind.Ref || !arg.CppType.StartsWith("t_", StringComparison.Ordinal))
                continue;
            var owner = encoded == ~0 && _keepsReceiver ? _method.DeclaringClass
                : arg.Type is { Kind: TypeKind.Class, IsCanonPlaceholder: false } ? arg.Type.Class : null;
            if (owner is not { IsValueType: false, IntrinsicCppName: null }
                || arg.CppType != owner.CppStructPtrName || Compilation.ContainsCanonPlaceholder(owner))
                continue;

            // An immediate reader must consume the entry on this path. In
            // particular, it cannot duplicate it, expose its address, suspend,
            // pass it to a call lowering, or carry it through a stack join.
            bool read = next.OpCode switch
            {
                ILOpCode.Ldfld or ILOpCode.Stfld => true,
                ILOpCode.Ret => _method.Signature.ReturnType.Class == owner,
                _ => UnaryTest(next) || CopiesTo(next, arg.CppType, encoded),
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
                Note(i);
        }

        void Note(int i) => (_directSlotLoads ??= new()).Add(insns[i].Offset);
        bool CopiesTo(Instruction reader, string type, int source)
        {
            if (reader.OpCode == ILOpCode.Ret)
                return !_method.Signature.ReturnType.IsVoid && CppTypes.Of(_method.Signature.ReturnType) == type;
            return ILDecoder.IsStoreLocal(reader.OpCode) && ILDecoder.LocalIndex(reader) is int destination
                && (uint)destination < (uint)_locals.Count && destination != source
                && _locals[destination].CppType == type;
        }
        bool UnaryTest(Instruction test) =>
            test.OpCode is ILOpCode.Brtrue or ILOpCode.Brtrue_s or ILOpCode.Brfalse or ILOpCode.Brfalse_s
            && _liveness?.VerdictAt(test.Offset) is null;
        static bool BinaryRead(ILOpCode op) => op is ILOpCode.Add or ILOpCode.Sub or ILOpCode.Mul
            or ILOpCode.And or ILOpCode.Or or ILOpCode.Xor or >= ILOpCode.Ceq and <= ILOpCode.Clt_un;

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
