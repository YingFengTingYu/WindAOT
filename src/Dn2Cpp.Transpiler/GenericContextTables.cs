namespace Dn2Cpp;

// Keep a separate contiguous slice for each real class or method. Dictionaries
// contain addresses, including pointers to other dictionaries. Losing any
// slot, even an inactive one, would renumber the shared body's lookups.
internal sealed class GenericContextTables
{
    private const string ClassPrefix = "dn2cpp_class_contexts_";
    private const string MethodPrefix = "dn2cpp_method_contexts_";
    private const int MaxEntries = 1024;
    private readonly List<List<string>> _blocks = new();
    private readonly Dictionary<string, (int Block, int Start, int Count)> _slices = new(StringComparer.Ordinal);
    internal readonly List<(MethodInfo Method, MethodInfo Body)> Forwarders = new();
    private int _classBlocks;

    internal static bool IsReservedName(string name) =>
        name.StartsWith(ClassPrefix, StringComparison.Ordinal) || name.StartsWith(MethodPrefix, StringComparison.Ordinal);

    private string BlockName(int block) =>
        block < _classBlocks ? ClassPrefix + block : MethodPrefix + (block - _classBlocks);

    // All slot counts are final before assigning offsets. Do not merge
    // identical slices: each closed instance still owns its original base address.
    internal void Plan(Compilation compilation)
    {
        // Slots can forward to either dimension, including a later block.
        // Assign all addresses before rendering the first initializer.
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Place(string name, IReadOnlyList<string> entries, int firstBlock)
        {
            if (!names.Add(name))
                throw new InvalidOperationException("Duplicate generic dictionary symbol: " + name);
            if (entries.Count is 0 or > MaxEntries)
                return;
            if (_blocks.Count == firstBlock || _blocks[^1].Count + entries.Count > MaxEntries)
                _blocks.Add(new List<string>());
            var block = _blocks[^1];
            _slices.Add(name, (_blocks.Count - 1, block.Count, entries.Count));
            block.AddRange(entries);
        }
        foreach (var (user, entries) in compilation.RgctxTables())
            Place("rgctx_" + user.CppName, entries, 0);
        _classBlocks = _blocks.Count;
        foreach (var (user, entries) in compilation.RgctxMethodTables())
            Place("rgctx_" + user.CppName, entries, _classBlocks);
    }

    internal bool Contains(string name) => _slices.ContainsKey(name);

    // Only already-resolved symbols are replaced, never arbitrary C++ text.
    internal string Address(string expr) => expr.StartsWith("rgctx_", StringComparison.Ordinal)
        && _slices.TryGetValue(expr, out var row)
            ? $"&{BlockName(row.Block)}[{row.Start}]" : expr;

    internal void Emit(CppOutput output, ClosureReport? report)
    {
        if (_blocks.Count == 0)
            return;
        for (int i = 0; i < _blocks.Count; ++i)
        {
            var entries = _blocks[i];
            string array = $"{BlockName(i)}[{entries.Count}]";
            output.Header.AppendLine($"extern const void* const {array};");
            var text = output.BeginDataBlock();
            text.AppendLine($"const void* const {array} = {{");
            foreach (string entry in entries)
                text.Append("    (const void*)(").Append(Address(entry)).AppendLine("),");
            text.AppendLine("};");
        }
        report?.ContextLayout(_slices, BlockName);
    }
}
