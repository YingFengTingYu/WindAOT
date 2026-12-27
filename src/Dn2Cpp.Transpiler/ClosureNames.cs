using System.Reflection.Metadata;

namespace Dn2Cpp;

// Render existing model data without pulling members, decoding signatures
// through the compiler, or creating any additional generic instantiations.
internal sealed class ClosureNames
{
    private const string Core = "[System.Private.CoreLib]System.";
    private const string Canon = Core + "__Canon";
    private readonly Dictionary<(Module, TypeDefinitionHandle), string> _definitions = new();
    private readonly Dictionary<ClassInfo, string> _names = new();
    private readonly Dictionary<ClassInfo, string> _projected = new();

    internal string Definition(Module module, TypeDefinitionHandle handle)
    {
        if (handle.IsNil) return "";
        if (_definitions.TryGetValue((module, handle), out string? name)) return name;
        var md = module.Reader;
        var type = md.GetTypeDefinition(handle);
        string local = md.GetString(type.Name);
        string ns = md.GetString(type.Namespace);
        var parent = type.GetDeclaringType();
        name = !parent.IsNil ? Definition(module, parent) + "+" + local
            : ns.Length == 0 ? local : ns + "." + local;
        _definitions.Add((module, handle), name);
        return name;
    }

    internal string Owner(ClassInfo owner, bool project)
    {
        var cache = project ? _projected : _names;
        if (cache.TryGetValue(owner, out string? identity)) return identity;
        identity = owner.Handle.IsNil ? "[<synthetic>]" + owner.FullName :
            "[" + owner.Module.AssemblyName + "]" + Definition(owner.Module, owner.Handle);
        if (owner.Context.TypeArgs.Length != 0)
            identity += "[" + Arguments(owner.Context.TypeArgs, project) + "]";
        cache.Add(owner, identity);
        return identity;
    }

    internal string Arguments(TypeDesc[] args, bool project)
    {
        if (args.Length == 0) return "";
        if (args.Length == 1) return TypeName(args[0], project);
        return string.Join(",", args.Select(t => TypeName(t, project)));
    }

    private string TypeName(TypeDesc type, bool project)
    {
        if (type.IsCanonPlaceholder)
        {
            if (type.CanonAnyIndex >= 0) return "[<template>]!" + type.CanonAnyIndex;
            if (type.Primitive == PrimitiveTypeCode.Object) return Canon;
            return "[<width>]" + type.Primitive;
        }
        // This is an analytical projection for the ILC specific-canon comparison.
        // It is independent of the actual C++ implementation or its calling convention.
        if (project && type.Kind switch
            {
                TypeKind.Primitive => type.Primitive is PrimitiveTypeCode.Object or PrimitiveTypeCode.String,
                TypeKind.Class => type.Class is { IsValueType: false, IsEnum: false },
                TypeKind.SZArray or TypeKind.MDArray => true,
                _ => false,
            })
            return Canon;
        return type.Kind switch
        {
            TypeKind.Primitive => Core + type.Primitive,
            TypeKind.Class => Owner(type.Class!, project),
            TypeKind.SZArray => TypeName(type.Element!, false) + "[]",
            TypeKind.MDArray => TypeName(type.Element!, false) +
                (type.Rank == 1 ? "[*]" : "[" + new string(',', type.Rank - 1) + "]"),
            TypeKind.ByRef => TypeName(type.Element!, false) + "&",
            TypeKind.Pointer when type.FunctionSignature is { } fn =>
                "fnptr:" + fn.Convention + "(" + Arguments(fn.Types, false) + ")",
            TypeKind.Pointer => TypeName(type.Element!, false) + "*",
            TypeKind.GenericVar => (type.GenVarIsMethod ? "!!" : "!") + type.GenVarIndex,
            TypeKind.Template => "[" + type.TemplateModule!.AssemblyName + "]" +
                Definition(type.TemplateModule, type.TemplateHandle),
            TypeKind.External => "[" + (type.ExternalAssembly ?? "<external>") + "]" + type.ExternalName,
            TypeKind.ExternalGeneric => "[<external>]" + type.ExternalName + "[" +
                Arguments(type.GenericArgs ?? Array.Empty<TypeDesc>(), project) + "]",
            _ => throw new InvalidDataException("Unexpected type in closure: " + type.Kind)
        };
    }
}
