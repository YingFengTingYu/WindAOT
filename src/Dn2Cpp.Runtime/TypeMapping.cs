using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Dn2Cpp.Runtime;

// Same surface as .NET 11 TypeMapLazyDictionary. Only the indexer and
// TryGetValue are supported. Each factory returns a fresh view. The immutable
// rows belong to the compiled image and only a hit materializes a Type.
internal static class TypeMapping
{
    internal static IReadOnlyDictionary<string, Type> CreateExternalTypeMap(Type group) => new External(group);
    internal static IReadOnlyDictionary<Type, Type> CreateProxyTypeMap(Type group) => new Proxy(group);

    private abstract class Map<TKey> : IReadOnlyDictionary<TKey, Type> where TKey : notnull
    {
        protected readonly Type Group;
        protected Map(Type group) => Group = group;
        protected abstract Type? Lookup(TKey key);
        public Type this[TKey key] => Lookup(key) ??
            throw new KeyNotFoundException($"The given key '{key}' was not present in the dictionary.");
        public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out Type value)
        {
            value = Lookup(key);
            return value is not null;
        }

        public bool ContainsKey(TKey key) => throw new NotSupportedException();
        public int Count => throw new NotSupportedException();
        public IEnumerable<TKey> Keys => throw new NotSupportedException();
        public IEnumerable<Type> Values => throw new NotSupportedException();
        public IEnumerator<KeyValuePair<TKey, Type>> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class External : Map<string>
    {
        internal External(Type group) : base(group) { }
        protected override Type? Lookup(string key)
        {
            ArgumentNullException.ThrowIfNull(key);
            return LookupExternal(Group, key);
        }
    }

    private sealed class Proxy : Map<Type>
    {
        internal Proxy(Type group) : base(group) { }
        protected override Type? Lookup(Type key)
        {
            if (key is null || key.GetType() != typeof(object).GetType())
                throw new ArgumentException("Type must be a runtime Type object.", nameof(key));
            return LookupProxy(Group, key);
        }
    }

    private static Type? LookupExternal(Type group, string key) =>
        throw new NotSupportedException("TypeMapping requires the compiled external type map.");
    private static Type? LookupProxy(Type group, Type key) =>
        throw new NotSupportedException("TypeMapping requires the compiled proxy type map.");
}
