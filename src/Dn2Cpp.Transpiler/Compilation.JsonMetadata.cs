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
    private void NoteJsonMetadata(MethodInfo caller, MethodInfo api, List<Instruction> code, BranchLiveness? live)
    {
        if (!IsUserModule(caller.Module) || api.Module.AssemblyName != "System.Text.Json"
            || api.DeclaringClass.FullName != "System.Text.Json.JsonSerializer"
            || api.Context.MethodArgs is not [var root]) return;
        api.EnsureSignature();
        if (!api.Signature.ParameterTypes.Any(t => t.Class?.FullName == "System.Text.Json.JsonSerializerOptions"))
            return;
        var visited = new HashSet<(Module, TypeDefinitionHandle)>();
        ReachJsonContract(root, api.Module, visited);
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
                    ReachJsonContract(TypeDesc.MakeClass(ctor.DeclaringClass), api.Module, visited);
            }
            else if (ResolveTypeTokenForScan(caller.Module, token, caller.Context) is { } element)
            {
                // newarr names a TypeRef, while MakeGenericType uses the
                // signature form of the element, including nested SZ arrays.
                var actual = SignatureForm(element);
                ReachJsonContract(insn.OpCode == ILOpCode.Newarr ? TypeDesc.MakeSZArray(actual) : actual, api.Module, visited);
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
        if (cls.IsEnum)
        {
            ReachJsonFactory(json, "Converters.EnumConverter", type);
            NoteReflectionMetadataOwner(cls);
            return;
        }
        if (cls.Context.TypeArgs.Length > 0)
        {
            var args = cls.Context.TypeArgs;
            string? definition = MethodCompiler.OpenDefBacktickName(cls.Module, cls.Handle);
            string? factory = definition switch
            {
                "System.Nullable`1" => "NullableConverter",
                "System.Collections.Generic.List`1" => "ListOfTConverter",
                "System.Collections.Generic.Dictionary`2" => "DictionaryOfTKeyTValueConverter",
                "System.Collections.Generic.IReadOnlyList`1" or
                    "System.Collections.Generic.IEnumerable`1" => "IEnumerableOfTConverter",
                _ => null,
            };
            if (factory != null)
            {
                ReachJsonFactory(json, "Converters." + factory, factory == "NullableConverter" ? args : [type, ..args]);
                // The resolver queries constructors even for Nullable<T>, for
                // which the absence of a public empty constructor is observable.
                NoteReflectionMetadataOwner(cls);
                if (factory != "NullableConverter" && !cls.IsInterface)
                {
                    EnsureCompleted(cls);
                    ReachAccessedMembers(cls, AccessedMembers.PublicParameterlessConstructor);
                }
                foreach (var arg in args) ReachJsonContract(arg, json, active);
                return;
            }
        }
        if (!IsUserModule(cls.Module) || cls.IsDelegate || cls.IsInterface || cls.IsAbstract
            || !active.Add((cls.Module, cls.Handle))) return;
        try
        {
            EnsureCompleted(cls);
            var constructors = cls.Methods.Where(m => m.IsPublic && !m.IsStatic && m.Name == ".ctor").ToArray();
            var selected = !cls.IsValueType && constructors.Length == 1 ? constructors[0] : null;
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
            ReachJsonAttributes(cls);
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
        finally { active.Remove((cls.Module, cls.Handle)); }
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
