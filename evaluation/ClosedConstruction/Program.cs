using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

// The four closed types have the same storage for references but different
// tuple layouts. Their dictionaries, .ctor identities and statics must differ.
static class Program
{
    sealed class Cache<K, V>
    {
        internal static int Created;
        public int Index { get; }

        public Cache() => Index = ++Created;
        public Cache(int unused) => throw new InvalidOperationException("Unexpected constructor");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T Create<T>() where T : new() => new T();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Reflect([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type t)
    {
        ConstructorInfo ctor = t.GetConstructor(Type.EmptyTypes) ?? throw new Exception("Constructor missing");
        if (ctor.DeclaringType != t || ctor.GetParameters().Length != 0)
            throw new Exception("Wrong signature");
        return ctor.Invoke(null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check<K, V>()
    {
        var byGeneric = Create<Cache<K, V>>();
        var byReflection = (Cache<K, V>)Reflect(typeof(Cache<K, V>));
        var table = new ConditionalWeakTable<object, Cache<K, V>>();
        var key = new object();
        var byTable = table.GetOrCreateValue(key);
        if (table.GetOrCreateValue(key) != byTable ||
            byGeneric.Index != 1 || byReflection.Index != 2 || byTable.Index != 3 ||
            byReflection.GetType() != typeof(Cache<K, V>) || Cache<K, V>.Created != 3)
            throw new Exception("Closed constructor identity");
        Console.WriteLine(byTable.Index);
    }

    static void Main()
    {
        Check<string, (int, object)>();
        Check<object, (int, int, string)>();
        Check<(string, bool), string>();
        Check<(string, object, object), (object, string)>();
        Check<(object, string, string), (string, object)>();
        // Here the only request for the constructor originates from CoreLib.
        var table = new ConditionalWeakTable<object, Cache<(long, object), (string, short)>>();
        var key = new object();
        var value = table.GetOrCreateValue(key);
        if (value.Index != 1 || table.GetOrCreateValue(key) != value)
            throw new Exception("Unrooted generic constructor");
        Console.WriteLine("weak table ok");
    }
}
