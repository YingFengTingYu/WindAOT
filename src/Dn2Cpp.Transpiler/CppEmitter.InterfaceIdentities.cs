namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    private sealed partial class TypeMetadataEmitter
    {
        // Identical code and slot arrays can dispatch to different closed
        // methods. Intern the declaring owner and the full definition
        // separately, then compare the complete ordered slot sequence.
        private readonly record struct InterfaceDescription(int Token, string Name, bool Preservable);
        private readonly Dictionary<ClassInfo, int> _interfaceOwners = new();
        private readonly Dictionary<InterfaceDescription, int> _interfaceDescriptions = new();
        private readonly Dictionary<DiagnosticRow[], int> _interfaceSpans = new(new SpanComparer());

        private string RecordInterfaceTargets(ClassInfo cls, ClassInfo itf, MethodInfo?[] targets)
        {
            if (_e.HotUpdateBase)
            {
                // The patch loader can copy a complete inherited method table.
                string symbol = $"itfmethods_{cls.CppName}_{itf.CppName}";
                var initializers = targets.Select(impl => impl is null ? "{ nullptr, 0 }"
                    : $"{{ {_e.TypeInfoRef(impl.DeclaringClass, "interface selected method owner")}, {DelegateIdentityToken(impl)}, {{ }}, "
                        + $"{CppStringLiteral(impl.Name)}, {(_c.IsPreservableTemplateRow(impl) ? 1 : 0)} }}");
                _sb.AppendLine($"static const Dn2CppInterfaceMethodTarget {symbol}[] = {{ {string.Join(", ", initializers)} }};");
                return symbol;
            }

            var rows = new DiagnosticRow[targets.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                // Leave the physical slot in place for missing and ambiguous
                // methods. A nil metadata handle alone is not a missing slot.
                if (targets[i] is not { } impl) continue;
                var description = new InterfaceDescription(DelegateIdentityToken(impl), impl.Name,
                    _c.IsPreservableTemplateRow(impl));
                if (!_interfaceDescriptions.TryGetValue(description, out int method))
                    _interfaceDescriptions.Add(description, method = _interfaceDescriptions.Count);
                if (!_interfaceOwners.TryGetValue(impl.DeclaringClass, out int owner))
                    _interfaceOwners.Add(impl.DeclaringClass, owner = checked(_interfaceOwners.Count + 1));
                rows[i] = new(owner, method);
            }
            if (!_interfaceSpans.TryGetValue(rows, out int id))
                _interfaceSpans.Add(rows, id = checked(_interfaceSpans.Count + 1));
            return id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private void EmitInterfaceTargetImage()
        {
            if (_interfaceSpans.Count == 0) return;
            // The directory and its rows are ordinary typed C++ constants.
            // Only this image descriptor needs to be visible to startup.
            const string image = "dn2cpp_itf_method_image";
            _e._interfaceMethodImage = "&" + image;
            _o.Header.AppendLine($"extern const Dn2CppInterfaceMethodImage {image};");
            var sb = _o.BeginDataBlock();
            sb.AppendLine("extern const Dn2CppTypeInfo* const dn2cpp_itf_owners[] = {");
            sb.AppendLine("    nullptr,");
            foreach (var owner in _interfaceOwners.OrderBy(p => p.Value))
                sb.AppendLine($"    {_e.TypeInfoRef(owner.Key, "interface selected method owner")},");
            sb.AppendLine("};");
            sb.AppendLine("extern const Dn2CppInterfaceMethodDescription dn2cpp_itf_methods[] = {");
            foreach (var pair in _interfaceDescriptions.OrderBy(p => p.Value))
            {
                var d = pair.Key;
                sb.AppendLine($"    {{ {CppStringLiteral(d.Name)}, {d.Token}, {(d.Preservable ? 1 : 0)} }},");
            }
            if (_interfaceDescriptions.Count == 0) sb.AppendLine("    {},");
            sb.AppendLine("};");
            sb = _o.BeginDataBlock();
            var spans = _interfaceSpans.OrderBy(p => p.Value).Select(p => p.Key).ToArray();
            sb.AppendLine("extern const Dn2CppInterfaceMethodRow dn2cpp_itf_rows[] = {");
            foreach (var span in spans)
            {
                foreach (var row in span)
                    sb.Append($"{{{row.Owner},{row.Description}}},");
                sb.AppendLine();
            }
            sb.AppendLine("};");
            sb = _o.BeginDataBlock();
            int end = 0;
            sb.AppendLine("static const uint32_t dn2cpp_itf_bounds[] = {");
            sb.AppendLine("    0,");
            foreach (var span in spans)
            {
                end = checked(end + span.Length);
                sb.AppendLine($"    {end},");
            }
            sb.AppendLine("};");
            sb.AppendLine("extern const Dn2CppTypeInfo* const dn2cpp_itf_owners[];");
            sb.AppendLine("extern const Dn2CppInterfaceMethodDescription dn2cpp_itf_methods[];");
            sb.AppendLine("extern const Dn2CppInterfaceMethodRow dn2cpp_itf_rows[];");
            sb.AppendLine($"extern const Dn2CppInterfaceMethodImage {image} = {{");
            sb.AppendLine("    dn2cpp_itf_owners, dn2cpp_itf_methods, dn2cpp_itf_rows, dn2cpp_itf_bounds");
            sb.AppendLine("};");
        }
    }
}
