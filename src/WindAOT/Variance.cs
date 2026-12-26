using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler
{
    // A call through IEnumerable<Base> on List<Derived> must bind to the
    // explicit IEnumerable<Derived> slot. Its result is still a reference.
    private readonly Dictionary<string, TypeReference> interfaceTypes = [];
    private readonly Dictionary<string, Dictionary<string, List<GenericInstanceType>>> variantIndex = [];
    private readonly Dictionary<string, bool> variantContracts = [];

    private bool HasVariance(TypeReference type)
    {
        if (type is not GenericInstanceType g) return false;
        string key = g.ElementType.Key();
        if (variantContracts.TryGetValue(key, out bool result)) return result;
        var def = g.Definition();
        return variantContracts[key] = def.GenericParameters.Any(p => p.IsCovariant || p.IsContravariant);
    }

    private Dictionary<string, List<GenericInstanceType>> Views(TypeReference actual)
    {
        string key = actual.Key();
        if (variantIndex.TryGetValue(key, out var index)) return index;
        variantIndex.Add(key, index = []);
        foreach (var name in Supertypes(actual))
        {
            if (interfaceTypes.GetValueOrDefault(name) is not GenericInstanceType v || !HasVariance(v)) continue;
            string generic = v.ElementType.Key();
            if (!index.TryGetValue(generic, out var types)) index.Add(generic, types = []);
            types.Add(v);
        }
        if (actual is ArrayType { IsVector: true } array && Category(array.ElementType) == Kind.Reference)
        {
            foreach (string iface in ArrayInterfaces)
            {
                var contract = new GenericInstanceType(SystemType(iface));
                contract.GenericArguments.Add(array.ElementType);
                if (HasVariance(contract)) index[iface] = [contract];
            }
        }
        return index;
    }

    private GenericInstanceType? Variant(TypeReference actual, GenericInstanceType expected)
    {
        if (!Views(actual).TryGetValue(expected.ElementType.Key(), out var views)) return null;
        var parameters = expected.Definition().GenericParameters;
        foreach (var view in views)
        {
            int pos = 0;
            for (; pos < parameters.Count; ++pos)
            {
                var x = view.GenericArguments[pos];
                var y = expected.GenericArguments[pos];
                if (x.Key() == y.Key()) continue;
                if (Category(x) != Kind.Reference || Category(y) != Kind.Reference) break;
                if (parameters[pos].IsCovariant && Assignable(x, y)) continue;
                if (parameters[pos].IsContravariant && Assignable(y, x)) continue;
                break;
            }
            if (pos == parameters.Count) return view;
        }
        return null;
    }
}
