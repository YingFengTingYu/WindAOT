using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    // A raw byte view must never expose GC references or interior pointers.
    private bool PlainData(TypeReference item)
    {
        var kind = c.Category(item);
        if (kind != Kind.Value) return IsNumber(kind);
        var layout = c.Describe(item);
        return layout.References.Count == 0 && layout.Interior.Count == 0;
    }

    private bool MemoryMarshalCall(string name, Binding binding, TypeReference result, TypeReference[] p, Value[] a)
    {
        if (p.Length == 0 || !Meta.Span(p[0]) || binding.MethodArgs.Length == 0) return false;
        var item = binding.MethodArgs[0];
        if (!PlainData(item)) throw new Diagnostic($"Cannot expose managed references in '{item}' as raw bytes.");
        string span = $"addr({a[0].Name})";
        if (name is "AsBytes" or "Cast" && p.Length == 1 && Meta.Span(result))
        {
            var output = ((GenericInstanceType)result).GenericArguments[0];
            if (!PlainData(output)) throw new Diagnostic($"Cannot cast raw bytes to managed references in '{output}'.");
            // Count in 64 bits even on a 32-bit target. Cast drops incomplete trailing elements.
            var count = Temp(Core.UInt64, $"uint64_t(span_length({span})) * {c.SizeOf(item)}u / {c.SizeOf(output)}u");
            Guard($"{count.Name} > INT32_MAX", "OverflowException");
            var dest = Temp(result);
            Line($"init_span(addr({dest.Name}), span_ptr({span}), uint32_t({count.Name}));");
            stack.Add(dest);
            return true;
        }
        if (name == "Read" && p.Length == 1)
        {
            Guard($"span_length({span}) < {c.SizeOf(item)}u", "ArgumentOutOfRangeException");
            Read(item, $"span_ptr({span})");
            return true;
        }
        if (p.Length != 2 || !p[1].IsByReference) return false;
        switch (name)
        {
            case "Write":
                Guard($"span_length({span}) < {c.SizeOf(item)}u", "ArgumentOutOfRangeException");
                Line($"std::memmove(span_ptr({span}), {Pointer(a[1])}, {c.SizeOf(item)}u);");
                return true;
            case "TryRead":
            case "TryWrite":
                TryTransfer(item, a[0], a[1], name == "TryRead", null);
                return true;
            default:
                return false;
        }
    }

    // On failure TryRead clears the out parameter. TryWrite leaves the destination untouched.
    private void TryTransfer(TypeReference item, Value buffer, Value data, bool read, string? little)
    {
        string span = $"addr({buffer.Name})";
        string storage = c.Storage(item);
        var ok = Temp(Core.Boolean, $"span_length({span}) >= {c.SizeOf(item)}u");
        if (read)
        {
            string value = little == null ? $"load<{storage}>(span_ptr({span}))"
                : $"read_ordered<{storage}>(span_ptr({span}), {little})";
            Line($"store<{storage}>({Pointer(data)}, {ok.Name} ? {value} : {storage}{{}});");
        }
        else if (data.Type.IsByReference)
            Line($"if ({ok.Name}) std::memmove(span_ptr({span}), {Pointer(data)}, {c.SizeOf(item)}u);");
        else if (little == null)
            Line($"if ({ok.Name}) store<{storage}>(span_ptr({span}), {As(data, item)});");
        else
            Line($"if ({ok.Name}) write_ordered<{storage}>(span_ptr({span}), {As(data, item)}, {little});");
        stack.Add(ok);
    }
}
