namespace Dn2Cpp;

internal enum TypeProjection { Identity, Element, GenericArgument, InterfaceArgument }

// A literal lookup can be replayed on the exact owner without transferring a
// metadata token between modules. Reading a row and running it are separate uses.
internal readonly record struct GenericMethodUse(string Name, int Flags, ReflectionOpKind Kind);

// Match only the explicit single-argument form. The argument and its
// projection come from the same call edge, never a cross-product of sites.
internal readonly record struct GenericActivation(int Definition, int Parameter, TypeProjection Projection, int Index,
    GenericMethodUse? Method = null)
{
    internal static IEnumerable<GenericActivation> For(ReflectionSummary summary, RValue type)
    {
        var terms = summary.Terms;
        foreach (int id in type.Alternatives ?? [])
        {
            if (terms[id] is not { Kind: TermKind.MadeGeneric, Children: [var owner, var types] }
                || owner < 0 || types < 0 || terms[owner] is not { Kind: TermKind.TypeToken, Number: 0 } definition
                || terms[types] is not { Kind: TermKind.TypeArray, Number: 1, Children: [var argument] }
                || argument < 0)
                continue;
            foreach (int p in Parameters(argument))
                yield return new(definition.Token, p, TypeProjection.Identity, 0);
            foreach (int item in summary.ValueOf(argument).Alternatives ?? [])
            {
                if (terms[item] is not { Children: [var source] } term || source < 0) continue;
                if (term.Kind == TermKind.ElementOf)
                {
                    foreach (int p in Parameters(source))
                        yield return new(definition.Token, p, TypeProjection.Element, 0);
                }
                else if (term.Kind == TermKind.GenericArgOf && term.Number is >= 0 and <= int.MaxValue)
                {
                    foreach (int p in Parameters(source))
                        yield return new(definition.Token, p, TypeProjection.GenericArgument, (int)term.Number);
                    if (term.Number == 0 && terms[source] is { Kind: TermKind.Element, Children: [var sequence] }
                        && sequence >= 0 && terms[sequence] is { Kind: TermKind.Enumeration,
                            Number: (long)ReflectionOp.GetInterfaces, Children: [var provider, ..] } && provider >= 0)
                        foreach (int p in Parameters(provider))
                            yield return new(definition.Token, p, TypeProjection.InterfaceArgument, 0);
                }
            }
        }

        int[] Parameters(int index) => terms[index].Kind == TermKind.Set ? terms[index].OwnerParameters ?? [] : [];
    }

    internal static IEnumerable<int> LiteralInputs(ReflectionSummary summary, RValue value)
    {
        foreach (int id in value.Alternatives ?? [])
            if (summary.Terms[id] is { Kind: TermKind.TypeToken, Number: 0 } type)
                yield return type.Token;
    }
}
