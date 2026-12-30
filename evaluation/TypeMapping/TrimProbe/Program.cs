using System;
using System.Runtime.InteropServices;
using TrimProbe;

[assembly: TypeMap<Group<int>>("always", typeof(First))]
[assembly: TypeMap<Group<int>>("cascade", typeof(Second), typeof(First))]
[assembly: TypeMap<Group<int>>("metadata", typeof(Second), typeof(TokenOnly))]
[assembly: TypeMap<Group<int>>("array", typeof(Second), typeof(TokenOnly[]))]
[assembly: TypeMap<Group<int>>("value-array", typeof(Dormant), typeof(Value[]))]
[assembly: TypeMap<Group<int>>("generic", typeof(Second), typeof(GenericChild<int>))]
[assembly: TypeMap<Group<int>>("wrong-generic", typeof(Dormant), typeof(GenericChild<string>))]
[assembly: TypeMap<Group<int>>("pair", typeof(Second), typeof(Pair<byte, string>))]
[assembly: TypeMap<Group<int>>("cross-product", typeof(Dormant), typeof(Pair<byte, byte>))]
[assembly: TypeMap<Group<int>>("dead", typeof(Dormant), typeof(Unused))]
[assembly: TypeMap<Group<string>>("wrong-group", typeof(Dormant))]
[assembly: TypeMapAssociation<Group<int>>(typeof(TokenOnly), typeof(Dormant))]
[assembly: TypeMapAssociation<Group<int>>(typeof(Parent<int>), typeof(First))]
[assembly: TypeMapAssociation<Group<int>>(typeof(Parent<string>), typeof(Dormant))]
[assembly: TypeMapAssociation<Group<int>>(typeof(Child), typeof(First))]
[assembly: TypeMapAssociation<Group<int>>(typeof(GenericParent<int>), typeof(Second))]
[assembly: TypeMapAssociation<Group<int>>(typeof(GenericChild<int>), typeof(Second))]
[assembly: TypeMapAssociation<Group<int>>(typeof(GenericParent<string>), typeof(Dormant))]
[assembly: TypeMapAssociation<Group<int>>(typeof(ConstructedLater), typeof(Second))]
[assembly: TypeMapAssociation<Group<int>>(typeof(Unused), typeof(Dormant))]
[assembly: TypeMap<ExternalOnly>("other", typeof(Second))]
[assembly: TypeMapAssociation<ExternalOnly>(typeof(Child), typeof(Dormant))]
[assembly: TypeMap<ProxyOnly>("wrong-direction", typeof(Dormant))]
[assembly: TypeMapAssociation<ProxyOnly>(typeof(Child), typeof(Second))]

namespace TrimProbe;

public sealed class Group<T>;
public sealed class ExternalOnly;
public sealed class ProxyOnly;
public sealed class TokenOnly;
public struct Value;
public sealed class Unused;
public class Parent<T>;
public sealed class Child : Parent<int>;
public class GenericParent<T>;
public sealed class GenericChild<T> : GenericParent<T>;
public sealed class Pair<T, U>;
public sealed class ConstructedLater;
public interface IRegister { int Register(); }
public sealed class First : IRegister
{
    public First() => GC.KeepAlive(new ConstructedLater());
    public unsafe int Register() => ((delegate* unmanaged<int>)&Callback)();
    [UnmanagedCallersOnly] static int Callback() => 123;
}
public sealed class Second : IRegister
{
    public int Register() => 42;
}
public sealed class Dormant : IRegister
{
    public int Register() => 0;
    [UnmanagedCallersOnly] static int NotAnExport() => 0;
}
public static class Entry
{
    [UnmanagedCallersOnly(EntryPoint = "fixture_entry")]
    public static int Export() => 5;

    private static void Query<T>()
    {
        GC.KeepAlive(new GenericChild<T>());
        GC.KeepAlive(TypeMapping.GetOrCreateExternalTypeMapping<Group<T>>());
        GC.KeepAlive(TypeMapping.GetOrCreateProxyTypeMapping<Group<T>>());
    }

    private static void Forward<T, U>() => Use<T, U>();
    private static void Use<T, U>() => GC.KeepAlive(typeof(Pair<T, U>));

    public static void Main()
    {
        Query<int>();
        Forward<byte, string>();
        Forward<string, byte>();
        GC.KeepAlive(TypeMapping.GetOrCreateExternalTypeMapping<ExternalOnly>());
        GC.KeepAlive(TypeMapping.GetOrCreateProxyTypeMapping<ProxyOnly>());
        GC.KeepAlive(typeof(TokenOnly));
        GC.KeepAlive(typeof(Value));
        GC.KeepAlive(new Child());
    }
}
