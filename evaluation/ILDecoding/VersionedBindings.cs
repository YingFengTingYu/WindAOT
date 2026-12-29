using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Dn2Cpp;

// Synthetic metadata only. Each pair describes a caller and its selected
// provider without requiring either assembly to be loaded for execution.
internal static class VersionedBindings
{
    private enum Case
    {
        Unsigned, Token, FullKey, Interface, SameVersionInterface, SameVersionClass, Downgrade,
        WrongToken, WrongFullKey, MissingToken, UnsignedProvider, WrongCulture,
        DerivedClass, InheritedInterface, ExactInheritedInterface, InvalidInterfaceBase,
        UnrelatedBase, GenericType, GenericMethod, Exact, DifferentOwner,
    }

    public static void Check()
    {
        foreach (var test in Enum.GetValues<Case>())
        {
            var core = typeof(object).Assembly.GetName();
            var other = Assembly.Load("System.Runtime").GetName();
            var reference = test is Case.WrongFullKey or Case.WrongToken ? other : core;
            bool full = test is Case.FullKey or Case.WrongFullKey;
            var caller = new MetadataBuilder();
            var provider = new MetadataBuilder();
            var old = new Version(1, 0, 0, 0);
            var selected = test switch
            {
                Case.SameVersionClass or Case.SameVersionInterface => old,
                Case.Downgrade => new Version(0, 9, 0, 0),
                _ => new Version(2, 0, 0, 0),
            };
            caller.AddModule(0, caller.GetOrAddString("Client"), default, default, default);
            provider.AddModule(0, provider.GetOrAddString("Contracts"), default, default, default);
            bool signed = test is not (Case.Unsigned or Case.UnsignedProvider);
            provider.AddAssembly(provider.GetOrAddString("Contracts"), selected, default,
                signed ? provider.GetOrAddBlob(core.GetPublicKey()!) : default,
                signed ? AssemblyFlags.PublicKey : 0, AssemblyHashAlgorithm.None);
            var scope = caller.AddAssemblyReference(caller.GetOrAddString("Contracts"), old,
                test == Case.WrongCulture ? caller.GetOrAddString("fr") : default,
                test is Case.Unsigned or Case.MissingToken ? default :
                    caller.GetOrAddBlob(full ? reference.GetPublicKey()! : reference.GetPublicKeyToken()!),
                full ? AssemblyFlags.PublicKey : 0, default);
            var ownerRef = caller.AddTypeReference(scope, default,
                caller.GetOrAddString(test == Case.DifferentOwner ? "Other" : "Owner"));
            byte[] signature = test == Case.GenericMethod ? [0x30, 1, 1, 8, 0x1e, 0] : [0x20, 1, 8, 8];
            var method = caller.AddMemberReference(ownerRef, caller.GetOrAddString("Send"), caller.GetOrAddBlob(signature));
            MethodSpecificationHandle specification = default;
            if (test == Case.GenericMethod)
                specification = caller.AddMethodSpecification(method, caller.GetOrAddBlob(new byte[] { 0x0a, 1, 8 }));

            var runtime = provider.AddAssemblyReference(provider.GetOrAddString(core.Name!), core.Version!, default,
                provider.GetOrAddBlob((test == Case.UnrelatedBase ? other : core).GetPublicKeyToken()!), 0, default);
            var baseType = provider.AddTypeReference(runtime, provider.GetOrAddString("System"),
                provider.GetOrAddString(test == Case.DerivedClass ? "Exception" : "Object"));
            bool contract = test is Case.Interface or Case.SameVersionInterface or Case.InvalidInterfaceBase
                or Case.InheritedInterface or Case.ExactInheritedInterface;
            var owner = provider.AddTypeDefinition(TypeAttributes.Public |
                (contract ? TypeAttributes.Interface | TypeAttributes.Abstract : 0), default, provider.GetOrAddString("Owner"),
                contract && test != Case.InvalidInterfaceBase ? default : baseType,
                MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            if (test is Case.InheritedInterface or Case.ExactInheritedInterface)
                provider.AddInterfaceImplementation(owner, provider.AddTypeReference(runtime,
                    provider.GetOrAddString("System"), provider.GetOrAddString("IDisposable")));
            if (test == Case.GenericType)
                provider.AddGenericParameter(owner, 0, provider.GetOrAddString("T"), 0);
            provider.AddMethodDefinition(MethodAttributes.Public, 0, provider.GetOrAddString("Send"),
                provider.GetOrAddBlob(test is Case.Exact or Case.ExactInheritedInterface ? signature : new byte[] { 0x20, 1, 8, 9 }),
                -1, MetadataTokens.ParameterHandle(1));

            using var a = Image(caller);
            using var b = Image(provider);
            var client = a.GetMetadataReader();
            var target = b.GetMetadataReader();
            if (!specification.IsNil) method = (MemberReferenceHandle)client.GetMethodSpecification(specification).Method;
            bool expected = test is Case.Unsigned or Case.Token or Case.FullKey or Case.Interface
                or Case.SameVersionInterface or Case.InheritedInterface;
            bool upgrade = test is not (Case.SameVersionClass or Case.SameVersionInterface or Case.Downgrade
                or Case.WrongToken or Case.WrongFullKey or Case.MissingToken or Case.UnsignedProvider or Case.WrongCulture);
            if (MethodReferenceBinding.Upgraded(client, scope, target) != upgrade
                || (MethodReferenceBinding.MissingOverload(client, method, target, owner, original: true) is not null) != expected)
                throw new Exception($"Unexpected dependency proof for {test}");
        }
    }

    private static MetadataReaderProvider Image(MetadataBuilder metadata)
    {
        var bytes = new BlobBuilder();
        new MetadataRootBuilder(metadata).Serialize(bytes, 0, 0);
        return MetadataReaderProvider.FromMetadataImage(bytes.ToImmutableArray());
    }
}
