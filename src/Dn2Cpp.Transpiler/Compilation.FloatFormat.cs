using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // A direct use needs only its own precision. The native boxed dispatch
    // also handles custom providers and can receive either float width.
    private readonly Dictionary<PrimitiveTypeCode, MethodInfo> _floatFormats = new();

    internal IEnumerable<KeyValuePair<PrimitiveTypeCode, MethodInfo>> FloatFormats => _floatFormats;

    internal MethodInfo ReachFloatFormat(PrimitiveTypeCode value)
    {
        if (_floatFormats.TryGetValue(value, out var target)) return target;
        if (value is not (PrimitiveTypeCode.Double or PrimitiveTypeCode.Single)
            || CoreLibNumber() is not { } number)
            throw new NotSupportedException("Missing CoreLib System.Number.FormatFloat");
        var module = number.Module;
        var reader = module.Reader;
        foreach (var handle in reader.GetTypeDefinition(number.Handle).GetMethods())
        {
            var def = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(def.Name, "FormatFloat") || def.RelativeVirtualAddress == 0
                || def.GetGenericParameters().Count != 1) continue;
            var body = InstantiateMethodOnClass(number, module, handle, [TypeDesc.MakePrimitive(value)]);
            if (!body.IsStatic || !body.Signature.ReturnType.IsString
                || body.Signature.ParameterTypes is not [
                    { Kind: TypeKind.Primitive, Primitive: var code }, { IsString: true },
                    { Kind: TypeKind.Class, Class: { FullName: "System.Globalization.NumberFormatInfo" } info }]
                || code != value || info.Module != module) continue;
            _floatFormats.Add(value, body);
            Reach(body);
            DrainIfIdle();
            return body;
        }
        throw new NotSupportedException("Missing CoreLib System.Number.FormatFloat<T>(T, string, NumberFormatInfo)");
    }

    private readonly Dictionary<(PrimitiveTypeCode Value, PrimitiveTypeCode Destination), MethodInfo> _floatSpanFormats = new();

    internal MethodInfo ReachFloatSpanFormat(PrimitiveTypeCode value, PrimitiveTypeCode destination)
    {
        var key = (value, destination);
        if (_floatSpanFormats.TryGetValue(key, out var body)) return body;
        if (value is not (PrimitiveTypeCode.Single or PrimitiveTypeCode.Double)
            || destination is not (PrimitiveTypeCode.Char or PrimitiveTypeCode.Byte)
            || CoreLibNumber() is not { } number)
            throw new NotSupportedException("Missing CoreLib System.Number.TryFormatFloat");
        var module = number.Module;
        var reader = module.Reader;
        foreach (var handle in reader.GetTypeDefinition(number.Handle).GetMethods())
        {
            var def = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(def.Name, "TryFormatFloat") || def.RelativeVirtualAddress == 0
                || def.GetGenericParameters().Count != 2) continue;
            body = InstantiateMethodOnClass(number, module, handle,
                [TypeDesc.MakePrimitive(value), TypeDesc.MakePrimitive(destination)]);
            if (!body.IsStatic || body.Signature.ReturnType is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }
                || body.Signature.ParameterTypes is not [
                    { Kind: TypeKind.Primitive, Primitive: var code }, var format,
                    { Kind: TypeKind.Class, Class: { FullName: "System.Globalization.NumberFormatInfo" } info },
                    var dest, { Kind: TypeKind.ByRef, Element: { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 } }]
                || code != value || info.Module != module
                || !IsSpan(format, "System.ReadOnlySpan", PrimitiveTypeCode.Char)
                || !IsSpan(dest, "System.Span", destination)) continue;
            _floatSpanFormats.Add(key, body);
            Reach(body);
            DrainIfIdle();
            return body;
        }
        throw new NotSupportedException("Missing CoreLib System.Number.TryFormatFloat<TNumber, TChar> overload");

        bool IsSpan(TypeDesc type, string expected, PrimitiveTypeCode element) =>
            type is { Kind: TypeKind.Class, Class: { } c } && c.Module == module && GenericDefFullName(c) == expected
            && c.Context.TypeArgs is [{ Kind: TypeKind.Primitive, Primitive: var p }] && p == element;
    }
}
