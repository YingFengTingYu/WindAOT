using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace WindAOT.Evaluation.Mstat;

[Flags]
internal enum Canon { None = 0, Specific = 1, Universal = 2 }

// Full names retain identity. ILC's diagnostic names omit assembly qualifiers in
// type arguments, and omit namespaces as well in method arguments and parameters.
internal sealed record Shape(string Assembly, string Definition, string Full, string Display,
    string Namespaced, string Short, Canon Canon, ImmutableArray<Shape> Args = default)
{
    public static string Join(ImmutableArray<Shape> types, Func<Shape, string> format) =>
        string.Join(",", types.Select(format));

    public static Canon Forms(ImmutableArray<Shape> types)
    {
        var result = Canon.None;
        foreach (var item in types) result |= item.Canon;
        return result;
    }

    public Shape Wrap(string suffix) => new(Assembly, Definition + suffix, Full + suffix,
        Display + suffix, Namespaced + suffix, Short + suffix, Canon);

    public static string Signature(MethodSignature<Shape> sig) =>
        sig.ReturnType.Full + "(" + Join(sig.ParameterTypes, t => t.Full) + ")";
}

internal readonly record struct Context(ImmutableArray<Shape> Owner, ImmutableArray<Shape> Method);

internal sealed class Names(MetadataReader metadata) : ISignatureTypeProvider<Shape, Context>
{
    private const string Core = "System.Private.CoreLib";
    private readonly Dictionary<EntityHandle, Shape> _types = new();
    private readonly HashSet<EntityHandle> _decoding = new();

    private static string? Alias(string name) => name switch
    {
        "System.String" => "string", "System.Object" => "object", "System.Void" => "void",
        "System.Boolean" => "bool", "System.Char" => "char",
        "System.SByte" => "int8", "System.Byte" => "uint8", "System.Int16" => "int16",
        "System.UInt16" => "uint16", "System.Int32" => "int32", "System.UInt32" => "uint32",
        "System.Int64" => "int64", "System.UInt64" => "uint64", "System.IntPtr" => "native int",
        "System.UIntPtr" => "native uint", "System.Single" => "float32", "System.Double" => "float64",
        _ => null
    };

    private static Shape Named(string assembly, string fullName, string leaf)
    {
        string? alias = assembly == Core ? Alias(fullName) : null;
        string brief = assembly.StartsWith("System.Private", StringComparison.Ordinal)
            ? "S.P" + assembly["System.Private".Length..] : assembly;
        var canon = (assembly, fullName) switch
        {
            (Core, "System.__Canon") => Canon.Specific,
            (Core, "System.__UniversalCanon") => Canon.Universal,
            _ => Canon.None
        };
        return new(assembly, fullName, $"[{assembly}]{fullName}",
            alias ?? $"[{brief}]{fullName}", alias ?? fullName, alias ?? leaf, canon);
    }

    public string Assembly(EntityHandle handle)
    {
        if (handle.IsNil || handle.Kind != HandleKind.AssemblyReference)
            throw new InvalidDataException("Expected an AssemblyRef.");
        return metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)handle).Name);
    }

    public Shape Type(EntityHandle handle)
    {
        if (_types.TryGetValue(handle, out var known)) return known;
        if (handle.IsNil || _decoding.Count >= 128 || !_decoding.Add(handle))
            throw new InvalidDataException("Invalid or cyclic type in MSTAT.");
        Shape result;
        if (handle.Kind == HandleKind.TypeReference)
        {
            var reference = metadata.GetTypeReference((TypeReferenceHandle)handle);
            string name = metadata.GetString(reference.Name);
            var scope = reference.ResolutionScope;
            if (scope.Kind == HandleKind.TypeReference)
            {
                var parent = Type(scope);
                result = Named(parent.Assembly, parent.Definition + "+" + name, name);
            }
            else
            {
                string ns = metadata.GetString(reference.Namespace);
                result = Named(Assembly(scope), ns.Length == 0 ? name : ns + "." + name, name);
            }
        }
        else if (handle.Kind == HandleKind.TypeSpecification)
            result = metadata.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, default);
        else throw new InvalidDataException($"Unexpected MSTAT type handle {handle.Kind}.");
        _decoding.Remove(handle);
        _types.Add(handle, result);
        return result;
    }

    public Shape GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle h, byte k) =>
        throw new InvalidDataException("MSTAT type references must point outside the statistics assembly.");
    public Shape GetTypeFromReference(MetadataReader reader, TypeReferenceHandle h, byte k) => Type(h);
    public Shape GetTypeFromSpecification(MetadataReader reader, Context context, TypeSpecificationHandle h, byte k) => Type(h);
    public Shape GetPrimitiveType(PrimitiveTypeCode code) => Named(Core, "System." + code, code.ToString());
    public Shape GetPointerType(Shape type) => type.Wrap("*");
    public Shape GetByReferenceType(Shape type) => type.Wrap("&");
    public Shape GetSZArrayType(Shape type) => type.Wrap("[]");

    public Shape GetArrayType(Shape type, ArrayShape shape)
    {
        if (shape.Rank is < 1 or > 32) throw new InvalidDataException("Invalid array rank.");
        var array = type.Wrap(shape.Rank == 1 ? "[*]" : "[" + new string(',', shape.Rank - 1) + "]");
        if (shape.Sizes.IsEmpty && shape.LowerBounds.All(n => n == 0)) return array;
        return array with { Full = array.Full + $"{{{string.Join(',', shape.Sizes)}|{string.Join(',', shape.LowerBounds)}}}" };
    }

    private static Shape Variable(ImmutableArray<Shape> args, string prefix, int index)
    {
        if (!args.IsDefaultOrEmpty) return args[index];
        string name = prefix + index;
        return new("", name, name, name, name, name, Canon.None);
    }

    public Shape GetGenericMethodParameter(Context context, int index) => Variable(context.Method, "!!", index);
    public Shape GetGenericTypeParameter(Context context, int index) => Variable(context.Owner, "!", index);

    public Shape GetGenericInstantiation(Shape type, ImmutableArray<Shape> args)
    {
        string nsArgs = "<" + Shape.Join(args, t => t.Namespaced) + ">";
        return new(type.Assembly, type.Definition, type.Full + "[" + Shape.Join(args, t => t.Full) + "]",
            type.Display + nsArgs, type.Namespaced + nsArgs, type.Short + "<" + Shape.Join(args, t => t.Short) + ">",
            type.Canon | Shape.Forms(args), args);
    }

    public Shape GetFunctionPointerType(MethodSignature<Shape> sig)
    {
        string Render(Func<Shape, string> f) => "(*" + f(sig.ReturnType) + ")(" + Shape.Join(sig.ParameterTypes, f) + ")";
        string full = $"fnptr[{sig.Header.RawValue:x2},{sig.RequiredParameterCount}]" + Shape.Signature(sig);
        return new("", "fnptr", full, Render(t => t.Display), Render(t => t.Namespaced),
            Render(t => t.Short), sig.ReturnType.Canon | Shape.Forms(sig.ParameterTypes));
    }

    public Shape GetModifiedType(Shape modifier, Shape type, bool required) =>
        type with { Full = $"{(required ? "modreq" : "modopt")}({modifier.Full}){type.Full}" };
    public Shape GetPinnedType(Shape type) => type with { Full = "pinned " + type.Full };
}
