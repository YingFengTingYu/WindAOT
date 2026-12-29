using System.Reflection.Metadata;
using System.Text;
using UT = System.Runtime.InteropServices.UnmanagedType;

namespace Dn2Cpp;

// Only pointer parameters can use a byte buffer. Passing a value in registers
// still requires the target's exact native aggregate classification.
internal static class PInvokeStructBuffer
{
    internal static ClassInfo? Element(TypeDesc parameter, UT? descriptor)
    {
        if (parameter is not { Kind: TypeKind.SZArray or TypeKind.ByRef, Element: { } element }
            || descriptor is not null && !(parameter.Kind == TypeKind.SZArray && descriptor == UT.LPArray)
            || element is not { Kind: TypeKind.Class, Class: { IsValueType: true, IsEnum: false } cls }
            || CppTypes.IsBlittableStruct(element))
            return null;

        // Keep existing byref helpers for ordinary sequential records. They
        // additionally handle pointer ownership, strings and callbacks.
        if (parameter.Kind == TypeKind.ByRef && !cls.IsExplicitLayout && cls.LayoutSize == 0
            && CppTypes.IsMarshalableNonBlittableStruct(element))
            return null;

        return CanConvert(cls) ? cls : null;
    }

    // A field may overlap another field, including native or managed padding.
    // Limit this path to records that own no pointers to managed data or to
    // auxiliary native allocations requiring cleanup.
    private static bool CanConvert(ClassInfo cls)
    {
        if (cls is not { IsValueType: true, IsByRefLike: false, IsAutoLayout: false,
                IntrinsicCppName: null, InlineArrayLength: 0, GenericArity: 0 })
            return false;
        foreach (var f in cls.Fields)
        {
            if (f.IsStatic || f.IsLiteral) continue;
            if (f.Type is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean })
            {
                if (f.MarshalAs != default && CppTypes.BoolMarshalCType(f.MarshalAs) is null)
                    return false;
            }
            else if (f.Type is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char })
            {
                if (f.MarshalAs != default && f.MarshalAs is not (UT.I1 or UT.U1 or UT.I2 or UT.U2))
                    return false;
            }
            else if (f.Type is { Kind: TypeKind.Class, Class: { IsEnum: false } nested })
            {
                if (f.MarshalAs != default || !CanConvert(nested)) return false;
            }
            else if (CppTypes.NativeAbiType(f.Type) is null || !CppTypes.StructFieldDescriptorSupported(f))
                return false;
        }
        return true;
    }
}

internal sealed partial class Compilation
{
    internal Dictionary<ClassInfo, MarshalLayoutText> PInvokeStructBuffers { get; } = new();

    internal MarshalLayoutText NoteStructBuffer(ClassInfo cls)
    {
        if (PInvokeStructBuffers.TryGetValue(cls, out var layout))
            return layout;
        layout = MarshalMemberLayoutText(cls);
        if (layout is null || layout.Size.Guarded || layout.Size.Size64 <= 0 || layout.Size.Size32 is not > 0)
            throw new NotSupportedException($"Cannot determine the native layout of {cls.FullName} on both pointer widths.");
        foreach (var f in cls.Fields)
        {
            if (f.IsStatic || f.IsLiteral) continue;
            if (!layout.Offsets.TryGetValue(f, out var offset) || offset.Guarded)
                throw new NotSupportedException($"Unknown native offset for {cls.FullName}.{f.Name}.");
            if (f.Type is { Kind: TypeKind.Class, Class: { IsEnum: false } nested })
            {
                NoteForceEmit(nested);
                if (!CppTypes.IsBlittableStruct(f.Type))
                    NoteStructBuffer(nested);
            }
        }
        NoteForceEmit(cls);
        PInvokeStructBuffers.Add(cls, layout);
        return layout;
    }
}

internal sealed partial class MethodCompiler
{
    private string MarshalStructBuffer(ClassInfo cls, StackEntry value, bool array, bool copyIn,
        bool copyOut, ref List<string>? writebacks)
    {
        var layout = _c.NoteStructBuffer(cls);
        string size = $"({layout.Size.Text})";
        string managed = NewTemp("uint8_t*");
        string native = NewTemp("uint8_t*");
        if (array)
        {
            // For a by-value LPArray the managed length controls both directions.
            // A SizeParamIndex does not shorten an out-only buffer's zeroed tail.
            string arr = NewTemp("Dn2CppArrayN*");
            string count = NewTemp("size_t");
            Emit($"{arr} = {Cast(value, "Dn2CppArrayN*")};");
            Emit($"{managed} = {arr} ? (uint8_t*){arr}->data : nullptr;");
            Emit($"{count} = {arr} ? (size_t){arr}->length : 0;");
            // The IL stub multiplies two Int32 operands with mul.ovf, even
            // on a 64-bit target. Check before allocating the expanded buffer.
            Emit($"if ({count} > (size_t)INT32_MAX / {size}) dn2cpp_overflow();");
            Emit($"{native} = {arr} ? (uint8_t*)dn2cpp_alloc_atomic({count} ? {count} * {size} : 1) : nullptr;");
            string loop = $"for (size_t i = 0; i < {count}; ++i)";
            string src = $"{managed} + i * sizeof({cls.CppStructName})";
            string dst = $"{native} + i * {size}";
            Emit(copyIn
                ? $"{loop} dn2cpp_pack_{cls.CppName}({src}, {dst});"
                : $"if ({native}) std::memset({native}, 0, {count} * {size});");
            if (copyOut)
                (writebacks ??= new()).Add($"{loop} dn2cpp_unpack_{cls.CppName}({dst}, {src});");
        }
        else
        {
            string tmp = NewTemp("tn_buffer_" + cls.CppName);
            Emit($"{managed} = {Cast(value, "uint8_t*")};");
            Emit($"{native} = {managed} ? {tmp}.bytes : nullptr;");
            Emit(copyIn
                ? $"if ({native}) dn2cpp_pack_{cls.CppName}({managed}, {native});"
                : $"if ({native}) std::memset({native}, 0, {size});");
            if (copyOut)
                (writebacks ??= new()).Add($"if ({native}) dn2cpp_unpack_{cls.CppName}({native}, {managed});");
        }
        return native;
    }
}

internal sealed partial class CppEmitter
{
    private void EmitPInvokeStructBuffers(CppOutput output)
    {
        foreach (var (cls, layout) in _c.PInvokeStructBuffers.OrderBy(pair => pair.Key.CppName, StringComparer.Ordinal))
        {
            output.Header.AppendLine($"struct alignas(8) tn_buffer_{cls.CppName} {{ uint8_t bytes[{layout.Size.Text}]; }};");
            EmitDirection(true);
            EmitDirection(false);

            void EmitDirection(bool pack)
            {
                string op = pack ? "pack" : "unpack";
                string signature = $"void dn2cpp_{op}_{cls.CppName}(const uint8_t* src, uint8_t* dst)";
                output.Header.AppendLine(signature + ";");
                var sb = output.BeginDataBlock();
                sb.AppendLine(signature + " {");
                // Each nested conversion writes its entire result, including
                // zeroed padding. Overlapping fields are stored in metadata
                // order, as in NativeAOT's StructMarshallingThunk.
                string bytes = pack ? layout.Size.Text : $"sizeof({cls.CppStructName})";
                sb.AppendLine($"    std::memset(dst, 0, {bytes});");
                foreach (var field in cls.Fields)
                {
                    if (field.IsStatic || field.IsLiteral) continue;
                    string managed = $"offsetof({cls.CppStructName}, {field.CppAccess})";
                    string native = $"({layout.Offsets[field].Text})";
                    string read = "src + " + (pack ? managed : native);
                    string write = "dst + " + (pack ? native : managed);
                    if (field.Type is { Kind: TypeKind.Class, Class: { IsEnum: false } nested }
                        && !CppTypes.IsBlittableStruct(field.Type))
                        sb.AppendLine($"    dn2cpp_{op}_{nested.CppName}({read}, {write});");
                    else
                        EmitBufferField(sb, field, read, write, pack);
                }
                sb.AppendLine("}");
            }
        }
    }

    private static void EmitBufferField(StringBuilder sb, FieldInfo f, string read, string write, bool pack)
    {
        // Both sides can be unaligned (explicit layout and Pack=1). Use
        // typed temporaries so the load/store also has the target byte order.
        if (f.Type is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean })
        {
            string width = CppTypes.BoolMarshalCType(f.MarshalAs) ?? "int32_t";
            Convert("uint8_t", width, "value != 0 ? 1 : 0");
        }
        else if (f.Type is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char }
            && (f.MarshalAs is UT.I1 or UT.U1 || f.MarshalAs == default && !f.DeclaringClass.LayoutCharSetUnicode))
        {
            Convert("char16_t", "uint8_t", pack
                ? "dn2cpp_pinvoke_char_to_ansi(value)"
                : "dn2cpp_pinvoke_char_from_ansi(value)");
        }
        else
            sb.AppendLine($"    std::memcpy({write}, {read}, sizeof({CppTypes.StorageOf(f.Type)}));");

        void Convert(string managed, string native, string expression)
        {
            sb.AppendLine($"    {{ {(pack ? managed : native)} value; std::memcpy(&value, {read}, sizeof(value));");
            sb.AppendLine($"      {(pack ? native : managed)} result = {expression}; std::memcpy({write}, &result, sizeof(result)); }}");
        }
    }
}
