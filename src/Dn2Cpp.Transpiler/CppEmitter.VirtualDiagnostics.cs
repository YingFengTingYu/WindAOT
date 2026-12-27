using System.Text;

namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    private sealed partial class TypeMetadataEmitter
    {
        // Reflection needs these fields only to explain why invoking a
        // stripped override failed. A table address must resolve to exactly
        // one range. Intern the complete diagnostic sequence before deciding
        // whether two tables may share storage.
        private readonly record struct Description(int Slot, string Name, bool Preservable);
        private readonly record struct DiagnosticRow(int Owner, int Description);
        private readonly Dictionary<ClassInfo, int> _virtualOwners = new();
        private readonly Dictionary<Description, int> _virtualDescriptions = new();
        private readonly Dictionary<DiagnosticRow[], int> _virtualSpans = new(new SpanComparer());
        private readonly List<string> _virtualRanges = new();
        private int _virtualRowCount;

        private sealed class SpanComparer : IEqualityComparer<DiagnosticRow[]>
        {
            public bool Equals(DiagnosticRow[]? x, DiagnosticRow[]? y) =>
                ReferenceEquals(x, y) || x != null && y != null && x.AsSpan().SequenceEqual(y);

            public int GetHashCode(DiagnosticRow[] rows)
            {
                var hash = new HashCode();
                foreach (var row in rows) hash.Add(row);
                return hash.ToHashCode();
            }
        }

        private int InternVirtualMethodTargets(List<(int Slot, MethodInfo Method)> targets)
        {
            if (targets.Count == 0) return -1;

            static int Index<T>(Dictionary<T, int> pool, T item) where T : notnull
            {
                if (pool.TryGetValue(item, out int id)) return id;
                pool.Add(item, id = pool.Count);
                return id;
            }

            var rows = new DiagnosticRow[targets.Count];
            for (int i = 0; i < targets.Count; i++)
            {
                var (slot, method) = targets[i];
                var description = new Description(slot, method.Name, _c.IsPreservableTemplateRow(method));
                rows[i] = new(Index(_virtualOwners, method.DeclaringClass), Index(_virtualDescriptions, description));
            }
            if (!_virtualSpans.TryGetValue(rows, out int first))
            {
                first = _virtualRowCount;
                _virtualRowCount = checked(first + rows.Length);
                _virtualSpans.Add(rows, first);
            }
            return first;
        }

        private void RecordVirtualMethodTargets(ClassInfo cls, string table, int first, int count)
        {
            string symbol = _e.HotUpdateBase ? $"virtualmethods_{cls.CppName}" : _e.StorageLabel("virtualmethods_");
            _sb.AppendLine($"extern const Dn2CppVirtualMethodRange {symbol} = {{ {table}, {first}, {count} }};");
            _virtualRanges.Add(symbol);
        }

        private (string Type, string Initializer) EmitMethodIndexRows(StringBuilder sb,
            string name, string wideType, IEnumerable<DiagnosticRow[]> spans, int maxOwner, int maxMethod)
        {
            // Owners are zero-based for class slots and one-based for interfaces.
            // The range bounds count rows and remain 32-bit in both cases.
            bool pack = _c.CompressMetadata && !_e.HotUpdateBase
                && maxOwner <= ushort.MaxValue && maxMethod <= ushort.MaxValue;
            string type = pack ? "uint32_t" : wideType;
            sb.AppendLine($"extern const {type} {name}[] = {{");
            bool any = false;
            foreach (var span in spans)
            {
                foreach (var row in span)
                {
                    any = true;
                    if (pack)
                    {
                        uint word = checked((ushort)row.Owner) | (uint)checked((ushort)row.Description) << 16;
                        sb.Append(word).Append("u,");
                    }
                    else
                        sb.Append('{').Append(row.Owner).Append(',').Append(row.Description).Append("},");
                }
                sb.AppendLine();
            }
            if (!any) sb.AppendLine(pack ? "    0u," : "    {},");
            sb.AppendLine("};");
            return (type, pack ? $"{{ {name}, nullptr }}" : $"{{ nullptr, {name} }}");
        }

        private void EmitVirtualMethodTargets()
        {
            // Use typed elements on the target. There are no packed pointers,
            // byte-order conversions or relative-address range assumptions.
            var sb = _o.BeginDataBlock();
            sb.AppendLine("extern const Dn2CppTypeInfo* const dn2cpp_virtual_method_owners[] = {");
            foreach (var owner in _virtualOwners.OrderBy(p => p.Value))
                sb.AppendLine($"    {_e.TypeInfoRef(owner.Key, "virtual selected method owner")},");
            if (_virtualOwners.Count == 0) sb.AppendLine("    nullptr,");
            sb.AppendLine("};");
            sb.AppendLine("extern const Dn2CppVirtualMethodDescription dn2cpp_virtual_method_descriptions[] = {");
            foreach (var entry in _virtualDescriptions.OrderBy(p => p.Value))
            {
                var d = entry.Key;
                sb.AppendLine($"    {{ {CppStringLiteral(d.Name)}, {d.Slot}, {(d.Preservable ? 1 : 0)} }},");
            }
            if (_virtualDescriptions.Count == 0) sb.AppendLine("    {},");
            sb.AppendLine("};");

            sb = _o.BeginDataBlock();
            var rows = EmitMethodIndexRows(sb, "dn2cpp_virtual_method_rows", "Dn2CppVirtualMethodRow",
                _virtualSpans.OrderBy(p => p.Value).Select(p => p.Key),
                _virtualOwners.Count - 1, _virtualDescriptions.Count - 1);
            sb.AppendLine($"extern const Dn2CppMethodIndexRows<Dn2CppVirtualMethodRow> dn2cpp_virtual_method_index = {rows.Initializer};");

            sb = _o.BeginDataBlock();
            foreach (string symbol in _virtualRanges)
                sb.AppendLine($"extern const Dn2CppVirtualMethodRange {symbol};");
            sb.AppendLine("extern const Dn2CppVirtualMethodRange* const dn2cpp_virtual_method_ranges[] = {");
            foreach (string symbol in _virtualRanges)
                sb.AppendLine($"    &{symbol},");
            if (_virtualRanges.Count == 0) sb.AppendLine("    nullptr,");
            sb.AppendLine("};");
            sb.AppendLine($"extern const int32_t dn2cpp_virtual_method_range_count = {_virtualRanges.Count};");
        }
    }
}
