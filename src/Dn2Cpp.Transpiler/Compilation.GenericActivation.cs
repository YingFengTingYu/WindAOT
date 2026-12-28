using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private void ActivateFactory(MethodInfo caller, GenericActivation request, TypeParameterFlow<MethodInfo>.Input input)
    {
        if (ResolveTypeTokenForScan(caller.Module, SRME.EntityHandle(request.Definition), caller.Context)
            is not { Kind: TypeKind.Template, TemplateModule: { } module } definition)
            return;
        var handle = definition.TemplateHandle;
        if (module.Reader.GetTypeDefinition(handle).GetGenericParameters().Count != 1) return;
        foreach (int token in GenericActivation.LiteralInputs(input.Summary, input.Argument))
        {
            var source = ResolveTypeTokenForScan(input.Caller.Module, SRME.EntityHandle(token), input.Caller.Context);
            var argument = request.Projection switch
            {
                TypeProjection.Identity => source,
                TypeProjection.Element when source?.Kind is TypeKind.SZArray or TypeKind.MDArray => source.Element,
                TypeProjection.GenericArgument when source?.Class is { } owner
                    && request.Index < owner.Context.TypeArgs.Length => owner.Context.TypeArgs[request.Index],
                TypeProjection.InterfaceArgument => CommonFactoryArgument(source),
                _ => null,
            };
            if (argument is null || ContainsCanonPlaceholder(argument) || ContainsOpenGenerics(argument)
                || argument.IsVoid || argument.Kind is TypeKind.ByRef or TypeKind.Pointer
                || StaticReflectionType(module, handle, [argument]) is not { } cls)
                continue;
            NoteTypeIdentityClosure(TypeDesc.MakeClass(cls));
            if (request.Method is not { } use)
            {
                ConstructActivation(cls, [ReflectionApis.PublicInstance], 0, flagsKnown: true, directDefault: true);
                continue;
            }

            NoteReflectionMetadataOwner(cls);
            var lookup = new TemplateLookup(LookupMemberKind.Method, use.Name, use.Flags, null, -1, MostDerived: true);
            var members = NoteListedRows(SelectLookupMembers(cls, lookup));
            if (use.Kind == ReflectionOpKind.Lookup) continue;
            bool previous = _selectingBindTargets;
            try
            {
                _selectingBindTargets = use.Kind == ReflectionOpKind.Bind;
                foreach (var member in members)
                    if (member.Method is { } target) InvokeTarget(target);
            }
            finally { _selectingBindTargets = previous; }
        }
    }

    // Retain a single proven element. With multiple possible arguments the
    // selected interface depends on control flow and enumeration order.
    private TypeDesc? CommonFactoryArgument(TypeDesc? source)
    {
        if (source?.Kind == TypeKind.SZArray) return source.Element;
        if (source?.Class is not { GenericArity: <= 1 } cls) return null;
        EnsureShape(cls);
        if (!cls.Interfaces.Any(i => i.Context.TypeArgs.Length != 0)) return null;
        var closure = GetInterfaceClosure(cls);
        if (!ReferenceEquals(cls.InterfaceClosureCache, closure)) return null;
        TypeDesc? element = null;
        foreach (var contract in closure.Ordered)
        {
            if (contract.Context.TypeArgs is not [var first, ..]) continue;
            if (element is not null && !SameTypeArg(element, first)) return null;
            element = first;
        }
        return element;
    }
}
