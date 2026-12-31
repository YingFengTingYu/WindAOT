using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private TypeNameSnapshot? _originalTypeNames;
    internal string? FrameworkScopePath(string name) => _bclResourcePaths?.GetValueOrDefault(name);
    private bool _hasInvalidInitializers;
    internal readonly record struct TypeLoadError(Module Module, TypeDefinitionHandle Handle, bool IsEnum,
        bool ExplicitGenericLayout = false);

    // ECMA-335 I.9.5. An invalid generic layout can also be inherited by a
    // non-generic receiver. Consult declarations without expanding the
    // offending hierarchy or allocating a runtime type for the bad operand.
    private HashSet<(Module, TypeDefinitionHandle)>? _explicitGenericLayouts;
    private readonly Dictionary<(Module, TypeDefinitionHandle), TypeLoadError?> _layoutErrors = new();

    private bool RejectInvalidLayoutImport(MethodInfo caller, EntityHandle operand, int offset)
    {
        var module = caller.Module;
        var owner = operand.Kind switch
        {
            HandleKind.TypeSpecification or HandleKind.TypeDefinition or HandleKind.TypeReference =>
                TypeDefinitionOf(module, operand),
            HandleKind.FieldDefinition =>
                (module, module.Reader.GetFieldDefinition((FieldDefinitionHandle)operand).GetDeclaringType()),
            _ => DeclaringDefinitionOf(module, operand),
        };
        if (owner is not { } type || InvalidLayout(type.Module, type.Handle) is not { } error)
            return false;
        if ((_methodTypeLoadErrors ??= new()).TryAdd(caller, error))
            Console.Error.WriteLine($"dn2cpp: warning: {caller.DeclaringClass.FullName}.{caller.Name} will throw " +
                $"TypeLoadException on entry (IL_{offset:x4}, generic type with explicit layout)");
        return true;

        TypeLoadError? InvalidLayout(Module source, TypeDefinitionHandle handle)
        {
            var key = (source, handle);
            if (_layoutErrors.TryGetValue(key, out var known))
                return known;
            if (_explicitGenericLayouts!.Contains(key))
                return _layoutErrors[key] = new TypeLoadError(source, handle, false, ExplicitGenericLayout: true);
            _layoutErrors[key] = null;
            var parent = source.Reader.GetTypeDefinition(handle).BaseType;
            return _layoutErrors[key] = !parent.IsNil && TypeDefinitionOf(source, parent) is { } ancestor
                ? InvalidLayout(ancestor.Module, ancestor.Handle) : null;
        }
    }

    private Dictionary<MethodInfo, TypeLoadError>? _methodTypeLoadErrors;
    private Dictionary<(Module, TypeDefinitionHandle), TypeLoadError?>? _declarationLoadErrors;
    internal bool HasMethodTypeLoadErrors => _methodTypeLoadErrors is not null;

    private Dictionary<MethodInfo, (int Offset, string Signature)>? _missingMethods;
    internal bool HasMissingMethods => _missingMethods is not null;
    internal (int Offset, string Signature)? MissingMethod(MethodInfo method) =>
        _missingMethods is not null && _missingMethods.TryGetValue(method, out var error) ? error : null;

    private bool NoteMissingInterfaceMethod(MethodInfo caller, EntityHandle handle, MethodInfo target, int offset)
    {
        var owner = target.DeclaringClass;
        if (handle.Kind != HandleKind.MemberReference || owner.GenericArity != 0
            || owner.Module == caller.Module || !IsUserModule(owner.Module) || !IsUserModule(caller.Module)
            || owner.Handle.IsNil || target.IsStatic || target.Handle.IsNil)
            return false;
        var reference = (MemberReferenceHandle)handle;
        var member = caller.Module.Reader.GetMemberReference(reference);
        if (member.Parent.Kind != HandleKind.TypeReference
            || ResolveTypeRef(caller.Module, (TypeReferenceHandle)member.Parent)?.Class != owner)
            return false;
        var actual = target.Signature;
        var expected = member.DecodeMethodSignature(SigProvider, caller.Context);
        if (SameTypeArg(actual.ReturnType, expected.ReturnType) && SameParameterTypes(actual, expected))
            return false;
        var signature = MethodReferenceBinding.MissingOverload(caller.Module.Reader, reference, owner.Module.Reader, owner.Handle);
        return signature is not null && NoteMissingMethod(caller, offset, signature);
    }

    private bool NoteMissingMethod(MethodInfo caller, int offset, string signature)
    {
        if ((_missingMethods ??= new()).TryAdd(caller, (offset, signature)))
            Console.Error.WriteLine($"dn2cpp: warning: {caller.DeclaringClass.FullName}.{caller.Name} will throw " +
                $"MissingMethodException on entry (IL_{offset:x4}, missing '{signature}')");
        return true;
    }

    // MemberRef tokens are module-local. A definition's static bit does
    // not vary with its type arguments, but the storage symbol can.
    private HashSet<(Module, EntityHandle)>? _instanceStaticOperands;
    private Dictionary<MethodInfo, (int Offset, string Name, string Expected, string Actual)>? _missingFields;
    internal bool HasMissingFields => _missingFields is not null;
    internal (int Offset, string Name, string Expected, string Actual)? MissingField(MethodInfo method) =>
        _missingFields is not null && _missingFields.TryGetValue(method, out var error) ? error : null;

    // ldfld/ldflda/stfld may legally refer to a static field. Before accepting a
    // replacement assembly, compare its declaration with the caller's original
    // field signature. Equal native widths do not establish field identity.
    private bool NoteMissingStaticField(MethodInfo caller, EntityHandle handle, FieldInfo field, int offset)
    {
        var owner = field.DeclaringClass;
        if (handle.Kind != HandleKind.MemberReference || owner.Module == caller.Module
            || !IsUserModule(owner.Module) || !IsUserModule(caller.Module)
            || owner.Handle.IsNil || field.Handle.IsNil)
            return false;
        var member = caller.Module.Reader.GetMemberReference((MemberReferenceHandle)handle);
        var definition = owner.Module.Reader.GetFieldDefinition(field.Handle);
        var expected = member.DecodeFieldSignature(RawSignatureProvider.Definition, null);
        var actual = definition.DecodeSignature(RawSignatureProvider.Definition, null);
        if (expected == actual)
            return false;
        // A forwarded type can have different assembly scopes at the two
        // sites. Check the resolved type as well as the unscoped declaration.
        // Comparing only closed types would lose the distinction between !0
        // and a concrete field type on one particular instantiation.
        if (member.DecodeFieldSignature(RawSignatureProvider.ILLink, null)
                == definition.DecodeSignature(RawSignatureProvider.ILLink, null)
            && SameTypeArg(member.DecodeFieldSignature(SigProvider, owner.Context), field.Type))
            return false;
        string name = RawSignatureProvider.TypeDefinitionName(owner.Module.Reader, owner.Handle) + "." + field.Name;
        // A field of the expected type might still exist under the same
        // name on the owner or a base. Do not fabricate a missing-field stub.
        for (ClassInfo? type = owner; type is not null; type = type.BaseClass)
            if (EnsureShape(type).Fields.Any(f => f != field && f.Name == field.Name))
                throw new NotSupportedException($"Cannot uniquely bind field '{expected} {name}'");
        if ((_missingFields ??= new()).TryAdd(caller, (offset, name, expected, actual)))
            Console.Error.WriteLine($"dn2cpp: warning: {caller.DeclaringClass.FullName}.{caller.Name} will throw " +
                $"MissingFieldException on entry (IL_{offset:x4}, missing '{expected} {name}', found '{actual}')");
        return true;
    }

    internal TypeNameSnapshot OriginalTypeNames()
    {
        if (_originalTypeNames is not null)
            return _originalTypeNames;
        var names = TryPreservationTypeNames() ?? TypeNameSnapshot.Capture(Modules.Select(module =>
            (module.AssemblyName, OriginalAssemblyPaths[module.Index])).ToArray(), _bclResourcePaths);
        foreach (var module in Modules)
        {
            names.AddMissing(module.AssemblyName, OriginalAssemblyPaths[module.Index]);
            if (names.TryGet(module.AssemblyName, out var source) && source.HasInvalidInitializer)
                _hasInvalidInitializers = true;
        }
        return _originalTypeNames = names;
    }

    internal bool ContainsInvalidInitializers()
    {
        // The patch converter uses reachability without emitting native method bodies
        // or a type-name registry. It needs neither import guards nor a name snapshot.
        if (_hotUpdatePosture && !_hotUpdateBase)
            return false;
        _ = OriginalTypeNames();
        return _hasInvalidInitializers;
    }

    internal TypeLoadError? InvalidTypeLoad(MethodInfo method) =>
        _methodTypeLoadErrors is not null && _methodTypeLoadErrors.TryGetValue(method, out var error) ? error : null;

    private void NoteTypeLoad(MethodInfo method, TypeDesc? type)
    {
        if (type is null || !ContainsInvalidInitializers() || _methodTypeLoadErrors?.ContainsKey(method) == true)
            return;
        if (FindInvalidTypeLoad(type) is { } invalid)
        {
            (_methodTypeLoadErrors ??= new()).Add(method, invalid);
            NoteTypeIdentityClosure(type);
        }
    }

    // Parameter-dependent bases have no handle on an open definition. Their
    // concrete load failures still apply before its supplied arguments are read.
    internal (TypeLoadError Error, bool DeferredArgument)? InvalidOpenBase(string definitionName)
    {
        if (OpenGenericDefHandleByName(definitionName) is not { } owner)
            return null;
        var raw = owner.Module.Reader.GetTypeDefinition(owner.Handle).BaseType;
        if (raw.Kind != HandleKind.TypeSpecification)
            return null;
        var spec = owner.Module.Reader.GetTypeSpecification((TypeSpecificationHandle)raw);
        if (!spec.DecodeSignature(ParameterMentionProbe.Instance, null))
            return null;
        if (TypeDefinitionOf(owner.Module, raw) is { } parent
            && InvalidTypeDeclaration(parent.Module, parent.Handle) is { } invalid)
            return (invalid, false);
        var type = spec.DecodeSignature(new ReflectionDefinitionSignatureProvider(this), GenericContext.Empty);
        return FindInvalidTypeLoad(type) is { } argument ? (argument, true) : null;
    }

    // An approximate base loads its declaration and ancestor declarations. Its
    // type arguments are resolved when the loader later requests the exact base.
    private TypeLoadError? InvalidTypeDeclaration(Module module, TypeDefinitionHandle handle)
    {
        var key = (module, handle);
        var errors = _declarationLoadErrors ??= new();
        if (errors.TryGetValue(key, out var known))
            return known;
        errors[key] = null;
        var rawBase = module.Reader.GetTypeDefinition(handle).BaseType;
        var parent = rawBase.IsNil ? null : TypeDefinitionOf(module, rawBase);
        if (parent is { } inherited && InvalidTypeDeclaration(inherited.Module, inherited.Handle) is { } ancestor)
            return errors[key] = ancestor;
        if (OriginalTypeNames().TryGet(module.AssemblyName, out var source) && source.HasInvalidInitializer
            && source.Initializers.TryGetValue(TypeNameSnapshot.RawTypeDefKey(module.Reader, handle), out int bits)
            && (bits & TypeNameSnapshot.InvalidCctor) != 0)
        {
            bool isEnum = module.ClassMap.TryGetValue(handle, out var cls) && cls.IsEnum
                || parent is { } en && en.Module.AssemblyName == "System.Private.CoreLib"
                    && en.Module.ClassMap.TryGetValue(en.Handle, out var root) && root.FullName == "System.Enum";
            return errors[key] = new TypeLoadError(module, handle, isEnum);
        }
        return null;
    }

    private TypeLoadError? FindInvalidTypeLoad(TypeDesc type)
    {
        // After the declaration, import loads the supplied arguments in signature
        // order before constructing the exact base. C : Base<C> revisits C.
        var visited = new HashSet<ClassInfo>();
        var expandingBases = new HashSet<(Module, TypeDefinitionHandle)>();
        var provider = new ReflectionDefinitionSignatureProvider(this);
        TypeLoadError? Visit(TypeDesc current)
        {
            if (current.Element is { } element)
                return Visit(element);
            ClassInfo? cls = current.Class;
            if (cls is not null && !visited.Add(cls))
                return null;
            var (module, handle) = TemplateOrClassDef(current);
            if (module is null || handle.IsNil)
                return null;
            if (InvalidTypeDeclaration(module, handle) is { } declaration)
                return declaration;
            if (cls is not null)
                foreach (var argument in cls.Context.TypeArgs)
                    if (Visit(argument) is { } error)
                        return error;
            var rawBase = module.Reader.GetTypeDefinition(handle).BaseType;
            bool expandBase = !rawBase.IsNil && expandingBases.Add((module, handle));
            if (expandBase)
            {
                var context = cls?.Context ?? GenericContext.Empty;
                var parent = rawBase.Kind == HandleKind.TypeSpecification
                    ? module.Reader.GetTypeSpecification((TypeSpecificationHandle)rawBase).DecodeSignature(provider, context)
                    : ResolveTypeTokenForScan(module, rawBase, context);
                if (parent is not null && Visit(parent) is { } baseError)
                    return baseError;
                expandingBases.Remove((module, handle));
            }
            return null;
        }
        return Visit(type);
    }
}
