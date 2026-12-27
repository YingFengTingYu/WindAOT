using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // CoreLib ships with the other byte-order branch removed from these bodies.
    // Keep the normal reachability walk, including any address-taken methods.
    private string? CompileOrderedScalar()
    {
        string name = _method.Name;
        bool little = name.EndsWith("LittleEndian", StringComparison.Ordinal);
        if (!little && !name.EndsWith("BigEndian", StringComparison.Ordinal)) return null;
        bool attempt = name.StartsWith("Try", StringComparison.Ordinal);
        bool read = name.StartsWith(attempt ? "TryRead" : "Read", StringComparison.Ordinal);
        if (!read && !name.StartsWith(attempt ? "TryWrite" : "Write", StringComparison.Ordinal)) return null;

        var sig = _method.Signature;
        var args = sig.ParameterTypes;
        if (sig.Header.IsInstance || sig.GenericParameterCount != 0
            || args.Length != (read && !attempt ? 1 : 2) || !IsByteSpan(args[0])) return null;
        if (attempt && sig.ReturnType.Primitive != PrimitiveTypeCode.Boolean) return null;
        if (!attempt && !read && !sig.ReturnType.IsVoid) return null;
        var value = read ? attempt ? args[1].Element : sig.ReturnType : args[1];
        if (value is null || value.Kind != TypeKind.Primitive
            && value.Class?.FullName is not ("System.Half" or "System.Int128" or "System.UInt128")) return null;

        string storage = CppTypes.StorageOf(value);
        string order = little ? "true" : "false";
        Emit($"if (a0.f__length < (int32_t)sizeof({storage})) {{");
        if (attempt)
        {
            if (read) Emit($"    std::memset(a1, 0, sizeof({storage}));");
            Emit("    return false;");
        }
        else
            Emit("    dn2cpp_throw_argument_out_of_range_param(DN2CPP_SR_ARGUMENT_OUT_OF_RANGE, \"length\");");
        Emit("}");
        string tmp = NewTemp(storage);
        if (read)
        {
            Emit($"dn2cpp_copy_ordered(&{tmp}, a0.f__reference, 1, sizeof({tmp}), {order});");
            if (attempt) Emit($"std::memcpy(a1, &{tmp}, sizeof({tmp}));");
            else Emit($"return {tmp};");
        }
        else
        {
            Emit($"{tmp} = ({storage})a1;");
            Emit($"dn2cpp_copy_ordered(a0.f__reference, &{tmp}, 1, sizeof({tmp}), {order});");
        }
        if (attempt) Emit("return true;");
        return RenderWrapperBody("target byte order");
    }
}
