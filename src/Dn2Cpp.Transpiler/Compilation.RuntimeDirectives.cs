using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly IReadOnlyList<RuntimeDirectiveFile> _runtimeDirectives;

    private void SeedRuntimeDirectives()
    {
        if (_runtimeDirectives.Count == 0)
            return;
        var rooted = new HashSet<ClassInfo>();
        foreach (var file in _runtimeDirectives)
        foreach (var assembly in file.Assemblies)
        {
            var source = Modules.SingleOrDefault(m =>
                string.Equals(m.AssemblyName, assembly.Name, StringComparison.OrdinalIgnoreCase));
            // The closed load set may omit a forwarder-only framework facade.
            // QualifiedScope will resolve its forwarded types against target modules.
            bool facade = assembly.Name is "netstandard" or "System.Runtime" or "mscorlib";
            if (source == null && (!facade || assembly.Dynamic))
                throw Error($"assembly '{assembly.Name}' is not loaded");
            var caller = source ?? FindClassByFullName("System.Object")!.Module;
            NoteEmbeddedOwnerUse(caller.Index);
            if (assembly.Dynamic)
            {
                foreach (var handle in caller.Reader.TypeDefinitions)
                {
                    var def = caller.Reader.GetTypeDefinition(handle);
                    if (caller.Reader.StringComparer.Equals(def.Name, "<Module>"))
                        continue;
                    RootAll(GetTypeDescForDefinition(caller, handle));
                }
            }
            foreach (var spec in assembly.Types)
            {
                var type = Resolve(spec.Name, topLevel: true);
                if (spec.Dynamic)
                    RootAll(type);
                if (spec.Methods.Length == 0)
                    continue;
                var cls = OwnerClass(type)
                    ?? throw Error($"'{spec.Text}' requires a concrete method owner");
                cls.EnsureMembers();
                NoteRuntimeDirectiveOwner(cls);
                foreach (var method in spec.Methods)
                {
                    var args = method.Arguments.Select(a => Resolve(a)).ToArray();
                    var parameters = method.Parameters.Select(a => Resolve(a)).ToArray();
                    bool found = false;
                    foreach (var declaration in LookupMethods(cls))
                    {
                        if (declaration.Handle.IsNil || declaration.Name != method.Name
                            || GenericParameterCount(declaration) != args.Length)
                            continue;
                        var definition = declaration.Module.Reader.GetMethodDefinition(declaration.Handle);
                        if (parameters.Length > 0)
                        {
                            var signature = args.Length == 0 ? declaration.Signature
                                : definition.DecodeSignature(SigProvider, new GenericContext(cls.Context.TypeArgs, args));
                            if (parameters.Length != signature.ParameterTypes.Length
                                || parameters.Where((p, i) => !BinderSame(p, signature.ParameterTypes[i])).Any())
                                continue;
                        }
                        found = true;
                        var target = declaration;
                        if (args.Length != 0)
                        {
                            // RdXmlRootProvider matches the definition and substituted
                            // signature. A match is not a MakeGenericMethod constraint
                            // proof. Keep the definition for validation, without ever
                            // minting an invoker or a closed row for an invalid tuple.
                            if (_reflectionListedDefinitions.Add((cls, declaration.Handle)))
                                KeepReflectionBaseChain(declaration);
                            bool? valid = GenericArgumentsAdmit(declaration.Module, definition.GetGenericParameters(),
                                cls.Context.TypeArgs, args);
                            if (valid == null)
                                throw Error($"cannot prove constraints for '{spec.Text}.{method.Name}'");
                            if (!valid.Value)
                            {
                                Console.Error.WriteLine($"warning: {file.FileName}: '{spec.Text}.{method.Name}' arguments violate constraints. Retaining only the generic definition for this directive.");
                                continue;
                            }
                            target = InstantiateMethodOnClass(cls, declaration.Module, declaration.Handle, args);
                            NoteGenericParameterContracts(target.Module, target.Handle, args);
                            foreach (var argument in args)
                                NoteTypeIdentityClosure(argument, keepSeed: false);
                        }
                        ListReflectionRow(target);
                        InvokeTarget(target);
                    }
                    if (!found)
                        throw Error($"no matching method '{spec.Text}.{method.Name}' with {args.Length} generic arguments and {parameters.Length} parameter filters");
                }
            }

            NotSupportedException Error(string message) =>
                new($"{file.FileName}: runtime directives for {assembly.Name}: {message}.");

            TypeDesc Resolve(global::Dn2Cpp.ReflectionTypeName name, bool topLevel = false)
            {
                List<Module>? scope = null;
                if (topLevel && name.AssemblySimpleName == null)
                {
                    int dot = name.TopLevelName.LastIndexOf('.');
                    scope = QualifiedScope(assembly.Name, dot < 0 ? "" : name.TopLevelName[..dot],
                        name.TopLevelName[(dot + 1)..]);
                }
                var type = ResolveParsedTypeName(name, caller, scope, false, out string? reason, metadataType: true);
                return type ?? throw Error($"cannot resolve type '{name.DefinitionName}' in the target load set"
                    + (reason == null ? "" : " (" + reason + ")"));
            }

            void RootAll(TypeDesc type)
            {
                if (type.Kind == TypeKind.Template)
                {
                    var module = type.TemplateModule!;
                    var handle = type.TemplateHandle;
                    var arity = module.Reader.GetTypeDefinition(handle).GetGenericParameters().Count;
                    var tuple = Enumerable.Repeat(TypeDesc.MakePrimitive(PrimitiveTypeCode.Object), arity).ToArray();
                    var instance = StaticReflectionType(module, handle, tuple);
                    if (instance == null)
                        throw Error($"open type '{MethodCompiler.OpenDefBacktickName(module, handle)}' needs a constraint-compatible explicit instantiation");
                    type = TypeDesc.MakeClass(instance);
                }
                // NativeAOT RootingHelpers.RootType roots a non-definition
                // array's reflection identity and recursively roots its base type.
                // An array has no metadata TypeDef; its synthetic identity is
                // registered separately from the inherited System.Array members.
                if (type.Kind is TypeKind.SZArray or TypeKind.MDArray)
                {
                    NoteTypeIdentityClosure(type);
                    var arrayBase = FindClassByFullName("System.Array")
                        ?? throw Error("System.Array is not loaded");
                    RootAll(TypeDesc.MakeClass(arrayBase));
                    // The System.Array intrinsic reflection surface keeps
                    // named property and method rows separately from bodies.
                    ArrayPropertyRows(null, ReflectionApis.Everything | ReflectionApis.FlattenHierarchy);
                    NoteListedRows(SelectMembers(arrayBase, LookupMemberKind.Method, null,
                        ReflectionApis.Everything | ReflectionApis.FlattenHierarchy, null, -1,
                        inheritedOwner: true));
                    return;
                }
                if (OwnerClass(type) is not { } cls)
                    throw Error($"unsupported dynamic type '{type.Kind}'");
                foreach (var level in BaseChain(cls))
                {
                    if (!rooted.Add(level))
                        continue;
                    level.EnsureMembers();
                    NoteRuntimeDirectiveOwner(level);
                    ApplyPolicy(level, new PreservationReader.PreservePolicy { Kind = PreservationReader.PreserveKind.All });
                    foreach (var handle in level.Module.Reader.GetTypeDefinition(level.Handle).GetMethods())
                        if (level.Module.Reader.GetMethodDefinition(handle).GetGenericParameters().Count > 0
                            && _reflectionListedDefinitions.Add((level, handle)))
                            KeepReflectionBaseChain(GenericMethodDefinition(level, handle));
                }
            }
        }
    }

    private void NoteRuntimeDirectiveOwner(ClassInfo cls)
    {
        NoteTypeIdentityClosure(TypeDesc.MakeClass(cls));
        NoteForceEmit(cls);
        TrimNoteNamedClass(cls);
        _explicitReflectionKeep.Add(cls);
        NoteReflectionBoxed(cls);
    }
}
