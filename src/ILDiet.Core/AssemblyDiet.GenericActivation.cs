using Mono.Cecil;

namespace Dn2Cpp;

internal sealed partial class AssemblyDiet
{
    private void ActivateFactory(MethodDefinition caller, GenericActivation request, TypeParameterFlow<MethodDefinition>.Input input)
    {
        Spend();
        if (SummaryToken(caller, request.Definition) is not TypeReference owner || owner is TypeSpecification
            || Resolve(owner) is not { GenericParameters.Count: 1 } def)
            return;
        foreach (int token in GenericActivation.LiteralInputs(input.Summary, input.Argument))
        {
            Spend();
            if (SummaryToken(input.Caller, token) is not TypeReference source) continue;
            var argument = request.Projection switch
            {
                TypeProjection.Identity => source,
                TypeProjection.Element when source is ArrayType array => array.ElementType,
                TypeProjection.GenericArgument when source is GenericInstanceType instance
                    && request.Index < instance.GenericArguments.Count => instance.GenericArguments[request.Index],
                TypeProjection.InterfaceArgument => CommonFactoryArgument(source),
                _ => null,
            };
            if (argument is null or ByReferenceType or PointerType or FunctionPointerType || argument.FullName == "System.Void")
                continue;
            Bind(def.GenericParameters[0], argument);
            var closed = new GenericInstanceType(def);
            closed.GenericArguments.Add(argument);
            if (request.Method is not { } use)
            {
                ApplyActivationOwner(closed, ReflectionApis.PublicInstance, 0, directDefault: true, constructed: true);
                continue;
            }

            MarkSignatureType(closed);
            var selected = new SummaryValue();
            SelectMembers(selected, new SummaryValue { Types = { closed } }, new SummaryValue { Strings = { use.Name } },
                ReflectionOp.GetMethod, new SummaryValue { Integers = { use.Flags } }, new(), new(), hasName: true);
            foreach (var member in selected.Members)
                ApplyReflectedMember(member, use.Kind != ReflectionOpKind.Lookup, new(ReflectionOp.GetMethod, use.Kind));
        }
    }

    // Only a direct generic interface supplies the candidate here. The
    // compiler additionally checks agreement across the closed hierarchy.
    private TypeReference? CommonFactoryArgument(TypeReference source)
    {
        if (source is ArrayType { IsVector: true } array) return array.ElementType;
        if (source is TypeSpecification and not GenericInstanceType || source is GenericParameter
            || Resolve(source) is not { GenericParameters.Count: <= 1 } definition)
            return null;
        TypeReference? element = null;
        foreach (var row in definition.Interfaces)
        {
            Spend();
            if (row.InterfaceType is not GenericInstanceType { GenericArguments.Count: > 0 } contract) continue;
            var first = contract.GenericArguments[0];
            if (first is GenericParameter { Position: 0 } p && p.Owner == definition
                && source is GenericInstanceType { GenericArguments.Count: 1 } closed)
                first = closed.GenericArguments[0];
            if (element is not null && !SameType(element, first)) return null;
            element = first;
        }
        return element;
    }
}
