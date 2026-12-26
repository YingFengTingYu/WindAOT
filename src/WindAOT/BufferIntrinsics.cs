using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool BufferIntrinsic(string name, Binding binding, TypeReference result, TypeReference[] p,
        Value[] a, Value? receiver, bool create)
    {
        var owner = binding.Owner;
        string X(int i = 0) => a[i].Name;
        string self = receiver?.Name ?? "";
        if (owner.FullName == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "CreateSpan" &&
            a.Length == 1 && a[0].Data is { } source)
        {
            var element = binding.MethodArgs[0];
            if (!IsNumber(c.Category(element)) || element.IsPointer)
                throw new Diagnostic("Static spans require primitive elements.");
            int dataWidth = c.SizeOf(element);
            string blob = c.Rva(source, dataWidth);
            var value = Temp(result);
            Line($"init_span(addr({value.Name}), {blob}, uint32_t(sizeof({blob}) / {dataWidth}u));");
            stack.Add(value);
            return true;
        }
        if (owner.FullName == "System.Buffers.Binary.BinaryPrimitives")
            return BinaryPrimitives(name, result, p, a);
        if (owner.FullName == "System.BitConverter") return BitConverterCall(name, result, p, a);

        if (owner.FullName == "System.Runtime.InteropServices.MemoryMarshal" && name == "GetReference"
            && p.Length == 1 && Meta.Span(p[0]))
        {
            Push(result, $"span_ptr(addr({X()}))");
            return true;
        }
        if (owner.FullName == "System.Runtime.InteropServices.MemoryMarshal" && name == "GetArrayDataReference"
            && p.Length == 1 && p[0].IsArray)
        {
            NotNull(a[0]);
            Push(result, $"data({X()})");
            return true;
        }
        if (owner.FullName == "System.Runtime.InteropServices.MemoryMarshal" &&
            name is "CreateSpan" or "CreateReadOnlySpan" && p.Length == 2 && p[0].IsByReference)
        {
            var dest = Temp(result);
            Line($"init_span(addr({dest.Name}), {Pointer(a[0])}, {X(1)});");
            stack.Add(dest);
            return true;
        }
        if (owner.FullName == "System.Runtime.InteropServices.MemoryMarshal")
            return MemoryMarshalCall(name, binding, result, p, a);
        if (owner.FullName == "System.Runtime.CompilerServices.Unsafe" && p.Length == 3 &&
            name is "InitBlock" or "InitBlockUnaligned" or "CopyBlock" or "CopyBlockUnaligned")
        {
            Line(name.StartsWith("Init", StringComparison.Ordinal)
                ? $"if ({X(2)}) std::memset({Pointer(a[0])}, {X(1)} & 255u, {X(2)});"
                : $"if ({X(2)}) std::memmove({Pointer(a[0])}, {Pointer(a[1])}, {X(2)});");
            return true;
        }
        if (owner.FullName == "System.Runtime.CompilerServices.Unsafe" && binding.MethodArgs.Length > 0)
        {
            var element = binding.MethodArgs[0];
            if (name == "ByteOffset")
            {
                Push(result, $"reinterpret_cast<uintptr_t>({Pointer(a[1])}) - reinterpret_cast<uintptr_t>({Pointer(a[0])})");
                return true;
            }
            if (name == "AsPointer") { Push(result, $"reinterpret_cast<uintptr_t>({Pointer(a[0])})"); return true; }
            if (name == "AsRef") { Push(result, Pointer(a[0])); return true; }
            if (name == "NullRef") { Push(result, "nullptr"); return true; }
            if (name == "IsNullRef") { Push(result, $"!{Pointer(a[0])}"); return true; }
            if (name == "AreSame") { Push(result, $"{Pointer(a[0])} == {Pointer(a[1])}"); return true; }
            if (name == "SkipInit") return true;
            if (name == "Add" && p.Length == 2 && p[0].IsByReference)
            {
                string index = Signed(p[1]) ? $"signed_bits({X(1)})" : X(1);
                Push(result, $"reinterpret_cast<byte*>(reinterpret_cast<uintptr_t>({X()}) + uintptr_t({index}) * {c.SizeOf(element)}u)");
                return true;
            }
            if (name == "As" && p.Length == 1 && p[0].IsByReference && result.IsByReference)
            {
                Push(result, X());
                return true;
            }
            if (name == "ReadUnaligned" && p.Length == 1 && PlainData(element))
            {
                Read(element, Pointer(a[0]));
                return true;
            }
            if (name == "WriteUnaligned" && p.Length == 2 && PlainData(element))
            {
                Write(element, Pointer(a[0]), a[1]);
                return true;
            }
        }

        bool asSpan = owner.FullName == "System.MemoryExtensions" && name == "AsSpan" && Meta.Span(result);
        bool asStringSpan = owner.FullName == "System.String" && name == "op_Implicit" && Meta.Span(result);
        if (!Meta.Span(owner) && !asSpan && !asStringSpan) return false;
        if (name is "op_Equality" or "op_Inequality" && p.Length == 2)
        {
            string eq = $"(span_ptr(addr({X()})) == span_ptr(addr({X(1)})) && span_length(addr({X()})) == span_length(addr({X(1)})))";
            Push(result, name == "op_Equality" ? eq : "!" + eq);
            return true;
        }
        var spanType = asSpan || asStringSpan ? result : owner;
        var item = ((GenericInstanceType)spanType).GenericArguments[0];
        int widthBytes = c.SizeOf(item);
        string width = widthBytes + "u";
        if (asSpan && p.Skip(1).Any(arg => arg.MetadataType != MetadataType.Int32)) return false;
        if (name == ".ctor" || name == "op_Implicit" || asSpan)
        {
            string dest = self;
            if (name != ".ctor" || create)
            {
                var target = Temp(name == ".ctor" ? owner : result);
                stack.Add(target);
                dest = $"addr({target.Name})";
            }
            if (p.Length == 1 && Meta.Span(p[0]))
            {
                Line($"init_span({dest}, span_ptr(addr({X()})), span_length(addr({X()})));");
                return true;
            }
            if (p.Length is 1 or 2 && p[0].IsByReference)
            {
                Line($"init_span({dest}, {Pointer(a[0])}, {(p.Length == 1 ? "1u" : X(1))});");
                return true;
            }
            if (p.Length == 2 && p[0].IsPointer)
            {
                if (!PlainData(item))
                    throw new Diagnostic("A span over unmanaged memory must not contain managed references.");
                Guard($"signed_bits({X(1)}) < 0", "ArgumentOutOfRangeException");
                Line($"init_span({dest}, {Pointer(a[0])}, {X(1)});");
                return true;
            }
            if (p.Length is >= 1 and <= 3 && (p[0].IsArray || p[0].FullName == "System.String") &&
                p.Skip(1).All(t => t.MetadataType == MetadataType.Int32))
            {
                if (p[0].IsArray && spanType.Name == "Span`1" && c.Category(item) == Kind.Reference)
                    Guard($"{X()} && {X()}->type != {c.Describe(new ArrayType(item)).Name}", "ArrayTypeMismatchException");
                string n = $"({X()} ? {X()}->length : 0u)";
                string start = p.Length >= 2 ? X(1) : "0u";
                string count = p.Length == 3 ? X(2) : n + " - " + start;
                Line($"slice({dest}, {X()} ? data({X()}) : nullptr, {n}, {start}, {count}, {width});");
                Check();
                return true;
            }
            return false;
        }
        if (name == "get_Empty") { Push(result, "{}"); return true; }
        if (receiver == null) return false;
        string len = $"span_length({self})";
        string ptr = $"span_ptr({self})";
        switch (name)
        {
            case "get_Length": Push(result, len); return true;
            case "get_IsEmpty": Push(result, len + " == 0"); return true;
            case "get_Item" when p.Length == 1 && p[0].MetadataType == MetadataType.Int32:
                Guard($"{X()} >= {len}", "IndexOutOfRangeException");
                Push(result, $"{ptr} + size_t({X()}) * {width}");
                return true;
            case "GetPinnableReference":
                Push(result, $"{len} ? {ptr} : nullptr");
                return true;
            case "Slice":
                var slice = Temp(result);
                string count = p.Length == 2 ? X(1) : len + " - " + X();
                Line($"slice(addr({slice.Name}), {ptr}, {len}, {X()}, {count}, {width});");
                Check();
                stack.Add(slice);
                return true;
            case "Fill":
                Line($"fill_span<{c.Storage(item)}>({self}, {As(a[0], item)});");
                return true;
            case "Clear":
                Line($"if ({len}) std::memset({ptr}, 0, size_t({len}) * {width});");
                return true;
            case "ToArray":
                var copy = Temp(result, $"new_array({c.Describe(result).Name}, {len}, {width})");
                Check();
                Line($"if ({len}) std::memcpy(data({copy.Name}), {ptr}, size_t({len}) * {width});");
                stack.Add(copy);
                return true;
            case "CopyTo":
            case "TryCopyTo":
                string enough = $"{len} <= span_length(addr({X()}))";
                if (name == "CopyTo") Guard($"!({enough})", "ArgumentException");
                else Push(result, enough);
                Line($"if ({len} && {enough}) std::memmove(span_ptr(addr({X()})), {ptr}, size_t({len}) * {width});");
                return true;
        }
        return false;
    }

    private bool BinaryPrimitives(string name, TypeReference result, TypeReference[] p, Value[] a)
    {
        bool Number(TypeReference t) => IsNumber(c.Category(t)) || t.FullName is "System.Int128" or "System.UInt128";

        if (name == "ReverseEndianness" && p.Length == 1 && Number(result))
        {
            Push(result, c.ReadValue(result, $"reverse_bytes({As(a[0], result)})"));
            return true;
        }
        if (p.Length == 0 || !Meta.Span(p[0])) return false;
        if (name == "ReverseEndianness" && p.Length == 2 && Meta.Span(p[1]))
        {
            var element = ((GenericInstanceType)p[0]).GenericArguments[0];
            if (!Number(element) || element.Key() != ((GenericInstanceType)p[1]).GenericArguments[0].Key()) return false;
            int width = c.SizeOf(element);
            string src = $"addr({a[0].Name})", dst = $"addr({a[1].Name})";
            Guard($"span_length({dst}) < span_length({src})", "ArgumentException");
            // Copy before reversing to handle either overlap direction and unaligned spans.
            Line($"if (span_length({src})) std::memmove(span_ptr({dst}), span_ptr({src}), size_t(span_length({src})) * {width}u);");
            Line($"for (size_t i = 0; i < span_length({src}); ++i) reverse_span(span_ptr({dst}) + i * {width}u, {width}u, 1u);");
            return true;
        }
        bool little = name.EndsWith("LittleEndian", StringComparison.Ordinal);
        if (!little && !name.EndsWith("BigEndian", StringComparison.Ordinal)) return false;
        string order = little ? "true" : "false";
        if (name.StartsWith("TryRead", StringComparison.Ordinal) && p.Length == 2 &&
            p[1] is ByReferenceType byRef && Number(byRef.ElementType))
        {
            TryTransfer(byRef.ElementType, a[0], a[1], true, order);
            return true;
        }
        if (name.StartsWith("TryWrite", StringComparison.Ordinal) && p.Length == 2 && Number(p[1]))
        {
            TryTransfer(p[1], a[0], a[1], false, order);
            return true;
        }
        string span = $"addr({a[0].Name})";
        if (name.StartsWith("Read", StringComparison.Ordinal) && p.Length == 1 && Number(result))
        {
            Guard($"span_length({span}) < {c.SizeOf(result)}u", "ArgumentOutOfRangeException");
            Push(result, c.ReadValue(result, $"read_ordered<{c.Storage(result)}>(span_ptr({span}), {order})"));
            return true;
        }
        if (name.StartsWith("Write", StringComparison.Ordinal) && p.Length == 2 && Number(p[1]))
        {
            Guard($"span_length({span}) < {c.SizeOf(p[1])}u", "ArgumentOutOfRangeException");
            Line($"write_ordered<{c.Storage(p[1])}>(span_ptr({span}), {As(a[1], p[1])}, {order});");
            return true;
        }
        return false;
    }

    private bool BitConverterCall(string name, TypeReference result, TypeReference[] p, Value[] a)
    {
        if (p.Length == 1 && name is "HalfToInt16Bits" or "HalfToUInt16Bits")
        {
            Read(result, $"addr({a[0].Name})");
            return true;
        }
        if (p.Length == 1 && name is "UInt16BitsToHalf" or "Int16BitsToHalf")
        {
            var value = Temp(result);
            Line($"store<uint16_t>(addr({value.Name}), uint16_t({a[0].Name}));");
            stack.Add(value);
            return true;
        }
        if (p.Length == 1 && name is "SingleToInt32Bits" or "SingleToUInt32Bits" or "Int32BitsToSingle" or
            "UInt32BitsToSingle" or "DoubleToInt64Bits" or "DoubleToUInt64Bits" or "Int64BitsToDouble" or "UInt64BitsToDouble")
        {
            Push(result, $"load<{c.Cpp(result)}>(&{a[0].Name})");
            return true;
        }
        if (name == "TryWriteBytes" && p.Length == 2 && Meta.Span(p[0]) && IsNumber(c.Category(p[1])))
        {
            TryTransfer(p[1], a[0], a[1], false, null);
            return true;
        }
        if (name == "GetBytes" && p.Length == 1 && IsNumber(c.Category(p[0])))
        {
            var copy = Temp(result, $"new_array({c.Describe(result).Name}, {c.SizeOf(p[0])}u, 1u)");
            Check();
            Write(p[0], $"data({copy.Name})", a[0]);
            stack.Add(copy);
            return true;
        }
        if (name.StartsWith("To", StringComparison.Ordinal) && IsNumber(c.Category(result)))
        {
            string? address = null;
            if (p.Length == 2 && p[0].IsArray)
            {
                NotNull(a[0]);
                Guard($"{a[1].Name} >= {a[0].Name}->length", "ArgumentOutOfRangeException");
                Guard($"{a[0].Name}->length - {a[1].Name} < {c.SizeOf(result)}u", "ArgumentException");
                address = $"data({a[0].Name}) + {a[1].Name}";
            }
            if (p.Length == 1 && Meta.Span(p[0]))
            {
                Guard($"span_length(addr({a[0].Name})) < {c.SizeOf(result)}u", "ArgumentOutOfRangeException");
                address = $"span_ptr(addr({a[0].Name}))";
            }
            if (address == null) return false;
            if (result.MetadataType == MetadataType.Boolean) Push(result, $"load<uint8_t>({address}) != 0");
            else Read(result, address);
            return true;
        }
        return false;
    }
}
