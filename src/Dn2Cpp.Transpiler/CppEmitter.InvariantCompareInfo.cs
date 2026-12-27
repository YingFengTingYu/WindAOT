namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    private void EmitInvariantCompareInfoFactories(CppOutput o)
    {
        foreach (var cls in _c.InvariantCompareInfoTypes)
        {
            if (!CoreIntrinsics.TryGetInvariantCompareInfoFields(cls, out var name, out var sortName)
                || !_emit.Contains(cls))
                throw new InvalidOperationException("Invariant CompareInfo requires its exact emitted string fields");
            string type = cls.CppStructName;
            string factory = CoreIntrinsics.InvariantCompareInfoFactoryName(cls);
            o.Header.AppendLine($"{type}* {factory}(const Dn2CppNumberFormatInfo* culture);");
            o.Data.AppendLine($"{type}* {factory}(const Dn2CppNumberFormatInfo* culture)");
            o.Data.AppendLine("{");
            o.Data.AppendLine("    auto** root = dn2cpp_culture_compare_slot(culture);");
            o.Data.AppendLine("    auto* previous = dn2cpp_interlocked_cmpxchg_ref(root, nullptr, nullptr);");
            o.Data.AppendLine($"    if (previous != nullptr) return static_cast<{type}*>(previous);");
            o.Data.AppendLine("    const auto* source = dn2cpp_culture_compare_source(culture);");
            o.Data.AppendLine($"    auto* value = static_cast<{type}*>(dn2cpp_alloc(sizeof({type})));");
            o.Data.AppendLine($"    value->type = {TypeInfoRef(cls, "invariant CompareInfo factory")};");
            o.Data.AppendLine($"    dn2cpp_gc_store_ref(&value->{name.CppName}, dn2cpp_culture_tostring(source));");
            o.Data.AppendLine($"    dn2cpp_gc_store_ref(&value->{sortName.CppName}, dn2cpp_culture_sort_name(source));");
            o.Data.AppendLine("    previous = dn2cpp_interlocked_cmpxchg_ref(root, value, nullptr);");
            o.Data.AppendLine($"    return previous == nullptr ? value : static_cast<{type}*>(previous);");
            o.Data.AppendLine("}");
            o.Data.AppendLine();
        }
    }
}
