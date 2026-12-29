using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly Dictionary<Module, VersionedImports?> _versionedImports = new();
    private Dictionary<MethodInfo, (int Offset, string Name, string Assembly)>? _missingTypes;
    internal bool HasMissingTypes => _missingTypes is not null;
    internal (int Offset, string Name, string Assembly)? MissingType(MethodInfo method) =>
        _missingTypes is not null && _missingTypes.TryGetValue(method, out var error) ? error : null;

    private VersionedImports? ImportsFor(Module module)
    {
        if (_versionedImports.TryGetValue(module, out var cached)) return cached;
        VersionedImports? imports = null;
        if (IsUserModule(module))
        {
            var reader = module.Reader;
            foreach (var scope in reader.AssemblyReferences)
            {
                string name = reader.GetString(reader.GetAssemblyReference(scope).Name);
                if (IsFrameworkAssemblyName(name)) continue;
                Module? selected = null;
                foreach (var candidate in Modules)
                {
                    if (!candidate.AssemblyName.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (selected is not null) { selected = null; break; } // ambiguous provider
                    selected = candidate;
                }
                if (selected is null || selected == module || !MethodReferenceBinding.Upgraded(reader, scope, selected.Reader))
                    continue;
                // A definition removed by ILDiet would be a compiler error, not
                // a version mismatch. Only inspect the original selected PE.
                using var input = File.OpenRead(OriginalAssemblyPaths[selected.Index]);
                using var pe = new PEReader(input, PEStreamOptions.PrefetchMetadata);
                var original = pe.GetMetadataReader();
                if (original.GetAssemblyDefinition().Version != selected.Reader.GetAssemblyDefinition().Version
                    || !MethodReferenceBinding.Upgraded(reader, scope, original))
                    throw new InvalidDataException($"Assembly identity changed while importing {name}");
                (imports ??= new VersionedImports(reader)).Inspect(scope, original, selected.AssemblyName);
            }
        }
        return _versionedImports[module] = imports is { HasFailures: true } ? imports : null;
    }

    // Import failure precedes execution of the entire caller, including its own
    // EH regions. The first missing local has no instruction offset. A dead
    // method or an operand in a proven-dead arm does not admit a new stub.
    private bool NoteVersionedImport(MethodInfo method, MethodBodyBlock body,
        List<Instruction> code, BranchLiveness? liveness)
    {
        if (ImportsFor(method.Module) is not { } imports) return false;
        bool BadType(EntityHandle handle, int offset)
        {
            if (imports.MissingType(handle) is not { } type) return false;
            if ((_missingTypes ??= new()).TryAdd(method, (offset, type.Name, type.Assembly)))
                Console.Error.WriteLine($"dn2cpp: warning: {method.DeclaringClass.FullName}.{method.Name} will throw " +
                    $"TypeLoadException on entry (missing '[{type.Assembly}]{type.Name}')");
            return true;
        }
        if (!body.LocalSignature.IsNil && BadType(body.LocalSignature, -1)) return true;
        foreach (var region in body.ExceptionRegions)
            if (region.Kind == ExceptionRegionKind.Catch && BadType(region.CatchType, region.HandlerOffset)) return true;
        foreach (var instruction in code)
        {
            if (instruction.Token == 0 || (uint)instruction.Token >> 24 == 0x70
                || liveness is not null && !liveness.LiveAt(instruction.Offset)) continue;
            var handle = SRME.EntityHandle(instruction.Token);
            if (BadType(handle, instruction.Offset)) return true;
            if (handle.Kind == HandleKind.MemberReference
                && imports.Methods.TryGetValue((MemberReferenceHandle)handle, out string? missing))
                return NoteMissingMethod(method, instruction.Offset, missing);
        }
        return false;
    }

    // Only a newer, loaded application dependency can enter this path. Exported
    // types (including forwarders) may still resolve outside the provider. The
    // proof is deliberately restricted to directly scoped top-level TypeRefs.
    private sealed class VersionedImports(MetadataReader reader) : ISignatureTypeProvider<TypeReferenceHandle, object?>
    {
        private readonly Dictionary<TypeReferenceHandle, (string Name, string Assembly)> _types = new();
        private readonly Dictionary<EntityHandle, TypeReferenceHandle> _signatures = new();
        internal readonly Dictionary<MemberReferenceHandle, string> Methods = new();
        internal bool HasFailures => _types.Count != 0 || Methods.Count != 0;

        internal void Inspect(AssemblyReferenceHandle scope, MetadataReader provider, string assembly)
        {
            var definitions = new Dictionary<(string, string), TypeDefinitionHandle>();
            foreach (var handle in provider.TypeDefinitions)
            {
                var type = provider.GetTypeDefinition(handle);
                if (!type.IsNested)
                    definitions.Add((provider.GetString(type.Namespace), provider.GetString(type.Name)), handle);
            }
            foreach (var handle in provider.ExportedTypes)
            {
                var type = provider.GetExportedType(handle);
                definitions.TryAdd((provider.GetString(type.Namespace), provider.GetString(type.Name)), default);
            }
            var owners = new Dictionary<TypeReferenceHandle, TypeDefinitionHandle>();
            foreach (var handle in reader.TypeReferences)
            {
                var type = reader.GetTypeReference(handle);
                if (type.ResolutionScope != scope) continue;
                if (!definitions.TryGetValue((reader.GetString(type.Namespace), reader.GetString(type.Name)), out var owner))
                    _types.Add(handle, (RawSignatureProvider.TypeReferenceName(reader, handle), assembly));
                else if (!owner.IsNil)
                    owners.Add(handle, owner);
            }
            foreach (var handle in reader.MemberReferences)
            {
                var member = reader.GetMemberReference(handle);
                if (member.Parent.Kind == HandleKind.TypeReference
                    && owners.TryGetValue((TypeReferenceHandle)member.Parent, out var owner)
                    && MethodReferenceBinding.MissingOverload(reader, handle, provider, owner, original: true) is { } missing)
                    Methods.Add(handle, missing);
            }
        }

        internal (string Name, string Assembly)? MissingType(EntityHandle handle) =>
            _types.Count != 0 && _types.TryGetValue(Find(handle), out var error) ? error : null;

        private TypeReferenceHandle Find(EntityHandle handle)
        {
            if (_signatures.TryGetValue(handle, out var cached)) return cached;
            TypeReferenceHandle type = default;
            switch (handle.Kind)
            {
                case HandleKind.TypeReference:
                    type = GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0);
                    break;
                case HandleKind.TypeSpecification:
                    type = reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, null);
                    break;
                case HandleKind.MemberReference:
                    var member = reader.GetMemberReference((MemberReferenceHandle)handle);
                    type = Find(member.Parent);
                    if (type.IsNil)
                        type = member.GetKind() == MemberReferenceKind.Method
                            ? First(member.DecodeMethodSignature(this, null)) : member.DecodeFieldSignature(this, null);
                    break;
                case HandleKind.MethodSpecification:
                    var method = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                    type = Find(method.Method);
                    if (type.IsNil) type = First(method.DecodeSignature(this, null));
                    break;
                case HandleKind.MethodDefinition:
                    type = First(reader.GetMethodDefinition((MethodDefinitionHandle)handle).DecodeSignature(this, null));
                    break;
                case HandleKind.FieldDefinition:
                    type = reader.GetFieldDefinition((FieldDefinitionHandle)handle).DecodeSignature(this, null);
                    break;
                case HandleKind.StandaloneSignature:
                    var signature = reader.GetStandaloneSignature((StandaloneSignatureHandle)handle);
                    type = signature.GetKind() == StandaloneSignatureKind.LocalVariables
                        ? First(signature.DecodeLocalSignature(this, null)) : First(signature.DecodeMethodSignature(this, null));
                    break;
            }
            return _signatures[handle] = type;
        }

        private static TypeReferenceHandle First(ImmutableArray<TypeReferenceHandle> types)
        {
            foreach (var type in types) if (!type.IsNil) return type;
            return default;
        }
        private static TypeReferenceHandle First(MethodSignature<TypeReferenceHandle> signature) =>
            signature.ReturnType.IsNil ? First(signature.ParameterTypes) : signature.ReturnType;
        public TypeReferenceHandle GetTypeFromReference(MetadataReader r, TypeReferenceHandle handle, byte kind) =>
            _types.ContainsKey(handle) ? handle : default;
        public TypeReferenceHandle GetTypeFromSpecification(MetadataReader r, object? context, TypeSpecificationHandle handle, byte kind) => Find(handle);
        public TypeReferenceHandle GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle handle, byte kind) => default;
        public TypeReferenceHandle GetGenericTypeParameter(object? context, int index) => default;
        public TypeReferenceHandle GetGenericMethodParameter(object? context, int index) => default;
        public TypeReferenceHandle GetGenericInstantiation(TypeReferenceHandle type, ImmutableArray<TypeReferenceHandle> args) =>
            type.IsNil ? First(args) : type;
        public TypeReferenceHandle GetPrimitiveType(PrimitiveTypeCode code) => default;
        public TypeReferenceHandle GetSZArrayType(TypeReferenceHandle type) => type;
        public TypeReferenceHandle GetArrayType(TypeReferenceHandle type, ArrayShape shape) => type;
        public TypeReferenceHandle GetByReferenceType(TypeReferenceHandle type) => type;
        public TypeReferenceHandle GetPointerType(TypeReferenceHandle type) => type;
        public TypeReferenceHandle GetFunctionPointerType(MethodSignature<TypeReferenceHandle> signature) => First(signature);
        public TypeReferenceHandle GetPinnedType(TypeReferenceHandle type) => type;
        public TypeReferenceHandle GetModifiedType(TypeReferenceHandle modifier, TypeReferenceHandle type, bool isRequired) => type;
    }
}
