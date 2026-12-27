using System.Text;

namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    // An image mask outside the ordinary schema names a complete method run.
    // Each logical row retains its own address and standard block/length header.
    private const ulong MethodRunTag = 1UL << 63;
    private const ulong MethodRunFields =
        (1UL << (int)MethodColumn.DeclaringType) | (1UL << (int)MethodColumn.ReturnType) |
        (1UL << (int)MethodColumn.Parameters) | (1UL << (int)MethodColumn.Attrs) |
        (1UL << (int)MethodColumn.FnPtr) | (1UL << (int)MethodColumn.Invoker) |
        (1UL << (int)MethodColumn.MetadataToken) | (1UL << (int)MethodColumn.GenericArgs) |
        (1UL << (int)MethodColumn.GvmRootDepth) | (1UL << (int)MethodColumn.GvmRootToken) |
        (1UL << (int)MethodColumn.GenericParameters) | (1UL << (int)MethodColumn.DefinitionSignature);

    private readonly record struct MethodRunConstants(
        ushort Shape, ushort Result, ushort Invoker, ushort Formals, ushort Signature,
        ushort Attributes, ushort Depth, int RootToken);
    private readonly record struct MethodRunItem(ushort Parameters, ushort Target, ushort Arguments);
    private readonly record struct MethodRun(
        string Storage, int Offset, int Block, int First, int Count, int Limit, int Owner, MethodRunConstants Constants);

    // Collect only from ordinary, independently validated rows. A new column,
    // missing pointer, different shape or out-of-range value disqualifies the
    // entire table. Neither native nor adjacent records participate.
    private sealed class MethodRunDraft(int count, int pool)
    {
        internal readonly int Pool = pool;
        internal readonly int[] Offsets = new int[count];
        internal readonly MethodRunItem[] Items = new MethodRunItem[count];
        internal MethodRunConstants Constants;
        internal int Owner;
        internal bool Valid = true;

        internal void Observe(int index, int shape, ulong mask, ulong[] values, int pointers)
        {
            if (!Valid) return;
            // The ordinary codec omits attribute bits that can be derived
            // from the shape. ValidateMetadataRow restores the exact value.
            if (values.Length != 36 || (mask | (1UL << (int)MethodColumn.Attrs)) != MethodRunFields
                || shape is < 0 or > ushort.MaxValue
                || pointers > ushort.MaxValue)
            {
                Valid = false;
                return;
            }
            long attrs = ReadMetadataSigned(values[(int)MethodColumn.Attrs]);
            long depth = ReadMetadataSigned(values[(int)MethodColumn.GvmRootDepth]);
            long token = ReadMetadataSigned(values[(int)MethodColumn.GvmRootToken]);
            if (attrs is < 0 or > ushort.MaxValue || depth is <= 0 or > ushort.MaxValue
                || token is <= 0 or > int.MaxValue || values[(int)MethodColumn.GenericParamCount] == 0
                || values[(int)MethodColumn.ParamCount] == 0)
            {
                Valid = false;
                return;
            }
            // ValidateMetadataRow already checked each one-based pointer ID.
            ushort Slot(MethodColumn field) => checked((ushort)values[(int)field]);
            var constants = new MethodRunConstants((ushort)shape, Slot(MethodColumn.ReturnType),
                Slot(MethodColumn.Invoker), Slot(MethodColumn.GenericParameters),
                Slot(MethodColumn.DefinitionSignature), (ushort)attrs, (ushort)depth, (int)token);
            int owner = Slot(MethodColumn.DeclaringType);
            if (index == 0)
            {
                Owner = owner;
                Constants = constants;
            }
            else if (owner != Owner || constants != Constants)
            {
                Valid = false;
                return;
            }
            Items[index] = new MethodRunItem(Slot(MethodColumn.Parameters),
                Slot(MethodColumn.FnPtr), Slot(MethodColumn.GenericArgs));
        }
    }

    private readonly List<MethodRun> _methodRuns = new();
    private readonly List<MethodRunItem> _methodRunItems = new();
    private MethodRunDraft? _previousMethodRun;
    private int _previousMethodItems = -1;

    private void TryWriteMethodRun(MethodRunDraft draft, MetadataBlock block,
        string storage, int offset, List<byte> bytes)
    {
        if (!draft.Valid || block.Pool.Id != draft.Pool)
            return;
        int mask = _metadataPresenceMasks.Count;
        if (MetadataUnsignedLength((ulong)block.Id) + MetadataUnsignedLength((ulong)mask) > 3)
            return;

        // One previous vector suffices for adjacent specializations. Equal
        // pointer IDs from another translation unit do not identify a target.
        int count = draft.Items.Length;
        if (_previousMethodRun is not { } previous || previous.Pool != draft.Pool
            || previous.Constants != draft.Constants || !previous.Items.AsSpan().SequenceEqual(draft.Items))
        {
            _previousMethodRun = draft;
            _previousMethodItems = -1;
            return;
        }
        // Include a conservative directory/descriptor allowance and charge the
        // complete vector to the first table that uses it.
        if (bytes.Count <= 128 + count * (_previousMethodItems < 0 ? 10 : 4))
            return;
        if (_previousMethodItems < 0)
        {
            if (_methodRunItems.Count > int.MaxValue - count)
                return;
            _previousMethodItems = _methodRunItems.Count;
            _methodRunItems.AddRange(previous.Items);
        }
        ulong marker = MethodRunTag | (uint)_methodRuns.Count;
        var run = new MethodRun(storage, offset, block.Id, _previousMethodItems, count,
            block.Pointers.Count, draft.Owner, draft.Constants);
        _methodRuns.Add(run);
        _metadataPresenceIds.Add(marker, mask);
        _metadataPresenceMasks.Add(marker);
        bytes.Clear();
        for (int i = 0; i < count; i++)
        {
            int start = bytes.Count;
            WriteMetadataUnsigned(bytes, (ulong)block.Id);
            bytes.Add(4);
            WriteMetadataUnsigned(bytes, (ulong)mask);
            if (bytes.Count == start + 3) bytes.Add(0);

            // Re-read the final bytes against the original validated vector.
            int p = start, end = bytes.Count;
            if (end != start + 4 || ReadMetadataUnsigned(bytes, ref p, end) != (ulong)run.Block
                || ReadMetadataUnsigned(bytes, ref p, end) != 4
                || ReadMetadataUnsigned(bytes, ref p, end) != (ulong)mask
                || (p < end && bytes[p] != 0)
                || _methodRunItems[run.First + start / 4] != draft.Items[i])
                throw new InvalidOperationException("Invalid closed method run.");
            draft.Offsets[i] = checked(run.Offset + start);
        }
    }

    private string EmitMethodRuns(StringBuilder sb)
    {
        _previousMethodRun = null;
        if (_methodRuns.Count == 0) return "nullptr";
        sb.AppendLine("static const Dn2CppMethodRunItem md_method_run_items[] = {");
        foreach (var item in _methodRunItems)
            sb.AppendLine($"    {{ {item.Parameters}, {item.Target}, {item.Arguments} }},");
        sb.AppendLine("};");
        sb.AppendLine("static const Dn2CppMethodRun md_method_runs[] = {");
        foreach (var run in _methodRuns)
        {
            var c = run.Constants;
            sb.AppendLine($"    {{ {run.Storage} + {run.Offset}, {run.Block}, {run.First}, {c.RootToken}, " +
                $"{run.Count}, {c.Shape}, {run.Owner}, {c.Result}, {c.Invoker}, {c.Formals}, " +
                $"{c.Signature}, {c.Attributes}, {c.Depth}, {run.Limit} }},");
        }
        sb.AppendLine("};");
        sb.AppendLine("static const Dn2CppMethodRunDirectory md_method_run_directory = " +
            $"{{ md_method_runs, {_methodRuns.Count}, md_method_run_items, {_methodRunItems.Count} }};");
        return "&md_method_run_directory";
    }
}
