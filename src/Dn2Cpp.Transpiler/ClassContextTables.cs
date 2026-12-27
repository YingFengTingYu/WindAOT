namespace Dn2Cpp;

// Keep a separate contiguous slice for each real class. Class dictionaries
// contain addresses, including pointers to other dictionaries. Losing any
// slot, even an inactive one, would renumber the shared body's lookups.
internal sealed class ClassContextTables
{
    internal const string Prefix = "dn2cpp_class_contexts_";
    private const int MaxEntries = 1024;
    private readonly List<List<string>> _blocks = new();
    private readonly Dictionary<string, (int Block, int Start, int Count)> _slices = new(StringComparer.Ordinal);
    internal readonly List<(MethodInfo Method, MethodInfo Body)> Forwarders = new();

    internal static bool Candidate(ClassInfo type) => type.GenericArity > 0
        && type.CppName.Contains("_Ginst", StringComparison.Ordinal)
        && !Compilation.ContainsCanonPlaceholder(type) && !Compilation.ContainsGenericVar(type);

    // All slot counts are final before assigning offsets. Do not merge
    // identical slices: each closed class still owns its original base address.
    internal void Plan(Compilation compilation)
    {
        foreach (var (user, entries) in compilation.RgctxTables())
        {
            if (!Candidate(user) || entries.Count is 0 or > MaxEntries)
                continue;
            if (_blocks.Count == 0 || _blocks[^1].Count + entries.Count > MaxEntries)
                _blocks.Add(new List<string>());
            var block = _blocks[^1];
            _slices.Add("rgctx_" + user.CppName, (_blocks.Count - 1, block.Count, entries.Count));
            block.AddRange(entries);
        }
        if (_slices.Count != 0)
            foreach (var (method, _) in compilation.RgctxMethodTables())
                if (_slices.ContainsKey("rgctx_" + method.CppName))
                    throw new InvalidOperationException("Class and method share a dictionary symbol: " + method.CppName);
    }

    internal bool Contains(string name) => _slices.ContainsKey(name);

    // Only already-resolved symbols are replaced, never arbitrary C++ text.
    internal string Address(string expr) => expr.StartsWith("rgctx_", StringComparison.Ordinal)
        && _slices.TryGetValue(expr, out var row)
            ? $"&{Prefix}{row.Block}[{row.Start}]" : expr;

    internal void Emit(CppOutput output, ClosureReport? report)
    {
        if (_blocks.Count == 0)
            return;
        for (int i = 0; i < _blocks.Count; ++i)
        {
            var entries = _blocks[i];
            string array = $"{Prefix}{i}[{entries.Count}]";
            output.Header.AppendLine($"extern const void* const {array};");
            var text = output.BeginDataBlock();
            text.AppendLine($"const void* const {array} = {{");
            foreach (string entry in entries)
                text.Append("    (const void*)(").Append(Address(entry)).AppendLine("),");
            text.AppendLine("};");
        }
        report?.ContextLayout(_slices);
    }
}
