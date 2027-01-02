using System.Reflection.Metadata;
using AccessedMembers = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly HashSet<TypeDesc> _jsonContracts = new();
    private readonly HashSet<MethodInfo> _jsonDynamicCallers = new();
    private readonly HashSet<ClassInfo> _jsonFactoryTypes = new();
    private readonly HashSet<(Module, EntityHandle)> _jsonAttributeOwners = new();
    private readonly HashSet<(Module, CustomAttributeHandle)> _jsonAttributeRows = new();

    // A JsonSerializerContext already names the converter bodies. Only the
    // options overloads pass through the reflection factory's MakeGenericType
    // and Activator calls. Resolve their static inputs during reachability.
    private void NoteJsonMetadata(MethodInfo caller, MethodInfo api, List<Instruction> code, int index, BranchLiveness? live)
    {
        if (!IsUserModule(caller.Module)) return;
        // The HTTP JSON helpers consume the same reflection contracts through
        // the options overloads, while the closed model is known at the user call.
        bool serializer = api.Module.AssemblyName == "System.Text.Json"
            && api.DeclaringClass.FullName == "System.Text.Json.JsonSerializer";
        bool httpJson = api.Module.AssemblyName == "System.Net.Http.Json"
            && api.DeclaringClass.FullName switch
            {
                "System.Net.Http.Json.JsonContent" => api.Name == "Create",
                "System.Net.Http.Json.HttpClientJsonExtensions" => api.Name is "GetFromJsonAsync" or "GetFromJsonAsAsyncEnumerable"
                    or "PostAsJsonAsync" or "PutAsJsonAsync" or "PatchAsJsonAsync" or "DeleteFromJsonAsync",
                "System.Net.Http.Json.HttpContentJsonExtensions" => api.Name is "ReadFromJsonAsync" or "ReadFromJsonAsAsyncEnumerable",
                _ => false,
            };
        if (!serializer && !httpJson) return;
        Module? json = serializer ? api.Module : Modules.FirstOrDefault(m => m.AssemblyName == "System.Text.Json");
        if (json is null) return;
        api.EnsureSignature();
        if (!api.Signature.ParameterTypes.Any(t => t.Class?.FullName == "System.Text.Json.JsonSerializerOptions"))
            return;
        TypeDesc root;
        if (api.Context.MethodArgs is [var argument])
            root = argument;
        else
        {
            // The non-generic overload accepts an explicit typeof(T) followed
            // by an options load. An arbitrary earlier type token could belong
            // to another expression, so match only the direct argument here.
            if (!serializer) return;
            var parameters = api.Signature.ParameterTypes;
            if (parameters.Length < 2 || parameters[^2].Class?.FullName != "System.Type" || index < 3
                || code[index - 1].OpCode is not (ILOpCode.Ldnull or ILOpCode.Ldsfld
                    or ILOpCode.Ldarg or ILOpCode.Ldarg_s or ILOpCode.Ldarg_0 or ILOpCode.Ldarg_1 or ILOpCode.Ldarg_2 or ILOpCode.Ldarg_3
                    or ILOpCode.Ldloc or ILOpCode.Ldloc_s or ILOpCode.Ldloc_0 or ILOpCode.Ldloc_1 or ILOpCode.Ldloc_2 or ILOpCode.Ldloc_3)
                || code[index - 3].OpCode != ILOpCode.Ldtoken || code[index - 2].OpCode != ILOpCode.Call
                || ClassifyTypeIdentityCall(caller.Module, code[index - 2].Token) != TypeIdentityCall.GetTypeFromHandle
                || ResolveTypeTokenForScan(caller.Module, SRME.EntityHandle(code[index - 3].Token), caller.Context)
                    is not { } declared) return;
            root = SignatureForm(declared);
        }
        var visited = new HashSet<(Module, TypeDefinitionHandle)>();
        ReachJsonContract(root, json, visited);
        if (!ContainsObject(root) || !_jsonDynamicCallers.Add(caller)) return;
        // Values boxed into an object or an object array may never appear as
        // the argument of a generic serializer call. Retain the concrete data
        // types introduced by live instructions in that calling method.
        foreach (var insn in code)
        {
            if (insn.Token == 0 || insn.OpCode is not (ILOpCode.Newobj or ILOpCode.Newarr or ILOpCode.Box)
                || live != null && !live.LiveAt(insn.Offset)) continue;
            var token = SRME.EntityHandle(insn.Token);
            if (insn.OpCode == ILOpCode.Newobj)
            {
                if (ResolveCallTarget(caller.Module, token, caller.Context) is { } ctor)
                    ReachJsonContract(TypeDesc.MakeClass(ctor.DeclaringClass), json, visited);
            }
            else if (ResolveTypeTokenForScan(caller.Module, token, caller.Context) is { } element)
            {
                // newarr names a TypeRef, while MakeGenericType uses the
                // signature form of the element, including nested SZ arrays.
                var actual = SignatureForm(element);
                ReachJsonContract(insn.OpCode == ILOpCode.Newarr ? TypeDesc.MakeSZArray(actual) : actual, json, visited);
            }
        }

        static bool ContainsObject(TypeDesc type) => type.IsObject
            || type.Kind == TypeKind.SZArray && ContainsObject(type.Element!)
            || type.Class?.Context.TypeArgs.Any(ContainsObject) == true;
    }

    private void ReachJsonFactory(Module json, string name, params TypeDesc[] arguments)
    {
        var definition = OpenGenericDefHandleByName("System.Text.Json.Serialization." + name + "`" + arguments.Length);
        if (definition is not { } owner || owner.Module != json ||
            StaticReflectionType(json, owner.Handle, arguments) is not { } factory || !_jsonFactoryTypes.Add(factory))
            return;
        EnsureCompleted(factory);
        NoteTypeIdentityClosure(TypeDesc.MakeClass(factory), keepSeed: true);
        NoteReflectionMetadataOwner(factory);
        foreach (var ctor in factory.Methods.Where(m => m.Name == ".ctor" && !m.IsStatic && m.Rva != 0).ToArray())
        {
            ctor.EnsureSignature();
            ConstructSelected(ctor);
        }
    }

    private void ReachJsonContract(TypeDesc type, Module json, HashSet<(Module, TypeDefinitionHandle)> active)
    {
        if (type.IsVoid || ContainsGenericVar(type) || ContainsCanonPlaceholder(type)
            || type.Kind is not (TypeKind.SZArray or TypeKind.Primitive or TypeKind.Class)
            || type.Class is { IsByRefLike: true } || !_jsonContracts.Add(type)) return;
        if (type.Primitive is PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr)
        {
            ReachJsonFactory(json, "Converters.UnsupportedTypeConverter", type);
            return;
        }
        if (type.Kind == TypeKind.SZArray)
        {
            var element = type.Element!;
            if (element.Primitive != PrimitiveTypeCode.Byte)
                ReachJsonFactory(json, "Converters.ArrayConverter", type, element);
            ReachJsonContract(element, json, active);
            return;
        }
        if (type.Class is not { } cls || cls.Handle.IsNil) return;
        EnsureShape(cls);
        // Even a built-in converter (for example JsonElement) can trigger a
        // constructor query. Preserve the distinction between no constructor
        // and a type whose metadata was stripped.
        NoteReflectionMetadataOwner(cls);
        if (cls.IsEnum)
        {
            ReachJsonFactory(json, "Converters.EnumConverter", type);
            return;
        }
        bool applicationType = IsUserModule(cls.Module);
        if (applicationType && !active.Add((cls.Module, cls.Handle))) return;
        try
        {
            if (ReachJsonCollection(type, cls, json, active)) return;
            bool pair = false;
            if (!applicationType)
            {
                string? name = MethodCompiler.OpenDefBacktickName(cls.Module, cls.Handle);
                pair = name == "System.Collections.Generic.KeyValuePair`2";
                if (!pair && name?.StartsWith("System.Tuple`", StringComparison.Ordinal) != true) return;
            }
            if (cls.IsDelegate || cls.IsInterface || cls.IsAbstract) return;
            EnsureCompleted(cls);
            var constructors = cls.Methods.Where(m => m.IsPublic && !m.IsStatic && m.Name == ".ctor").ToArray();
            var selected = constructors.FirstOrDefault(m => IsJsonConstructor(m, json))
                ?? ((!cls.IsValueType || pair) && constructors.Length == 1 ? constructors[0] : null);
            selected?.EnsureSignature();
            var parameters = selected?.Signature.ParameterTypes.ToArray() ?? [];
            if (parameters.Length == 0)
                ReachJsonFactory(json, "Converters.ObjectDefaultConverter", type);
            else if (parameters.Length > 4)
                ReachJsonFactory(json, "Converters.LargeObjectWithParameterizedConstructorConverterWithReflection", type);
            else
            {
                var pad = TypeDesc.MakePrimitive(PrimitiveTypeCode.Object);
                ReachJsonFactory(json, "Converters.SmallObjectWithParameterizedConstructorConverter",
                    [type, ..parameters, ..Enumerable.Repeat(pad, 4 - parameters.Length)]);
            }
            ReachAccessedMembers(cls, AccessedMembers.PublicProperties | AccessedMembers.PublicConstructors
                | AccessedMembers.PublicFields);
            if (applicationType) ReachJsonAttributes(cls);
            foreach (var getter in cls.Methods.Where(m => m.IsPublic && !m.IsStatic
                && m.Name.StartsWith("get_", StringComparison.Ordinal)).ToArray())
            {
                getter.EnsureSignature();
                if (getter.Signature.ParameterTypes.Length != 0) continue;
                var property = getter.Signature.ReturnType;
                if (property.Kind is not (TypeKind.Class or TypeKind.Primitive or TypeKind.SZArray) ||
                    ContainsGenericVar(property) || ContainsCanonPlaceholder(property) || property.IsVoid) continue;
                ReachJsonFactory(json, "Metadata.JsonPropertyInfo", property);
                ReachJsonContract(property, json, active);
            }
        }
        finally { if (applicationType) active.Remove((cls.Module, cls.Handle)); }
    }

    // Only root the closed generic types that the reflection resolver builds
    // with MakeGenericType. The framework IL owns construction and collection
    // semantics. Order follows IEnumerableConverterFactory, so a dictionary
    // reaches its key/value converter before ICollection<KeyValuePair<...>>.
    private static readonly (string Definition, string Converter)[] JsonCollectionFactories =
    [
        ("System.Collections.Generic.List`1", "ListOfTConverter"),
        ("System.Collections.Generic.Dictionary`2", "DictionaryOfTKeyTValueConverter"),
        ("System.Collections.Generic.IDictionary`2", "IDictionaryOfTKeyTValueConverter"),
        ("System.Collections.Generic.IReadOnlyDictionary`2", "IReadOnlyDictionaryOfTKeyTValueConverter"),
        ("System.Collections.Generic.IList`1", "IListOfTConverter"),
        ("System.Collections.Generic.ISet`1", "ISetOfTConverter"),
        ("System.Collections.Generic.IReadOnlySet`1", "IReadOnlySetOfTConverter"),
        ("System.Collections.Generic.ICollection`1", "ICollectionOfTConverter"),
        ("System.Collections.Generic.Stack`1", "StackOfTConverter"),
        ("System.Collections.Generic.Queue`1", "QueueOfTConverter"),
        ("System.Collections.Concurrent.ConcurrentStack`1", "ConcurrentStackOfTConverter"),
        ("System.Collections.Concurrent.ConcurrentQueue`1", "ConcurrentQueueOfTConverter"),
        ("System.Collections.Generic.IEnumerable`1", "IEnumerableOfTConverter"),
    ];

    private bool ReachJsonCollection(TypeDesc type, ClassInfo cls, Module json, HashSet<(Module, TypeDefinitionHandle)> active)
    {
        if (cls.Context.TypeArgs is [var element] && !IsUserModule(cls.Module))
        {
            var converter = MethodCompiler.OpenDefBacktickName(cls.Module, cls.Handle) switch
            {
                "System.Nullable`1" => "NullableConverter",
                "System.Memory`1" => "MemoryConverter",
                "System.ReadOnlyMemory`1" => "ReadOnlyMemoryConverter",
                _ => null,
            };
            if (converter != null)
            {
                // The byte specializations have non-generic converters.
                if (converter == "NullableConverter" || element.Primitive != PrimitiveTypeCode.Byte)
                    ReachJsonFactory(json, "Converters." + converter, element);
                ReachJsonContract(element, json, active);
                return true;
            }
        }
        if (!IsUserModule(cls.Module) && cls.Namespace is not ("System.Collections.Generic" or
            "System.Collections.Concurrent" or "System.Collections.ObjectModel"))
            return false;

        var candidates = new Dictionary<string, ClassInfo>(StringComparer.Ordinal);
        foreach (var owner in BaseChain(cls).Concat(ReflectedInterfaces(cls)))
        {
            if (owner.Context.TypeArgs.Length == 0 || owner.Handle.IsNil || IsUserModule(owner.Module)) continue;
            if (MethodCompiler.OpenDefBacktickName(owner.Module, owner.Handle) is { } name)
                candidates.TryAdd(name, owner);
        }
        foreach (var (definition, converter) in JsonCollectionFactories)
        {
            if (!candidates.TryGetValue(definition, out var owner)) continue;
            var args = owner.Context.TypeArgs;
            ReachJsonFactory(json, "Converters." + converter, [type, ..args]);
            if (!cls.IsInterface && !cls.IsAbstract)
                ReachAccessedMembers(cls, AccessedMembers.PublicParameterlessConstructor);
            foreach (var arg in args) ReachJsonContract(arg, json, active);
            return true;
        }
        return false;
    }

    private bool IsJsonConstructor(MethodInfo ctor, Module json)
    {
        if (ctor.Handle.IsNil) return false;
        var reader = ctor.Module.Reader;
        foreach (var handle in reader.GetCustomAttributes(ctor.Handle))
        {
            var row = reader.GetCustomAttribute(handle);
            if (AttributeTypeName(reader, row) == "System.Text.Json.Serialization.JsonConstructorAttribute" &&
                ResolveAttributeConstructor(ctor.Module, row.Constructor, scopedFrameworkRow: true)?.Module == json)
                return true;
        }
        return false;
    }

    // The reflection resolver constructs member attributes. Nullability also
    // walks the declaring type chain and the getter's return parameter.
    private void ReachJsonAttributes(ClassInfo cls)
    {
        var module = cls.Module;
        var reader = module.Reader;
        var type = reader.GetTypeDefinition(cls.Handle);
        void Retain(EntityHandle owner)
        {
            if (owner.IsNil || !_jsonAttributeOwners.Add((module, owner))) return;
            var attributes = reader.GetCustomAttributes(owner);
            foreach (var handle in attributes)
            {
                var row = reader.GetCustomAttribute(handle);
                string? name = AttributeTypeName(reader, row);
                string? expected = name switch
                {
                    "System.Runtime.CompilerServices.NullableAttribute" or NullableContextAttributeName
                        or "System.Runtime.CompilerServices.RequiredMemberAttribute"
                        or "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"
                        or "System.Diagnostics.CodeAnalysis.MaybeNullAttribute"
                        or "System.Diagnostics.CodeAnalysis.NotNullAttribute"
                        or "System.Diagnostics.CodeAnalysis.AllowNullAttribute"
                        or "System.Diagnostics.CodeAnalysis.DisallowNullAttribute" => "System.Private.CoreLib",
                    { } a when a.StartsWith("System.Text.Json.Serialization.Json", StringComparison.Ordinal)
                        && a.EndsWith("Attribute", StringComparison.Ordinal) => "System.Text.Json",
                    _ => null,
                };
                if (expected != null && ResolveAttributeConstructor(module, row.Constructor,
                        scopedFrameworkRow: true)?.Module.AssemblyName == expected)
                    _jsonAttributeRows.Add((module, handle));
            }
            ReachAttributeRows(module, attributes, null, construct: true);
        }
        for (var handle = cls.Handle; !handle.IsNil; handle = reader.GetTypeDefinition(handle).GetDeclaringType())
            Retain(handle);
        foreach (var property in type.GetProperties())
        {
            var access = reader.GetPropertyDefinition(property).GetAccessors();
            if (Public(access.Getter) || Public(access.Setter)) Retain(property);
        }
        foreach (var field in cls.Fields)
            if (field.IsPublic && !field.IsStatic) Retain(field.Handle);
        foreach (var method in cls.Methods.ToArray())
        {
            if (!method.IsPublic || method.IsStatic || method.Handle.IsNil ||
                method.Name != ".ctor" && !method.Name.StartsWith("get_", StringComparison.Ordinal)
                    && !method.Name.StartsWith("set_", StringComparison.Ordinal)) continue;
            Retain(method.Handle);
            foreach (var parameter in reader.GetMethodDefinition(method.Handle).GetParameters()) Retain(parameter);
        }

        bool Public(MethodDefinitionHandle handle) => !handle.IsNil &&
            (reader.GetMethodDefinition(handle).Attributes & System.Reflection.MethodAttributes.MemberAccessMask)
                == System.Reflection.MethodAttributes.Public;
    }
}
