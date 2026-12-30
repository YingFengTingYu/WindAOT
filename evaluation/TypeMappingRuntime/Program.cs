using System.Runtime.InteropServices;

[assembly: TypeMap<Group<int>>("Key", typeof(First))]
[assembly: TypeMap<Group<int>>("key", typeof(Second), typeof(Token))]
[assembly: TypeMap<Group<int>>("雪", typeof(Box<int>))]
[assembly: TypeMap<Group<int>>("", typeof(string[]))]
[assembly: TypeMap<Group<int>>("catch", typeof(CaughtProxy), typeof(CatchOnlyException))]
[assembly: TypeMapAssociation<Group<int>>(typeof(CatchOnlyException), typeof(UnallocatedProxy))]
[assembly: TypeMap<Group<string>>("Key", typeof(Box<string>))]
[assembly: TypeMapAssociation<Group<int>>(typeof(Parent<int>), typeof(First))]
[assembly: TypeMapAssociation<Group<int>>(typeof(Child), typeof(Second))]
[assembly: TypeMapAssociation<Group<string>>(typeof(Child), typeof(Box<string>))]
[assembly: TypeMapAssociation<Group<int>>(typeof(Deferred), typeof(DeferredProxy))]
[assembly: TypeMapAssociation<Group<int>>(typeof(Token), typeof(UnallocatedProxy))]
[assembly: TypeMap<ProxyOnly>("not-requested", typeof(UnallocatedProxy))]
[assembly: TypeMapAssociation<ProxyOnly>(typeof(Child), typeof(Second))]

var external = Query<int>();
var proxy = TypeMapping.GetOrCreateProxyTypeMapping<Group<int>>();
GC.KeepAlive(typeof(Token));
GC.KeepAlive(new Child());
Check(external["Key"] == typeof(First));
Check(external.TryGetValue("key", out var found) && found == typeof(Second));
Check(external["雪"] == typeof(Box<int>));
Check(external[""] == typeof(string[]));
// The only IL use of the condition is an exception clause. It requires a
// casting handle even when the handler discards the exception object.
try
{
    Check(external.TryGetValue("catch", out var caught) &&
        ((IRegister)Activator.CreateInstance(caught)!).Register() == 55);
}
catch (CatchOnlyException)
{
    throw new Exception("unexpected catch");
}
Check(Query<string>()["Key"] == typeof(Box<string>));
Check(proxy[typeof(Parent<int>)] == typeof(First));
Check(proxy.TryGetValue(typeof(Child), out var second) && second == typeof(Second));
Check(TypeMapping.GetOrCreateProxyTypeMapping<Group<string>>()[typeof(Child)] == typeof(Box<string>));
Check(TypeMapping.GetOrCreateProxyTypeMapping<ProxyOnly>()[typeof(Child)] == typeof(Second));
Check(!external.TryGetValue("KEY", out var missing) && missing is null);
Check(!proxy.TryGetValue(typeof(Parent<string>), out missing) && missing is null);
Check(!TypeMapping.GetOrCreateExternalTypeMapping<Empty>().TryGetValue("Key", out missing) && missing is null);
Console.WriteLine(((IRegister)Activator.CreateInstance(proxy[typeof(Parent<int>)])!).Register());
Console.WriteLine(((IRegister)Activator.CreateInstance(second!)!).Register());
Console.WriteLine(((IRegister)Activator.CreateInstance(proxy[typeof(Deferred)])!).Register());
Console.WriteLine(ReferenceEquals(external, Query<int>()));
Console.WriteLine(ReferenceEquals(proxy, TypeMapping.GetOrCreateProxyTypeMapping<Group<int>>()));
ExceptionName(() => GC.KeepAlive(external["absent"]));
ExceptionName(() => GC.KeepAlive(proxy[typeof(Empty)]));
ExceptionName(() => GC.KeepAlive(external[null!]));
ExceptionName(() => GC.KeepAlive(proxy[null!]));
ExceptionName(() => external.TryGetValue(null!, out _));
ExceptionName(() => proxy.TryGetValue(null!, out _));
ExceptionName(() => external.ContainsKey("Key"));
ExceptionName(() => GC.KeepAlive(proxy.Count));
ExceptionName(() => GC.KeepAlive(external.Keys));
ExceptionName(() => GC.KeepAlive(proxy.Values));
ExceptionName(() => GC.KeepAlive(external.GetEnumerator()));
Console.WriteLine("PASS");

static IReadOnlyDictionary<string, Type> Query<T>() => TypeMapping.GetOrCreateExternalTypeMapping<Group<T>>();
static void Check(bool ok)
{
    if (!ok) throw new Exception("bad type map");
}
static void ExceptionName(Action call)
{
    try { call(); Console.WriteLine("none"); }
    catch (Exception ex) { Console.WriteLine(ex.GetType().Name); }
}

sealed class Group<T>;
sealed class Empty;
sealed class ProxyOnly;
sealed class Token;
class Parent<T>;
sealed class Child : Parent<int>;
interface IRegister { int Register(); }
sealed class First : IRegister
{
    public First() => GC.KeepAlive(new Deferred());
    public int Register() => 11;
}
sealed class Second : IRegister { public int Register() => 22; }
sealed class Box<T>;
sealed class CatchOnlyException : Exception;
sealed class CaughtProxy : IRegister { public int Register() => 55; }
sealed class Deferred;
sealed class DeferredProxy : IRegister { public int Register() => 33; }
sealed class UnallocatedProxy : IRegister { public int Register() => 44; }
