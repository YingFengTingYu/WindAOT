using System.Reflection.Metadata;
using System.Text;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private static bool IsIntegerConversion(string name) =>
        name is "ToByte" or "ToSByte" or "ToInt16" or "ToUInt16"
            or "ToInt32" or "ToUInt32" or "ToInt64" or "ToUInt64";

    private bool TryEmitConvertIntrinsic(string declType, string name, MethodSignature<TypeDesc> sig)
    {
        if (declType == "System.Convert" && TryEmitConvertRadixIntrinsic(name, sig))
            return true;

        switch (declType, name)
        {
            case ("System.Convert", "ToString")
                when sig.ParameterTypes is [_]
                    || sig.ParameterTypes is [_, var formatProvider] && IsFormatProvider(formatProvider):
            {
                var provider = sig.ParameterTypes.Length == 2 ? Pop() : null;
                Push(StackKind.Ref, "Dn2CppString*", ConvertToStringExpr(sig.ParameterTypes[0], Pop(), provider));
                return true;
            }
            // Radix overloads: ToString(value, toBase) for base 2/8/10/16.
            case ("System.Convert", "ToString")
                when sig.ParameterTypes is [{ Primitive: PrimitiveTypeCode.Int32 or PrimitiveTypeCode.UInt32 }, { Primitive: PrimitiveTypeCode.Int32 }]:
            {
                var toBase = Pop();
                var v = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_string_base_i32({Cast(v, "int32_t")}, {toBase.Expr})");
                return true;
            }
            case ("System.Convert", "ToString")
                when sig.ParameterTypes is [{ Primitive: PrimitiveTypeCode.Byte }, { Primitive: PrimitiveTypeCode.Int32 }]:
            {
                var toBase = Pop();
                var v = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_string_base_i32((int32_t)(uint8_t)({v.Expr}), {toBase.Expr})");
                return true;
            }
            case ("System.Convert", "ToString")
                when sig.ParameterTypes is [{ Primitive: PrimitiveTypeCode.Int16 }, { Primitive: PrimitiveTypeCode.Int32 }]:
            {
                var toBase = Pop();
                var v = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_string_base_i16((int32_t)(int16_t)({v.Expr}), {toBase.Expr})");
                return true;
            }
            case ("System.Convert", "ToString")
                when sig.ParameterTypes is [{ Primitive: PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 }, { Primitive: PrimitiveTypeCode.Int32 }]:
            {
                var toBase = Pop();
                var v = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_string_base_i64({Cast(v, "int64_t")}, {toBase.Expr})");
                return true;
            }
            // ToInt32/ToInt64(string, fromBase) for base 2/8/10/16.
            case ("System.Convert", "ToInt32")
                when sig.ParameterTypes is [{ IsString: true }, { Primitive: PrimitiveTypeCode.Int32 }]:
            {
                var fromBase = Pop();
                Push(StackKind.I4, "int32_t",
                    $"dn2cpp_convert_from_base_i32({Cast(Pop(), "Dn2CppString*")}, {fromBase.Expr})");
                return true;
            }
            case ("System.Convert", "ToInt64")
                when sig.ParameterTypes is [{ IsString: true }, { Primitive: PrimitiveTypeCode.Int32 }]:
            {
                var fromBase = Pop();
                Push(StackKind.I8, "int64_t",
                    $"dn2cpp_convert_from_base_i64({Cast(Pop(), "Dn2CppString*")}, {fromBase.Expr})");
                return true;
            }
            // Base64 encode: ToBase64String over byte[] / (byte[], offset, length) /
            // ReadOnlySpan<byte>, each with or without Base64FormattingOptions;
            // ToBase64CharArray into a caller char[]; TryToBase64Chars (false + 0
            // written + untouched buffer when the destination is too short).
            case ("System.Convert", "ToBase64String")
                when sig.ParameterTypes is [{ Kind: TypeKind.SZArray, Element.Primitive: PrimitiveTypeCode.Byte }]:
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_base64({Cast(Pop(), "Dn2CppArrayN*")}, 0)");
                return true;
            case ("System.Convert", "ToBase64String")
                when sig.ParameterTypes is [{ Kind: TypeKind.SZArray, Element.Primitive: PrimitiveTypeCode.Byte }, var bOpt]
                    && IsBase64Options(bOpt):
            {
                var opts = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_base64({Cast(Pop(), "Dn2CppArrayN*")}, (int32_t)({opts.Expr}))");
                return true;
            }
            case ("System.Convert", "ToBase64String")
                when sig.ParameterTypes is [{ Kind: TypeKind.SZArray, Element.Primitive: PrimitiveTypeCode.Byte },
                    { Primitive: PrimitiveTypeCode.Int32 }, { Primitive: PrimitiveTypeCode.Int32 }, ..]
                    && (sig.ParameterTypes.Length == 3 || IsBase64Options(sig.ParameterTypes[3])):
            {
                string opts = sig.ParameterTypes.Length == 4 ? $"(int32_t)({Pop().Expr})" : "0";
                var count = Pop();
                var offset = Pop();
                var arr = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_base64_offset({Cast(arr, "Dn2CppArrayN*")}, " +
                    $"{Cast(offset, "int32_t")}, {Cast(count, "int32_t")}, {opts})");
                return true;
            }
            case ("System.Convert", "ToBase64String")
                when sig.ParameterTypes is [var bSpan, ..] && IsByteSpan(bSpan)
                    && (sig.ParameterTypes.Length == 1
                        || (sig.ParameterTypes.Length == 2 && IsBase64Options(sig.ParameterTypes[1]))):
            {
                string opts = sig.ParameterTypes.Length == 2 ? $"(int32_t)({Pop().Expr})" : "0";
                string sv = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[0]));
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_base64_raw((const uint8_t*){sv}.f__reference, {sv}.f__length, {opts})");
                return true;
            }
            case ("System.Convert", "ToBase64CharArray")
                when sig.ParameterTypes is [{ Kind: TypeKind.SZArray, Element.Primitive: PrimitiveTypeCode.Byte },
                    { Primitive: PrimitiveTypeCode.Int32 }, { Primitive: PrimitiveTypeCode.Int32 },
                    { Kind: TypeKind.SZArray, Element.Primitive: PrimitiveTypeCode.Char },
                    { Primitive: PrimitiveTypeCode.Int32 }, ..]
                    && (sig.ParameterTypes.Length == 5 || IsBase64Options(sig.ParameterTypes[5])):
            {
                string opts = sig.ParameterTypes.Length == 6 ? $"(int32_t)({Pop().Expr})" : "0";
                var offsetOut = Pop();
                var outArr = Pop();
                var length = Pop();
                var offsetIn = Pop();
                var inArr = Pop();
                Push(StackKind.I4, "int32_t",
                    $"dn2cpp_convert_to_base64_chararray({Cast(inArr, "Dn2CppArrayN*")}, " +
                    $"{Cast(offsetIn, "int32_t")}, {Cast(length, "int32_t")}, " +
                    $"{Cast(outArr, "Dn2CppArrayN*")}, {Cast(offsetOut, "int32_t")}, {opts})");
                return true;
            }
            case ("System.Convert", "TryToBase64Chars")
                when sig.ParameterTypes is [var tb0, var tc1, { Kind: TypeKind.ByRef }, var tOpt]
                    && IsByteSpan(tb0) && IsSpanOf(tc1, PrimitiveTypeCode.Char) && IsBase64Options(tOpt):
            {
                var opts = Pop();
                var outRef = Pop();
                string sc = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[1]));
                string sb = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[0]));
                string ok = NewTemp("int32_t");
                Emit($"{ok} = dn2cpp_convert_try_to_base64((const uint8_t*){sb}.f__reference, {sb}.f__length, " +
                     $"(char16_t*){sc}.f__reference, {sc}.f__length, (int32_t)({opts.Expr}), {Cast(outRef, "int32_t*")});");
                Push(StackKind.I4, "int32_t", ok);
                return true;
            }
            // Base64 decode: FromBase64String / FromBase64CharArray throw a
            // FormatException on invalid input; the Try* forms return false with
            // 0 written instead (whitespace-tolerant like FromBase64String).
            case ("System.Convert", "FromBase64String")
                when sig.ParameterTypes is [{ IsString: true }]:
                Push(StackKind.Ref, "Dn2CppArrayN*",
                    $"dn2cpp_convert_from_base64({Cast(Pop(), "Dn2CppString*")}, {ByteArrayTypeInfoExpr()})");
                return true;
            case ("System.Convert", "FromBase64CharArray")
                when sig.ParameterTypes is [{ Kind: TypeKind.SZArray, Element.Primitive: PrimitiveTypeCode.Char },
                    { Primitive: PrimitiveTypeCode.Int32 }, { Primitive: PrimitiveTypeCode.Int32 }]:
            {
                var length = Pop();
                var offset = Pop();
                var arr = Pop();
                Push(StackKind.Ref, "Dn2CppArrayN*",
                    $"dn2cpp_convert_from_base64_chararray({Cast(arr, "Dn2CppArrayN*")}, " +
                    $"{Cast(offset, "int32_t")}, {Cast(length, "int32_t")}, {ByteArrayTypeInfoExpr()})");
                return true;
            }
            case ("System.Convert", "TryFromBase64Chars")
                when sig.ParameterTypes is [var fc0, var fb1, { Kind: TypeKind.ByRef }]
                    && IsSpanOf(fc0, PrimitiveTypeCode.Char) && IsByteSpan(fb1):
            {
                var outRef = Pop();
                string sb = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[1]));
                string sc = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[0]));
                string ok = NewTemp("int32_t");
                Emit($"{ok} = dn2cpp_convert_try_from_base64((const char16_t*){sc}.f__reference, {sc}.f__length, " +
                     $"(uint8_t*){sb}.f__reference, {sb}.f__length, {Cast(outRef, "int32_t*")});");
                Push(StackKind.I4, "int32_t", ok);
                return true;
            }
            case ("System.Convert", "TryFromBase64String")
                when sig.ParameterTypes is [{ IsString: true }, var sb1, { Kind: TypeKind.ByRef }]
                    && IsByteSpan(sb1):
            {
                var outRef = Pop();
                string sb = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[1]));
                var str = Pop();
                string ok = NewTemp("int32_t");
                Emit($"{ok} = dn2cpp_convert_try_from_base64_str({Cast(str, "Dn2CppString*")}, " +
                     $"(uint8_t*){sb}.f__reference, {sb}.f__length, {Cast(outRef, "int32_t*")});");
                Push(StackKind.I4, "int32_t", ok);
                return true;
            }
            // Hex: ToHexString/ToHexStringLower(byte[] | byte[],int,int |
            // ReadOnlySpan<byte>) and FromHexString(string).
            case ("System.Convert", "ToHexString" or "ToHexStringLower")
                when sig.ParameterTypes is [{ Kind: TypeKind.SZArray, Element.Primitive: PrimitiveTypeCode.Byte }]:
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_hex({Cast(Pop(), "Dn2CppArrayN*")}, {(name == "ToHexStringLower" ? "true" : "false")})");
                return true;
            case ("System.Convert", "ToHexString" or "ToHexStringLower")
                when sig.ParameterTypes is [{ Kind: TypeKind.SZArray, Element.Primitive: PrimitiveTypeCode.Byte },
                    { Primitive: PrimitiveTypeCode.Int32 }, { Primitive: PrimitiveTypeCode.Int32 }]:
            {
                var count = Pop();
                var offset = Pop();
                var arr = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_hex_offset({Cast(arr, "Dn2CppArrayN*")}, {Cast(offset, "int32_t")}, " +
                    $"{Cast(count, "int32_t")}, {(name == "ToHexStringLower" ? "true" : "false")})");
                return true;
            }
            case ("System.Convert", "ToHexString" or "ToHexStringLower")
                when sig.ParameterTypes is [{ Kind: TypeKind.Class, Class: { } hexSpan }]
                    && Comp.GenericDefFullName(hexSpan) is "System.ReadOnlySpan" or "System.Span"
                    && hexSpan.Context.TypeArgs is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Byte }]:
            {
                string sv = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[0]));
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_convert_to_hex_raw((const uint8_t*){sv}.f__reference, {sv}.f__length, {(name == "ToHexStringLower" ? "true" : "false")})");
                return true;
            }
            case ("System.Convert", "TryToHexString" or "TryToHexStringLower")
                when sig.ParameterTypes is [var source, var destination, { Kind: TypeKind.ByRef }]
                    && IsByteSpan(source)
                    && (IsByteSpan(destination) || IsSpanOf(destination, PrimitiveTypeCode.Char)):
            {
                var written = Pop();
                string dest = SpanValue(Pop(), CppTypes.Of(destination));
                string src = SpanValue(Pop(), CppTypes.Of(source));
                Push(StackKind.I4, "int32_t",
                    $"dn2cpp_convert_try_to_hex((const uint8_t*){src}.f__reference, {src}.f__length, " +
                    $"{dest}.f__reference, {dest}.f__length, {Cast(written, "int32_t*")}, " +
                    $"{(IsByteSpan(destination) ? "true" : "false")}, {(name == "TryToHexStringLower" ? "true" : "false")})");
                return true;
            }
            case ("System.Convert", "FromHexString")
                when sig.ParameterTypes is [{ IsString: true }]:
                Push(StackKind.Ref, "Dn2CppArrayN*",
                    $"dn2cpp_convert_from_hex({Cast(Pop(), "Dn2CppString*")}, {ByteArrayTypeInfoExpr()})");
                return true;
            case ("System.Convert", "FromHexString")
                when sig.ParameterTypes is [var source] && (IsSpanOf(source, PrimitiveTypeCode.Char) || IsByteSpan(source)):
            {
                bool utf8 = IsByteSpan(source);
                string sp = SpanValue(Pop(), CppTypes.Of(source));
                Push(StackKind.Ref, "Dn2CppArrayN*",
                    $"dn2cpp_convert_from_hex_{(utf8 ? "utf8" : "chars")}((const {(utf8 ? "uint8_t" : "char16_t")}*){sp}.f__reference, {sp}.f__length, {ByteArrayTypeInfoExpr()})");
                return true;
            }
            // The TryDecode-style FromHexString(ReadOnlySpan<char> chars, Span<byte> bytes,
            // out int charsConsumed, out int bytesWritten) -> OperationStatus: decodes as
            // many whole hex pairs as fit the destination, reports progress through the two
            // out-refs, and returns the OperationStatus (Done=0 / DestinationTooSmall=1 /
            // NeedMoreData=2 / InvalidData=3) rather than throwing.
            case ("System.Convert", "FromHexString")
                when sig.ParameterTypes is [var hexC, var hexB, { Kind: TypeKind.ByRef }, { Kind: TypeKind.ByRef }]
                    && (IsSpanOf(hexC, PrimitiveTypeCode.Char) || IsByteSpan(hexC) || hexC.IsString) && IsByteSpan(hexB):
            {
                var bytesWritten = Pop();  // out int bytesWritten
                var charsConsumed = Pop(); // out int charsConsumed
                string sb = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[1])); // Span<byte>
                var source = Pop();
                string sourceArgs;
                string suffix;
                if (hexC.IsString)
                {
                    sourceArgs = Cast(source, "Dn2CppString*");
                    suffix = "_string";
                }
                else
                {
                    bool utf8 = IsByteSpan(hexC);
                    string sc = SpanValue(source, CppTypes.Of(hexC));
                    sourceArgs = $"(const {(utf8 ? "uint8_t" : "char16_t")}*){sc}.f__reference, {sc}.f__length";
                    suffix = utf8 ? "_utf8" : "";
                }
                string st = NewTemp("int32_t");
                Emit($"{st} = dn2cpp_convert_from_hex_span{suffix}({sourceArgs}, " +
                     $"(uint8_t*){sb}.f__reference, {sb}.f__length, " +
                     $"{Cast(charsConsumed, "int32_t*")}, {Cast(bytesWritten, "int32_t*")});");
                Push(StackKind.I4, "int32_t", st);
                return true;
            }

            default:
                return false;
        }
    }

    // Convert.To*(string, int fromBase) interprets non-decimal inputs as
    // raw bits at the destination width. Other scalar conversions use CoreLib.
    private bool TryEmitConvertRadixIntrinsic(string name, MethodSignature<TypeDesc> sig)
    {
        if (sig.ParameterTypes is not [{ IsString: true }, { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }])
            return false;

        (string Store, int Bits, bool Unsigned)? map = name switch
        {
            "ToByte" => ("uint8_t", 8, true),
            "ToSByte" => ("int8_t", 8, false),
            "ToInt16" => ("int16_t", 16, false),
            "ToUInt16" => ("uint16_t", 16, true),
            "ToUInt32" => ("uint32_t", 32, true),
            "ToUInt64" => ("uint64_t", 64, true),
            _ => null,
        };
        if (map is not { } w)
            return false;

        var fromBase = Pop();
        string expr = $"dn2cpp_convert_from_base_any({Cast(Pop(), "Dn2CppString*")}, "
            + $"{fromBase.Expr}, {w.Bits}, {(w.Unsigned ? 1 : 0)})";
        if (w.Bits == 64)
            Push(StackKind.I8, "int64_t", $"(int64_t)({expr})");
        else
            Push(StackKind.I4, "int32_t", $"(int32_t)({w.Store})({expr})");
        return true;
    }

    private string ConvertToStringExpr(TypeDesc source, StackEntry value, StackEntry? provider)
    {
        if (source.IsString)
            return Cast(value, "Dn2CppString*");
        if (source.IsObject)
        {
            if (value.KnownNull)
                return Literals.GetOrAdd("");
            string obj = Cast(value, "Dn2CppObject*");
            if (Comp.FindClassByFullName("System.Convert") is null)
                return $"dn2cpp_object_tostring({obj})";
            // CoreLib tests IConvertible before IFormattable and forwards the
            // original provider (including null) to the selected implementation.
            if (provider is not null)
                _ = FormatProviderDispatchArgs(provider, dateTime: true);
            var body = Comp.ReachIntrinsicStaticMethod("System.Convert", "ToString", CoreIntrinsics.IsConvertObjectToString);
            string arg = provider is null ? "nullptr" : Cast(provider, CppTypes.Of(body.Signature.ParameterTypes[1]));
            return $"{DirectCallSym(body)}({obj}, {arg})";
        }
        if (IsDateTime(source))
        {
            Comp.ReachDateTimeText(source.Class!);
            if (provider is not null)
                _ = FormatProviderDispatchArgs(provider, dateTime: true);
            string arg = provider is null ? "nullptr" : Cast(provider, "Dn2CppObject*");
            return $"dn2cpp_convert_datetime_to_string({DTVal(value)}, {arg})";
        }
        if (IsDecimal(source))
            return provider is null
                ? $"dn2cpp_decimal_to_string({DecVal(value)})"
                : $"dn2cpp_decimal_format_c({DecVal(value)}, nullptr, {CastNumberFormatProvider(provider)})";

        // The default integer format needs a provider only for a negative sign.
        // Keep unsigned values and single-precision round trips at their own width.
        switch (source.Primitive)
        {
            case PrimitiveTypeCode.Boolean:
                return $"dn2cpp_bool_to_string({Cast(value, "int32_t")})";
            case PrimitiveTypeCode.Char:
                return $"dn2cpp_char_to_string((char16_t)({Cast(value, "int32_t")}))";
            case PrimitiveTypeCode.Byte or PrimitiveTypeCode.UInt16:
                return $"dn2cpp_int_to_string({Cast(value, "int32_t")})";
            case PrimitiveTypeCode.UInt32:
                return $"dn2cpp_format_uint({Cast(value, "uint32_t")}, 4, nullptr)";
            case PrimitiveTypeCode.UInt64:
                return $"dn2cpp_format_uint({Cast(value, "uint64_t")}, 8, nullptr)";
            case PrimitiveTypeCode.SByte or PrimitiveTypeCode.Int16 or PrimitiveTypeCode.Int32 or PrimitiveTypeCode.Int64:
            {
                bool i64 = source.Primitive == PrimitiveTypeCode.Int64;
                string v = Cast(value, i64 ? "int64_t" : "int32_t");
                if (provider is null)
                    return i64 ? $"dn2cpp_long_to_string({v})" : $"dn2cpp_int_to_string({v})";
                return $"dn2cpp_format_int_c({v}, {(i64 ? 8 : 4)}, nullptr, ({v}) < 0 ? {CastNumberFormatProvider(provider)} : nullptr)";
            }
            case PrimitiveTypeCode.Single:
                return provider is null
                    ? $"dn2cpp_float_to_string({Cast(value, "float")})"
                    : $"dn2cpp_float_to_string_c({Cast(value, "float")}, {CastNumberFormatProvider(provider)})";
            case PrimitiveTypeCode.Double:
                return provider is null
                    ? $"dn2cpp_double_to_string({Cast(value, "double")})"
                    : $"dn2cpp_double_to_string_c({Cast(value, "double")}, {CastNumberFormatProvider(provider)})";
            default:
                throw new NotSupportedException($"Unsupported Convert.ToString source: {source}");
        }
    }

    /// <summary>System.Base64FormattingOptions (an enum; None = 0,
    /// InsertLineBreaks = 1) as a parameter type.</summary>
    private static bool IsBase64Options(TypeDesc t) =>
        (t.Kind == TypeKind.Class && t.Class?.FullName == "System.Base64FormattingOptions")
        || (t.Kind == TypeKind.External && t.ExternalName == "System.Base64FormattingOptions");

    /// <summary>A (closed) ReadOnlySpan&lt;elem&gt; or Span&lt;elem&gt; parameter.</summary>
    private bool IsSpanOf(TypeDesc t, PrimitiveTypeCode elem) =>
        t is { Kind: TypeKind.Class, Class: { } c }
        && Comp.GenericDefFullName(c) is "System.ReadOnlySpan" or "System.Span"
        && c.Context.TypeArgs is [{ Kind: TypeKind.Primitive, Primitive: var p }] && p == elem;

    private bool IsByteSpan(TypeDesc t) => IsSpanOf(t, PrimitiveTypeCode.Byte);
}
