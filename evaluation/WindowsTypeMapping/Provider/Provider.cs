using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: TypeMap<Provider.Group>("handle", typeof(Provider.Target))]
[assembly: TypeMap<Provider.Group>("cast", typeof(Provider.Target), typeof(Provider.CastOnly))]
[assembly: TypeMapAssociation<Provider.Group>(typeof(Provider.Source), typeof(Provider.Proxy))]
[assembly: TypeMap<Provider.Other>("leak", typeof(Provider.Target))]

public static class Provider
{
    public sealed class Group;
    public sealed class CastOnly;
    internal sealed class Other;
    internal sealed class Target;
    internal sealed class Source;
    internal sealed class Proxy;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsCastOnly(object value) => value is CastOnly;

    static void MetadataOnly(Type type, string name)
    {
        if (type.Name != name)
            throw new Exception(name);
        try
        {
            RuntimeHelpers.GetUninitializedObject(type);
            throw new Exception("Unexpected activation of " + name);
        }
        catch (NotSupportedException) { }
    }

    public static int Check(bool linked)
    {
        var source = new Source();
        var external = TypeMapping.GetOrCreateExternalTypeMapping<Group>();
        var proxies = TypeMapping.GetOrCreateProxyTypeMapping<Group>();
        if (TypeMapping.GetOrCreateExternalTypeMapping<Other>().TryGetValue("leak", out _))
            return 1;
        if (external.TryGetValue("handle", out var target) != linked)
            return 2;
        if (proxies.TryGetValue(source.GetType(), out var proxy) != linked)
            return 3;
        if (IsCastOnly(source) || external.TryGetValue("cast", out _) != linked)
            return 4;
        if (linked)
        {
            MetadataOnly(target, "Target");
            MetadataOnly(proxy, "Proxy");
        }
        return 100;
    }
}
