using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using Tokens = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// Typical definitions, including unreachable rows. A nominal key helps compare
// framework builds with different MVIDs. It cannot replace an exact token match.
// Use metadata only: the closure must be identical with the report disabled.
internal sealed class ClosureSignatures(Module module, ClosureNames names,
    RawAssemblyTypeResolver<Module> resolver,
    Func<string, string, IEnumerable<(Module, TypeDefinitionHandle)>> candidates)
    : ISignatureTypeProvider<string, object?>
{
    private readonly Dictionary<TypeReferenceHandle, (string Name, bool Resolved)> _references = new();
    private readonly HashSet<TypeSpecificationHandle> _specs = new();
    private readonly List<string> _flags = new();
    private static readonly Dictionary<PrimitiveTypeCode, string> Primitives =
        Enum.GetValues<PrimitiveTypeCode>().ToDictionary(code => code, code => "[System.Private.CoreLib]System." + code);

    internal static void Write(TextWriter output, IReadOnlyList<Module> modules, ClosureNames names)
    {
        var resolver = new RawAssemblyTypeResolver<Module>(modules.Select(m => (m, m.AssemblyName, m.Reader)));
        var index = new Dictionary<(string, string), List<(Module, TypeDefinitionHandle)>>();
        foreach (var module in modules)
        {
            var md = module.Reader;
            foreach (var h in md.TypeDefinitions)
            {
                var t = md.GetTypeDefinition(h);
                // The resolver finds nested types through their declaring type.
                if (!t.GetDeclaringType().IsNil) continue;
                var key = (md.GetString(t.Namespace), md.GetString(t.Name));
                if (!index.TryGetValue(key, out var list)) index.Add(key, list = new());
                list.Add((module, h));
            }
        }
        IEnumerable<(Module, TypeDefinitionHandle)> Candidates(string ns, string name) =>
            index.TryGetValue((ns, name), out var list) ? list : [];
        foreach (var input in modules)
            new ClosureSignatures(input, names, resolver, Candidates).WriteModule(output);
    }

    private static string Text(string value) => value.Replace("\\", "\\\\").Replace("\t", "\\t")
        .Replace("\r", "\\r").Replace("\n", "\\n");

    private void WriteModule(TextWriter output)
    {
        var md = module.Reader;
        string id = module.Index.ToString(CultureInfo.InvariantCulture);
        foreach (var h in md.TypeDefinitions)
        {
            var t = md.GetTypeDefinition(h);
            string owner = Text(names.Definition(module, h));
            Row(h, "type", default);
            foreach (var m in t.GetMethods()) Row(m, "method", md.GetMethodDefinition(m).Name);
            foreach (var f in t.GetFields()) Row(f, "field", md.GetFieldDefinition(f).Name);
            foreach (var p in t.GetProperties()) Row(p, "property", md.GetPropertyDefinition(p).Name);
            foreach (var e in t.GetEvents()) Row(e, "event", md.GetEventDefinition(e).Name);

            void Row(EntityHandle handle, string kind, StringHandle name)
            {
                _flags.Clear();
                string signature = "", arity = "", header = "";
                try
                {
                    switch (handle.Kind)
                    {
                        case HandleKind.MethodDefinition:
                            var method = md.GetMethodDefinition((MethodDefinitionHandle)handle);
                            if (method.RelativeVirtualAddress == 0) Flag("no-il");
                            if ((method.Attributes & System.Reflection.MethodAttributes.Abstract) != 0) Flag("abstract");
                            if ((method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0) Flag("pinvoke");
                            var sig = method.DecodeSignature(this, null);
                            arity = sig.GenericParameterCount.ToString(CultureInfo.InvariantCulture);
                            header = "0x" + sig.Header.RawValue.ToString("x2");
                            signature = Format(sig);
                            break;
                        case HandleKind.FieldDefinition:
                            var field = md.GetFieldDefinition((FieldDefinitionHandle)handle);
                            signature = field.DecodeSignature(this, null);
                            if (_flags.Contains("modreq") && HasVolatileModifier(md.GetBlobReader(field.Signature)))
                                Flag("volatile");
                            break;
                        case HandleKind.PropertyDefinition:
                            signature = Format(md.GetPropertyDefinition((PropertyDefinitionHandle)handle)
                                .DecodeSignature(this, null));
                            break;
                        case HandleKind.EventDefinition:
                            signature = TypeName(md.GetEventDefinition((EventDefinitionHandle)handle).Type);
                            break;
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or OverflowException)
                {
                    // An unused malformed signature must not prevent comparing the rest.
                    signature = "";
                    Flag("signature-error=" + ex.GetType().Name);
                }
                output.WriteLine($"{id}\t{Tokens.GetToken(handle):x8}\t{kind}\t{owner}\t{Text(md.GetString(name))}\t{arity}\t{Text(signature)}\t{header}\t{string.Join(',', _flags)}");
            }
        }
    }

    private void Flag(string flag)
    {
        if (!_flags.Contains(flag)) _flags.Add(flag);
    }

    private static string Format(MethodSignature<string> signature) =>
        signature.ReturnType + "(" + string.Join(",", signature.ParameterTypes) + ")";

    private string TypeName(EntityHandle handle) => handle.Kind switch
    {
        HandleKind.TypeDefinition => GetTypeFromDefinition(module.Reader, (TypeDefinitionHandle)handle, 0),
        HandleKind.TypeReference => GetTypeFromReference(module.Reader, (TypeReferenceHandle)handle, 0),
        HandleKind.TypeSpecification => GetTypeFromSpecification(module.Reader, null, (TypeSpecificationHandle)handle, 0),
        _ => throw new BadImageFormatException()
    };

    // A modreq on a nested function pointer parameter does not make the field volatile.
    private bool HasVolatileModifier(BlobReader reader)
    {
        reader.ReadSignatureHeader();
        SignatureTypeCode code;
        while ((code = reader.ReadSignatureTypeCode()) is SignatureTypeCode.OptionalModifier or SignatureTypeCode.RequiredModifier)
        {
            var token = reader.ReadTypeHandle();
            if (code == SignatureTypeCode.RequiredModifier &&
                TypeName(token).EndsWith("]System.Runtime.CompilerServices.IsVolatile", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => Primitives[typeCode];

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
        "[" + module.AssemblyName + "]" + names.Definition(module, handle);

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        if (!_references.TryGetValue(handle, out var type))
        {
            // ResolveType and FromType both walk the enclosing TypeRef chain.
            var scope = reader.GetTypeReference(handle).ResolutionScope;
            for (int n = 1; scope.Kind == HandleKind.TypeReference; n++)
            {
                if (n >= reader.TypeReferences.Count) throw new BadImageFormatException();
                scope = reader.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope;
            }
            if (resolver.ResolveType(module, handle, candidates, checkReferences: true) is { } target)
                type = ("[" + target.Module.AssemblyName + "]" + names.Definition(target.Module, target.Type), true);
            else
            {
                var raw = RawTypeIdentity.FromType(reader, handle, module.AssemblyName);
                type = ("[" + raw.Assembly + "]" + raw.Name, false);
            }
            _references.Add(handle, type);
        }
        if (!type.Resolved) Flag("unresolved");
        return type.Name;
    }

    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext,
        TypeSpecificationHandle handle, byte rawTypeKind)
    {
        if (!_specs.Add(handle)) throw new BadImageFormatException();
        try { return reader.GetTypeSpecification(handle).DecodeSignature(this, null); }
        finally { _specs.Remove(handle); }
    }

    public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
    public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
        genericType + "[" + string.Join(",", typeArguments) + "]";
    public string GetByReferenceType(string elementType) => elementType + "&";
    public string GetPointerType(string elementType) => elementType + "*";
    public string GetSZArrayType(string elementType) => elementType + "[]";
    public string GetArrayType(string elementType, ArrayShape shape)
    {
        if (shape.Rank is < 1 or > 32) throw new BadImageFormatException();
        if (!shape.Sizes.IsEmpty || shape.LowerBounds.Length != shape.Rank || shape.LowerBounds.Any(bound => bound != 0))
            Flag("embedded-signature");
        return elementType + (shape.Rank == 1 ? "[*]" : "[" + new string(',', shape.Rank - 1) + "]");
    }

    public string GetFunctionPointerType(MethodSignature<string> signature)
    {
        Flag("fnptr");
        Flag("fnptr-header=0x" + signature.Header.RawValue.ToString("x2"));
        if (signature.Header.CallingConvention != SignatureCallingConvention.Default) Flag("embedded-signature");
        return "fnptr:" + Format(signature);
    }

    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired)
    {
        Flag("embedded-signature");
        Flag(isRequired ? "modreq" : "modopt");
        return unmodifiedType;
    }

    public string GetPinnedType(string elementType) { Flag("pinned"); return elementType; }
}
