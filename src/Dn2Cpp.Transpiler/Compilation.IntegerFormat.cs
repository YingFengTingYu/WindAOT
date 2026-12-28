using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // The CoreLib integer methods widen sub-word receivers and forward to
    // Number. Resolve those static helpers in the closed element context.
    private readonly Dictionary<(PrimitiveTypeCode Value, PrimitiveTypeCode Destination), MethodInfo> _integerFormats = new();

    // Boxed primitives dispatch through a native interface thunk. Its provider and
    // format still belong to CoreLib. Interface calls can receive boxes
    // created dynamically (for instance by reflection or Array.GetValue).
    // Provide all widened integer and floating-point entry points together.
    internal List<MethodInfo> BoxedIntegerFormats { get; } = [];

    private bool _boxedNumericFormatting;

    private void NoteBoxedNumericFormatting(MethodInfo method)
    {
        if (_boxedNumericFormatting || method.Module.AssemblyName != "System.Private.CoreLib"
            || (method.DeclaringClass.FullName, method.Name) is not
               (("System.IFormattable", "ToString") or
                ("System.ISpanFormattable" or "System.IUtf8SpanFormattable", "TryFormat"))) return;
        _boxedNumericFormatting = true;
        foreach (var code in new[] { PrimitiveTypeCode.Int32, PrimitiveTypeCode.UInt32, PrimitiveTypeCode.Int64, PrimitiveTypeCode.UInt64 })
            BoxedIntegerFormats.Add(ReachIntegerFormat(code, PrimitiveTypeCode.Void));
        ReachFloatFormat(PrimitiveTypeCode.Single);
        ReachFloatFormat(PrimitiveTypeCode.Double);
    }

    // System.Runtime.Numerics defines its own internal System.Number. Resolve
    // primitive wrappers against CoreLib regardless of module load order.
    private ClassInfo? CoreLibNumber()
    {
        if (TypeIndex().TryGetValue(("System", "Number"), out var candidates))
            foreach (var (module, handle) in candidates)
                if (module.AssemblyName == "System.Private.CoreLib" && module.Reader.GetTypeDefinition(handle).GetDeclaringType().IsNil)
                    return GetClass(module, handle);
        return null;
    }

    internal MethodInfo ReachIntegerFormat(PrimitiveTypeCode value, PrimitiveTypeCode destination)
    {
        var key = (value, destination);
        if (_integerFormats.TryGetValue(key, out var body)) return body;
        // Void denotes the string result. Only the two supported TChar
        // instantiations may enter the span helpers.
        if (destination is not (PrimitiveTypeCode.Void or PrimitiveTypeCode.Char or PrimitiveTypeCode.Byte))
            throw new ArgumentOutOfRangeException(nameof(destination));
        bool span = destination != PrimitiveTypeCode.Void;
        string name = (span ? "TryFormat" : "Format") + value;
        if (CoreLibNumber() is not { } number)
            throw new NotSupportedException($"Missing CoreLib System.Number.{name}");
        var module = number.Module;
        var reader = module.Reader;
        foreach (var handle in reader.GetTypeDefinition(number.Handle).GetMethods())
        {
            var def = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(def.Name, name) || def.RelativeVirtualAddress == 0
                || def.GetGenericParameters().Count != (span ? 1 : 0)) continue;
            body = span
                ? InstantiateMethodOnClass(number, module, handle, [TypeDesc.MakePrimitive(destination)])
                : number.EnsureMembers().Methods.Single(m => m.Handle == handle);
            var args = body.Signature.ParameterTypes;
            // The signed 32-bit helper also takes the mask used for hex and binary.
            int format = value == PrimitiveTypeCode.Int32 ? 2 : 1;
            if (!body.IsStatic || args.Length != format + (span ? 4 : 2)
                || !Primitive(args[0], value) || format == 2 && !Primitive(args[1], PrimitiveTypeCode.Int32)
                || args[format + 1].Class is not { FullName: "System.IFormatProvider", Module: var providerModule }
                || providerModule != module) continue;
            if (span)
            {
                if (!Primitive(body.Signature.ReturnType, PrimitiveTypeCode.Boolean)
                    || !IsSpan(args[format], "System.ReadOnlySpan", PrimitiveTypeCode.Char)
                    || !IsSpan(args[format + 2], "System.Span", destination)
                    || args[format + 3] is not { Kind: TypeKind.ByRef, Element: { } count }
                    || !Primitive(count, PrimitiveTypeCode.Int32)) continue;
            }
            else if (!body.Signature.ReturnType.IsString || !args[format].IsString)
                continue;
            _integerFormats.Add(key, body);
            Reach(body);
            DrainIfIdle();
            return body;
        }
        throw new NotSupportedException($"Missing validated CoreLib System.Number.{name} overload");

        bool IsSpan(TypeDesc type, string expected, PrimitiveTypeCode element) =>
            type.Class is { } c && c.Module == module && GenericDefFullName(c) == expected
            && c.Context.TypeArgs is [var elem] && Primitive(elem, element);
        static bool Primitive(TypeDesc type, PrimitiveTypeCode expected) =>
            type.Kind == TypeKind.Primitive && type.Primitive == expected;
    }
}
