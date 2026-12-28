using System.Diagnostics.CodeAnalysis;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // NodeIdentities names the original ECMA declaration separately from
    // its instantiation. The loader has verified the module's SHA256 and MVID.
    // Use the definition handle even for overloads with identical names.
    internal bool TryResolveIlcOwner(Module module, TypeDefinitionHandle definition, string owner,
        [NotNullWhen(true)] out ClassInfo? concrete, out string reason)
    {
        concrete = null;
        if (!ValidIlcModule(module) || definition.IsNil
            || MetadataTokens.GetRowNumber(definition) > module.Reader.TypeDefinitions.Count)
        {
            reason = "invalid";
            return false;
        }

        var prefix = IlcDefinition(module, definition).Name;
        if (!owner.StartsWith(prefix, StringComparison.Ordinal))
        {
            reason = "mismatch";
            return false;
        }
        int arity = module.Reader.GetTypeDefinition(definition).GetGenericParameters().Count;
        var rest = owner.AsSpan(prefix.Length);
        if (rest.IsEmpty)
        {
            if (arity != 0)
            {
                reason = "open";
                return false;
            }
            if (!module.ClassMap.TryGetValue(definition, out concrete))
            {
                reason = "unresolved";
                return false;
            }
        }
        else
        {
            if (arity == 0 || rest.Length < 3 || rest[0] != '[' || rest[^1] != ']')
            {
                reason = "mismatch";
                return false;
            }
            var reader = new IlcTypeReader(this, rest[1..^1]);
            if (!reader.TryArguments(arity, out var args, out reason))
                return false;
            if (!module.GenericTemplates.Contains(definition))
            {
                reason = "unresolved";
                return false;
            }
            concrete = Instantiate(module, definition, args);
        }
        reason = "";
        return true;
    }

    internal bool TryResolveIlcMethod(Module module, MethodDefinitionHandle definition,
        string owner, string arguments, [NotNullWhen(true)] out MethodInfo? method, out string reason)
    {
        method = null;
        if (!ValidIlcModule(module) || definition.IsNil
            || MetadataTokens.GetRowNumber(definition) > module.Reader.MethodDefinitions.Count)
        {
            reason = "invalid";
            return false;
        }
        var row = module.Reader.GetMethodDefinition(definition);
        var reader = new IlcTypeReader(this, arguments);
        if (!reader.TryArguments(row.GetGenericParameters().Count, out var args, out reason)
            || !TryResolveIlcOwner(module, row.GetDeclaringType(), owner, out var type, out reason))
            return false;

        EnsureCompleted(type);
        if (args.Length == 0 && IsMethodShell(type) && !type.MethodByTemplate.ContainsKey(definition))
            AddShellMethod(type, definition, row, module.Reader.GetString(row.Name));
        var target = args.Length == 0 ? MethodOf(type, definition)
            : InstantiateMethodOnClass(type, module, definition, args);
        if (target is null)
        {
            reason = "unresolved";
            return false;
        }
        if (target.Module != module || target.Handle != definition || target.DeclaringClass != type
            || target.Context.MethodArgs.Length != args.Length)
        {
            reason = "mismatch";
            return false;
        }
        for (int i = 0; i < args.Length; i++)
            if (!SameTypeArg(args[i], target.Context.MethodArgs[i]))
            {
                reason = "mismatch";
                return false;
            }
        method = target;
        return true;
    }

    private bool ValidIlcModule(Module module) =>
        (uint)module.Index < (uint)Modules.Count && ReferenceEquals(Modules[module.Index], module);

    // A positive result is evidence for this *existing* closed identity
    // only. Never turn one __Canon body into a Cartesian product of possible
    // callers. Validate the module and definition token before asking.
    internal bool IlcMethodMatches(MethodInfo method, string canonicalOwner, string canonicalArguments) =>
        IlcMethodMatches(method, canonicalOwner, canonicalArguments, out _);

    internal bool IlcMethodMatches(MethodInfo method, string canonicalOwner, string canonicalArguments, out string reason)
    {
        var type = method.DeclaringClass;
        if (method.IsSynthetic || method.Handle.IsNil || method.Module != type.Module || !ValidIlcModule(type.Module))
        {
            reason = "unsupported";
            return false;
        }
        var definition = method.Module.Reader.GetMethodDefinition(method.Handle);
        if (definition.GetDeclaringType() != type.Handle)
        {
            reason = "mismatch";
            return false;
        }
        if (definition.GetGenericParameters().Count != method.Context.MethodArgs.Length
            || canonicalArguments.Length == 0 && method.Context.MethodArgs.Length != 0)
        {
            reason = "open";
            return false;
        }
        return IlcMatches(type, method.Context.MethodArgs, canonicalOwner, canonicalArguments, out reason);
    }

    internal bool IlcTypeMatches(ClassInfo type, string canonicalOwner) =>
        IlcTypeMatches(type, canonicalOwner, out _);

    internal bool IlcTypeMatches(ClassInfo type, string canonicalOwner, out string reason) =>
        IlcMatches(type, Array.Empty<TypeDesc>(), canonicalOwner, "", out reason);

    private const string IlcCanon = "[System.Private.CoreLib]System.__Canon";
    private const string IlcUniversal = "[System.Private.CoreLib]System.__UniversalCanon";

    private bool IlcMatches(ClassInfo type, TypeDesc[] arguments, string owner, string methodArguments,
        out string reason)
    {
        // The .NET 11 compiler uses SharedGenericsMode.CanonicalReferenceTypes.
        // Its CompilerTypeSystemContext explicitly disables universal sharing.
        if (HasIlcMarker(owner, IlcUniversal) || HasIlcMarker(methodArguments, IlcUniversal))
        {
            reason = "universal-canonical";
            return false;
        }
        if (type.Handle.IsNil || !ValidIlcModule(type.Module))
        {
            reason = "unsupported";
            return false;
        }
        // Test before erasing reference arguments. A List<width-placeholder>
        // and an actual List<int> would otherwise both compare as __Canon.
        if (!IlcArgumentsAreClosed(type.Context.TypeArgs, out reason)
            || !IlcArgumentsAreClosed(arguments, out reason))
            return false;
        var declaration = IlcDefinition(type.Module, type.Handle);
        if (declaration.Arity != type.Context.TypeArgs.Length || declaration.Arity != 0 && owner == declaration.Name)
        {
            reason = "open";
            return false;
        }
        // GetCanonMethodTarget projects the declaring and method
        // instantiations in the same operation. A mixed projection is not
        // a match, even if each list could match on its own.
        bool specific = HasIlcMarker(owner, IlcCanon) || HasIlcMarker(methodArguments, IlcCanon);
        var match = new IlcNameMatcher(this, specific);
        if (!match.Matches(type, arguments, owner, methodArguments))
        {
            reason = "mismatch";
            return false;
        }
        return true;
    }

    private static bool HasIlcMarker(string text, string marker)
    {
        int at = text.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return false;
        int end = at + marker.Length;
        return end == text.Length || text[end] is ']' or '[' or ',' or '*' or '&';
    }

    private static bool IlcArgumentsAreClosed(TypeDesc[] arguments, out string reason)
    {
        foreach (var argument in arguments)
        {
            var type = argument;
            while (type.Kind is TypeKind.SZArray or TypeKind.MDArray or TypeKind.Pointer && !type.IsFunctionPointer)
                type = type.Element!;
            if (type.IsCanonPlaceholder || type.CanonAnyIndex >= 0)
            {
                reason = "placeholder";
                return false;
            }
            if (type.Kind is TypeKind.Template or TypeKind.GenericVar)
            {
                reason = "open";
                return false;
            }
            if (type.Kind is TypeKind.External or TypeKind.ExternalGeneric)
            {
                reason = "unresolved";
                return false;
            }
            if (type.Kind is TypeKind.ByRef or TypeKind.Pointer || argument.Kind == TypeKind.Pointer
                || argument.IsVoid || type.Class is { Handle.IsNil: true })
            {
                reason = "unsupported";
                return false;
            }
            if (type.Class is { } cls && !IlcArgumentsAreClosed(cls.Context.TypeArgs, out reason))
                return false;
        }
        reason = "";
        return true;
    }

    // Encode the original IL identity, not ClassInfo.CppName or a backend
    // representation (e.g. a reference type mapped to a native value wrapper).
    private readonly Dictionary<(Module, TypeDefinitionHandle), (string Name, int Arity, bool Value)> _ilcDefinitions = new();

    private (string Name, int Arity, bool Value) IlcDefinition(Module module, TypeDefinitionHandle handle)
    {
        if (_ilcDefinitions.TryGetValue((module, handle), out var identity)) return identity;
        var reader = module.Reader;
        var row = reader.GetTypeDefinition(handle);
        string name = MetadataDefinitionName(module, handle);
        // User structs usually reference the System.Runtime facade.
        // System.Enum derives from ValueType but is itself a reference type.
        var parent = RawTypeIdentity.FromType(reader, row.BaseType, module.AssemblyName);
        bool value = name != "System.Enum" && SerializedCoreLibAssembly(parent.Assembly)
            && parent.Name is "System.ValueType" or "System.Enum";
        return _ilcDefinitions[(module, handle)] = ("[" + module.AssemblyName + "]" + name,
            row.GetGenericParameters().Count, value);
    }

    // Consume the ILC spelling without allocating strings for every candidate.
    // Specific form uses RuntimeDeterminedCanonicalizationAlgorithm.ConvertToCanon:
    // reference and array arguments collapse, nested value arguments recurse.
    private ref struct IlcNameMatcher(Compilation compilation, bool specific)
    {
        private ReadOnlySpan<char> _text;

        internal bool Matches(ClassInfo owner, TypeDesc[] arguments, string name, string methodArguments)
        {
            _text = name;
            if (!MatchClass(owner, argument: false) || !_text.IsEmpty) return false;
            _text = methodArguments;
            return MatchArguments(arguments) && _text.IsEmpty;
        }

        private bool Take(ReadOnlySpan<char> part)
        {
            if (!_text.StartsWith(part, StringComparison.Ordinal)) return false;
            _text = _text[part.Length..];
            return true;
        }

        private bool MatchArguments(TypeDesc[] arguments)
        {
            for (int i = 0; i < arguments.Length; i++)
                if (i != 0 && !Take(",") || !MatchType(arguments[i])) return false;
            return true;
        }

        private bool MatchClass(ClassInfo cls, bool argument)
        {
            var definition = compilation.IlcDefinition(cls.Module, cls.Handle);
            if (specific && argument && !definition.Value) return Take(IlcCanon);
            return Take(definition.Name) && (definition.Arity == 0
                || Take("[") && MatchArguments(cls.Context.TypeArgs) && Take("]"));
        }

        private bool MatchType(TypeDesc type)
        {
            switch (type.Kind)
            {
                case TypeKind.Class:
                    return MatchClass(type.Class!, argument: true);
                case TypeKind.Primitive:
                    if (specific && type.Primitive is PrimitiveTypeCode.Object or PrimitiveTypeCode.String)
                        return Take(IlcCanon);
                    return Take("[System.Private.CoreLib]System.") && Take(type.Primitive.ToString());
                case TypeKind.Pointer:
                    return MatchType(type.Element!) && Take("*");
                case TypeKind.SZArray:
                    return specific ? Take(IlcCanon) : MatchType(type.Element!) && Take("[]");
                case TypeKind.MDArray:
                    if (specific) return Take(IlcCanon);
                    if (!MatchType(type.Element!) || !Take("[")) return false;
                    if (type.Rank == 1) return Take("*]");
                    for (int i = 1; i < type.Rank; i++)
                        if (!Take(",")) return false;
                    return Take("]");
                default:
                    return false;
            }
        }
    }

    // The observer records arguments as [assembly]definition[args], with
    // comma-separated arguments and CLI array suffixes. A canonical or open
    // argument describes a group. It is not an instantiation of System.Object.
    private ref struct IlcTypeReader
    {
        private readonly Compilation _compilation;
        private ReadOnlySpan<char> _text;
        private string _failure;

        internal IlcTypeReader(Compilation compilation, ReadOnlySpan<char> text)
        {
            _compilation = compilation;
            _text = text;
            _failure = "invalid";
        }

        internal bool TryArguments(int count, out TypeDesc[] args, out string reason)
        {
            args = Array.Empty<TypeDesc>();
            if (count == 0)
            {
                reason = _text.IsEmpty ? "" : "mismatch";
                return _text.IsEmpty;
            }
            if (_text.IsEmpty)
            {
                reason = "open";
                return false;
            }
            var result = ReadArguments(count, 0);
            if (result is null || !_text.IsEmpty)
            {
                reason = result is null ? _failure : "mismatch";
                return false;
            }
            args = result;
            reason = "";
            return true;
        }

        private bool Take(char token)
        {
            if (_text.IsEmpty || _text[0] != token) return false;
            _text = _text[1..];
            return true;
        }

        private TypeDesc[]? ReadArguments(int count, int depth)
        {
            var result = new TypeDesc[count];
            for (int i = 0; i < count; i++)
            {
                if (i > 0 && !Take(','))
                {
                    _failure = "mismatch";
                    return null;
                }
                var argument = ReadType(depth);
                if (argument is null) return null;
                if (argument.IsVoid || argument.Kind is TypeKind.Pointer or TypeKind.ByRef)
                {
                    _failure = "unsupported";
                    return null;
                }
                result[i] = argument;
            }
            return result;
        }

        private TypeDesc? Fail(string reason)
        {
            _failure = reason;
            return null;
        }

        private TypeDesc? ReadType(int depth)
        {
            if (depth >= 64) return Fail("unsupported");
            if (_text.StartsWith("!")) return Fail("open");
            if (_text.StartsWith("fnptr:") || _text.StartsWith("[<synthetic>]"))
                return Fail("unsupported");
            if (!Take('[')) return null;
            int end = _text.IndexOf(']');
            if (end < 1) return null;
            var scope = _text[..end];
            _text = _text[(end + 1)..];
            int length = _text.IndexOfAny("[],*&");
            if (length < 0) length = _text.Length;
            if (length == 0) return null;
            string name = _text[..length].ToString();
            _text = _text[length..];

            if (scope.SequenceEqual("System.Private.CoreLib"))
            {
                if (name == "System.__Canon") return Fail("canonical");
                if (name == "System.__UniversalCanon") return Fail("universal-canonical");
            }
            Module? module = null;
            foreach (var candidate in _compilation.Modules)
            {
                if (!scope.SequenceEqual(candidate.AssemblyName)) continue;
                if (module != null) return Fail("mismatch");
                module = candidate;
            }
            if (module is null || _compilation.RawMetadataDefinition(module, name) is not { } handle)
                return Fail("unresolved");
            int arity = module.Reader.GetTypeDefinition(handle).GetGenericParameters().Count;
            TypeDesc type;
            if (arity > 0)
            {
                if (!Take('[')) return Fail("open");
                var args = ReadArguments(arity, depth + 1);
                if (args == null || !Take(']')) return null;
                if (!module.GenericTemplates.Contains(handle)) return Fail("unresolved");
                type = TypeDesc.MakeClass(_compilation.Instantiate(module, handle, args));
            }
            else
            {
                if (!module.ClassMap.TryGetValue(handle, out var cls)) return Fail("unresolved");
                type = module.AssemblyName is "System.Private.CoreLib" or "mscorlib"
                    ? name == "System.Void" ? TypeDesc.MakePrimitive(PrimitiveTypeCode.Void)
                    : WellKnownPrimitive(name) ?? TypeDesc.MakeClass(cls)
                    : TypeDesc.MakeClass(cls);
            }

            while (!_text.IsEmpty && _text[0] is '[' or '*' or '&')
            {
                if (++depth > 64) return Fail("unsupported");
                if (Take('*')) type = TypeDesc.MakePointer(type);
                else if (Take('&')) return TypeDesc.MakeByRef(type);
                else
                {
                    if (type.IsVoid || !Take('[')) return null;
                    if (Take(']'))
                        type = TypeDesc.MakeSZArray(type);
                    else
                    {
                        int rank = 1;
                        if (!Take('*'))
                        {
                            if (!Take(',')) return null;
                            rank++;
                            while (Take(',')) rank++;
                        }
                        if (rank > 32 || !Take(']')) return null;
                        type = TypeDesc.MakeMDArray(type, rank);
                    }
                }
            }
            return type;
        }
    }
}
