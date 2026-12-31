using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private bool _listsApplicationTypes;

    // ComputeEmitted seeds the layout with every application definition.
    // Capture body references before delegate declarations and closed generic
    // layouts add further references solely to make their handles available.
    internal HashSet<ClassInfo>? ApplicationNameSeeds() =>
        _reflectionTrimLevel == ReflectionTrimLevel.Aggressive && !_listsApplicationTypes
            && !_strippingLevel.UsesTypeWideRetention()
            ? ReferencedTypes.Where(c => c.Module == AppModule).ToHashSet() : null;

    // RuntimeHelpers.Box and dynamic array readers conservatively prepare
    // dispatch for candidate layouts. This alone cannot make a serialized
    // type's missing RuntimeTypeHandle available to their callers.
    private readonly HashSet<ClassInfo> _layoutOnlyBoxes = new();

    // Capture the runtime uses before metadata emission adds enclosing types,
    // signature leaves and generic layouts. Those need a Type identity but
    // do not by themselves make a RuntimeTypeHandle available. Likewise a
    // static field can use storage without a MethodTable for its owner.
    internal HashSet<ClassInfo>? ApplicationTypeHandles()
    {
        if (ReflectionMembers == ReflectionMemberPolicy.Default || _strippingLevel.UsesTypeWideRetention())
            return null;
        var handles = new HashSet<ClassInfo>();
        foreach (var cls in Classes)
            if (cls.Module == AppModule && (IsAllocated(cls) && !_layoutOnlyBoxes.Contains(cls)
                || ReferencedTypes.Contains(cls) && !IsIdentityOnlyReference(cls)))
                Include(cls);
        return handles;

        void Include(ClassInfo cls)
        {
            if (!handles.Add(cls))
                return;
            if (cls.BaseClass is { } parent)
                Include(parent);
            foreach (var contract in cls.Interfaces)
                Include(contract);
            foreach (var argument in cls.Context.TypeArgs)
                if (argument.Class is { } type)
                    Include(type);
        }
    }

    // Finish after member emission. A signature exposes its types only when
    // its owner is itself observable. Never decide by counting member rows.
    internal void CloseApplicationNames(HashSet<ClassInfo> names,
        Dictionary<ClassInfo, HashSet<ClassInfo>> signatures, IEnumerable<string> definitions)
    {
        var pending = new Stack<ClassInfo>(names);
        void Include(ClassInfo? type)
        {
            if (type is not null && type.Module == AppModule && names.Add(type))
                pending.Push(type);
        }
        void IncludeParent(TypeDefinitionHandle definition)
        {
            while (!definition.IsNil)
            {
                definition = AppModule.Reader.GetTypeDefinition(definition).GetDeclaringType();
                if (!definition.IsNil && AppModule.ClassMap.TryGetValue(definition, out var declaring))
                {
                    Include(declaring);
                    break;
                }
            }
        }

        Include(EntryPoint?.DeclaringClass);
        foreach (var cls in Classes)
            // The constructor keep-set includes explicit roots and selected
            // owners. Unlike the member keep-set it excludes automatic
            // declarations of unused delegates.
            if (cls.Module == AppModule && HasApplicationNameRoot(cls))
                Include(cls);

        // A nested generic definition may have no closed ClassInfo.
        foreach (string key in definitions)
            if (OpenGenericDefHandleByName(key) is { } definition && definition.Module == AppModule)
                IncludeParent(definition.Handle);
        while (pending.TryPop(out var type))
        {
            IncludeParent(type.Handle);
            Include(type.BaseClass);
            foreach (var contract in type.Interfaces)
                Include(contract);
            if (signatures.TryGetValue(type, out var targets))
                foreach (var target in targets)
                    Include(target);
        }
    }

    internal bool HasApplicationNameRoot(ClassInfo cls) =>
        IsAllocated(cls) || _reflectionMetadataOwnersSeen.Contains(cls) || KeepsConstructorRows(cls);
}
