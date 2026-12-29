using System;
using System.Collections.Generic;

namespace Dn2Cpp.Runtime;

// CoreCLR's RuntimeType.GUID reads VM method tables and calls a private QCall.
// Follow NativeAOT's RuntimeNamedTypeInfo instead, sharing the definition's
// result across constructed types. Non-ECMA shapes have no GUID.
internal static class TypeGuids
{
    private static readonly Dictionary<Type, Guid> s_values = new();

    internal static Guid Get(Type type)
    {
        if (type.HasElementType || type.IsGenericParameter || type.IsFunctionPointer)
            return Guid.Empty;
        if (type.IsConstructedGenericType)
            type = type.GetGenericTypeDefinition();
        lock (s_values)
        {
            if (!s_values.TryGetValue(type, out var guid))
            {
                guid = ReadAttribute(type) is string value ? Guid.Parse(value) : Guid.NewGuid();
                s_values.Add(type, guid);
            }
            return guid;
        }
    }

    // Read only the fixed string. Parsing here preserves Guid.Empty and delays
    // FormatException until the first actual read of an invalid GuidAttribute.
    private static string? ReadAttribute(Type type) =>
        throw new NotSupportedException("TypeGuids.ReadAttribute requires the emitted TypeDef table.");
}
