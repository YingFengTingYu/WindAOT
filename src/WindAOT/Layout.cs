using Mono.Cecil;

namespace WindAOT;

internal sealed class Layout(TypeReference type, int id)
{
    internal TypeReference Type { get; } = type;
    internal int Id { get; } = id;
    internal int Size { get; set; }
    internal int Alignment { get; set; } = 1;
    internal List<int> References { get; } = [];
    internal List<int> Interior { get; } = [];
    internal Dictionary<string, (int Offset, TypeReference Type)> Fields { get; } = [];
    internal bool Ready { get; set; }
    internal string Name => $"T{Id}_{Meta.SymbolPart(Type.Name)}";
    internal string ValueName => $"V{Id}_{Meta.SymbolPart(Type.Name)}";
}

internal sealed partial class Compiler
{
    private readonly Dictionary<string, Layout> layouts = [];
    private readonly Dictionary<string, Kind> kinds = [];
    private readonly Dictionary<string, TypeReference> underlying = [];
    private readonly Dictionary<string, TypeReference> bcl = [];

    internal TypeReference SystemType(string name)
    {
        if (bcl.TryGetValue(name, out var known)) return known;
        if (Core.Object.Definition().Module.GetType(name) is { } builtin) return bcl[name] = builtin;
        int i = name.LastIndexOf('.');
        return bcl[name] = new TypeReference(name[..i], name[(i + 1)..], Module, Core.Object.Scope);
    }

    internal TypeReference Underlying(TypeReference type)
    {
        if (type.MetadataType != MetadataType.ValueType || type.IsGenericInstance) return type;
        string key = type.Key();
        if (underlying.TryGetValue(key, out var result)) return result;
        var definition = type.Definition();
        return underlying[key] = definition.IsEnum
            ? definition.Fields.Single(f => f.Name == "value__").FieldType : type;
    }

    internal Kind Category(TypeReference type)
    {
        var t = Underlying(type);
        return t.MetadataType switch
        {
            MetadataType.Void => Kind.Void,
            MetadataType.SByte or MetadataType.Byte or MetadataType.Int16 or MetadataType.UInt16 or
                MetadataType.Char or MetadataType.Boolean or MetadataType.Int32 or MetadataType.UInt32 => Kind.I4,
            MetadataType.Int64 or MetadataType.UInt64 => Kind.I8,
            MetadataType.IntPtr or MetadataType.UIntPtr or MetadataType.Pointer => Kind.Native,
            MetadataType.Single => Kind.F4,
            MetadataType.Double => Kind.F8,
            MetadataType.ByReference => Kind.Address,
            MetadataType.Array or MetadataType.Object or MetadataType.String => Kind.Reference,
            MetadataType.Class or MetadataType.GenericInstance or MetadataType.ValueType => ClassKind(t),
            _ => throw new Diagnostic($"Unsupported target type '{t.FullName}'.")
        };
    }

    private Kind ClassKind(TypeReference type)
    {
        string key = type.Key();
        if (kinds.TryGetValue(key, out var value)) return value;
        return kinds[key] = type.IsValueType || type.Definition().IsValueType ? Kind.Value : Kind.Reference;
    }

    // CIL stack integers use unsigned bit patterns. Signed operations explicitly reinterpret the bits.
    internal string Cpp(TypeReference t) => Category(t) switch
    {
        Kind.Void => "void",
        Kind.I4 => "uint32_t",
        Kind.I8 => "uint64_t",
        Kind.Native => "uintptr_t",
        Kind.F4 => "float",
        Kind.F8 => "double",
        Kind.Address => "byte*",
        Kind.Reference => "Ref",
        Kind.Value => Describe(t).ValueName,
        _ => throw new Diagnostic($"Missing C++ representation for {t.FullName}.")
    };

    internal string Storage(TypeReference t) => Underlying(t).MetadataType switch
    {
        MetadataType.Byte or MetadataType.SByte or MetadataType.Boolean => "uint8_t",
        MetadataType.Char or MetadataType.UInt16 or MetadataType.Int16 => "uint16_t",
        _ => Cpp(t)
    };

    internal string ReadValue(TypeReference t, string expr) => Underlying(t).MetadataType switch
    {
        MetadataType.SByte => $"uint32_t(signed_bits(uint8_t({expr})))",
        MetadataType.Int16 => $"uint32_t(signed_bits(uint16_t({expr})))",
        MetadataType.Byte or MetadataType.Boolean => $"uint32_t(uint8_t({expr}))",
        MetadataType.Char or MetadataType.UInt16 => $"uint32_t(uint16_t({expr}))",
        _ => expr
    };

    internal int SizeOf(TypeReference t) => Underlying(t).MetadataType switch
    {
        MetadataType.SByte or MetadataType.Byte or MetadataType.Boolean => 1,
        MetadataType.Int16 or MetadataType.UInt16 or MetadataType.Char => 2,
        MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Single => 4,
        MetadataType.Int64 or MetadataType.UInt64 or MetadataType.Double => 8,
        _ => Category(t) == Kind.Value ? Describe(t).Size : Target.PointerSize
    };

    private int AlignmentOf(TypeReference t)
    {
        if (Category(t) == Kind.Value) return Describe(t).Alignment;
        int size = SizeOf(t);
        return size == 8 ? Target.WideAlignment : size;
    }

    internal TypeReference? Base(TypeReference type)
    {
        if (type.IsArray) return SystemType("System.Array");
        var parent = type.Definition().BaseType;
        return parent == null ? null : new Binding(type).Bind(parent);
    }

    internal bool IsException(TypeReference t)
    {
        if (Category(t) != Kind.Reference || t.IsArray) return false;
        for (TypeReference? b = t; b != null; b = Base(b))
            if (b.FullName == "System.Exception") return true;
        return false;
    }

    internal Layout Describe(TypeReference t)
    {
        t = Replacement(t) ?? t;
        string key = t.Key();
        if (layouts.TryGetValue(key, out var existing))
        {
            if (!existing.Ready) throw new Diagnostic($"Recursive value layout '{key}'.");
            return existing;
        }
        if (layouts.Count > 16384 || key.Length > 8192)
            throw new Diagnostic("Type specialization limit exceeded.");
        Layout layout = new(t, layouts.Count + 1);
        layouts.Add(key, layout);
        Kind kind = Category(t);
        if (kind is Kind.Address or Kind.Void || t.IsPointer)
            throw new Diagnostic($"Cannot create a runtime type descriptor for {t.FullName}.");

        if (kind != Kind.Value && kind != Kind.Reference)
        {
            layout.Size = SizeOf(t);
            layout.Alignment = AlignmentOf(t);
        }
        else if (t is ArrayType array)
        {
            layout.Size = SizeOf(array.ElementType);
            layout.Alignment = AlignmentOf(array.ElementType);
            AppendReferences(layout, array.ElementType, 0);
        }
        else if (t.FullName == "System.String")
        {
            layout.Size = 2;
            layout.Alignment = 2;
        }
        else if (t.FullName is "System.Runtime.CompilerServices.DefaultInterpolatedStringHandler" or "System.Threading.Lock/Scope")
        {
            layout.Size = layout.Alignment = Target.PointerSize;
            layout.References.Add(0);
        }
        else if (!FrameworkIL(t) && (Meta.List(t) || Meta.ListIterator(t)))
        {
            layout.Size = Target.PointerSize + 8;
            layout.Alignment = Target.PointerSize;
            layout.References.Add(0);
            if (Meta.ListIterator(t))
            {
                var item = ((GenericInstanceType)t).GenericArguments[0];
                int offset = Target.Align(layout.Size, AlignmentOf(item));
                layout.Alignment = Math.Max(layout.Alignment, AlignmentOf(item));
                layout.Fields.Add("_current", (offset, item));
                layout.Size = Target.Align(offset + SizeOf(item), layout.Alignment);
                AppendReferences(layout, item, offset);
            }
        }
        else if (Meta.Span(t))
        {
            layout.Size = 2 * Target.PointerSize;
            layout.Alignment = Target.PointerSize;
            layout.Interior.Add(0);
        }
        else if (Meta.Delegate(t))
        {
            layout.Size = Target.PointerSize + 4;
            layout.Alignment = Target.PointerSize;
            layout.References.Add(0);
        }
        else if (Windows && (SafeHandle(t) || t.FullName == "System.Text.StringBuilder"))
        {
            layout.Size = 2 * Target.PointerSize;
            layout.Alignment = Target.PointerSize;
            if (t.FullName == "System.Text.StringBuilder") layout.References.Add(0);
            else layout.Fields.Add("handle", (0, Core.IntPtr));
        }
        else if (Windows && t.FullName is "System.Text.Json.Serialization.JsonSerializerContext" or "System.Random")
        {
            layout.Size = layout.Alignment = Target.PointerSize;
            layout.References.Add(0);
        }
        else if (IsException(t) && t.Framework())
        {
            if (Windows) layout.References.Add(Target.PointerSize);
            layout.Size = Target.PointerSize * (Windows ? 2 : 1);
            layout.Alignment = Target.PointerSize;
            layout.References.Add(0);
        }
        else if (t.Framework() && !FrameworkIL(t) && kind == Kind.Reference)
        {
            // No host-side CLR layout is imported for opaque framework reference types.
            layout.Size = 0;
        }
        else
        {
            BuildFields(layout, kind);
        }
        layout.Ready = true;
        return layout;
    }

    private void AppendReferences(Layout layout, TypeReference field, int offset)
    {
        if (Category(field) == Kind.Reference) layout.References.Add(offset);
        if (Category(field) == Kind.Value)
        {
            var nestedLayout = Describe(field);
            foreach (int nested in nestedLayout.References) layout.References.Add(offset + nested);
            foreach (int nested in nestedLayout.Interior) layout.Interior.Add(offset + nested);
            if (layout.Interior.Count > 0 && Category(layout.Type) == Kind.Reference)
                throw new Diagnostic($"Byref-like value cannot escape to the heap: {layout.Type}.");
        }
        if (Category(field) == Kind.Address)
            throw new Diagnostic($"Byref field '{field}' cannot be stored in '{layout.Type}'.");
    }

    private void BuildFields(Layout layout, Kind kind)
    {
        var type = layout.Type;
        var def = type.Definition();
        int start = 0;
        if (kind == Kind.Reference && Base(type) is { } parent && parent.FullName != "System.Object")
        {
            if (!Windows && parent.Framework() && !IsException(parent))
                throw new Diagnostic($"Unsupported framework base class {parent.FullName}.");
            var parentLayout = Describe(parent);
            start = parentLayout.Size;
            layout.Alignment = parentLayout.Alignment;
            layout.References.AddRange(parentLayout.References);
        }
        int packing = def.PackingSize > 0 ? def.PackingSize : 8;
        int end = start;
        var binding = new Binding(type);
        var instanceFields = def.Fields.Where(f => !f.IsStatic);
        // The IL of Int128 and UInt128 comes from the host's CoreLib, whose field order
        // follows the host. Keep the high word at the lower address on big-endian targets.
        if (type.FullName is "System.UInt128" or "System.Int128")
            instanceFields = instanceFields.OrderBy(f => f.Name == (Target.BigEndian ? "_upper" : "_lower") ? 0 : 1);
        foreach (var f in instanceFields)
        {
            var ft = binding.Bind(f.FieldType);
            int align = Math.Min(packing, AlignmentOf(ft));
            int offset = def.IsExplicitLayout ? checked(start + f.Offset) : Target.Align(end, align);
            if (offset < 0) throw new Diagnostic($"Missing field offset in '{type}'.");
            end = Math.Max(end, checked(offset + SizeOf(ft)));
            layout.Fields.Add(f.Name, (offset, ft));
            layout.Alignment = Math.Max(layout.Alignment, align);
            AppendReferences(layout, ft, offset);
        }
        if (def.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.InlineArrayAttribute") is { } inline)
        {
            int length = (int)inline.ConstructorArguments[0].Value;
            if (length <= 0 || layout.Fields.Count != 1) throw new Diagnostic($"Invalid inline array {type}.");
            var element = layout.Fields.Values.First().Type;
            int width = SizeOf(element);
            end = checked(length * width);
            for (int i = 1; i < length; ++i) AppendReferences(layout, element, i * width);
        }
        if (def.IsExplicitLayout && (layout.References.Count != 0 || layout.Interior.Count != 0))
            throw new Diagnostic($"Explicit layout with references is unsupported: '{type}'.");
        layout.Size = Math.Max(kind == Kind.Value ? 1 : 0,
            Math.Max(Target.Align(end, layout.Alignment), checked(start + Math.Max(0, def.ClassSize))));
    }
}
