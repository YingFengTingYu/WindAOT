using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal MethodInfo? CultureNameToLcid { get; private set; }
    internal MethodInfo? CultureLcidToName { get; private set; }

    // The culture table in the runtime describes number formats. Use the
    // target CoreLib for the much larger set of locale identities. A plain
    // name lookup never needs the reverse map or the Windows interop call.
    internal void ReachCultureLcid(bool reverse)
    {
        if (InvariantGlobalization || (CultureNameToLcid != null && (!reverse || CultureLcidToName != null)))
            return;
        if (!TypeIndex().TryGetValue(("System.Globalization", "CultureData"), out var owners))
            return;
        foreach (var (module, handle) in owners)
        {
            if (module.AssemblyName != "System.Private.CoreLib" || !module.Reader.GetTypeDefinition(handle).GetDeclaringType().IsNil)
                continue;
            var owner = GetClass(module, handle).EnsureMembers();
            MethodInfo? Body(string name) => owner.Methods.FirstOrDefault(m => m.Name == name
                && m.Module == module && m.IsStatic && m.Rva != 0 && m.Signature.Header.RawValue == 0
                && m.Signature.GenericParameterCount == 0 && m.Signature.ParameterTypes.Length == 1);
            if (CultureNameToLcid == null && Body("IcuLocaleNameToLCID") is { } forward
                && forward.Signature.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }
                && forward.Signature.ParameterTypes[0].IsString)
            {
                CultureNameToLcid = forward;
                Reach(forward);
            }
            if (reverse && CultureLcidToName == null && Body("LCIDToLocaleName") is { } back
                && back.Signature.ReturnType.IsString
                && back.Signature.ParameterTypes[0] is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 })
            {
                CultureLcidToName = back;
                Reach(back);
            }
            DrainIfIdle();
            return;
        }
    }
}
