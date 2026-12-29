using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly Dictionary<ClassInfo, uint> _attributeUsageFlags = new();

    // Zero is AttributeUsage's default: inherited, with one instance per type.
    internal uint AttributeUsageFlags(ClassInfo attribute)
    {
        if (_attributeUsageFlags.TryGetValue(attribute, out uint flags))
            return flags;
        // CLR reads usage from this definition, not from its attribute base class.
        if (!attribute.Handle.IsNil)
        {
            var reader = attribute.Module.Reader;
            foreach (var handle in reader.GetTypeDefinition(attribute.Handle).GetCustomAttributes())
            {
                var row = reader.GetCustomAttribute(handle);
                if (AttributeTypeName(reader, row) != "System.AttributeUsageAttribute")
                    continue;
                var usage = row.DecodeValue(AttrProvider);
                foreach (var argument in usage.NamedArguments)
                {
                    if (argument.Name == "Inherited" && argument.Value is false)
                        flags |= 1;
                    if (argument.Name == "AllowMultiple" && argument.Value is true)
                        flags |= 2;
                }
                _attributeUsageFlags.Add(attribute, flags);
                return flags;
            }
        }
        _attributeUsageFlags.Add(attribute, flags);
        return flags;
    }

    // A base row needed by an inherited read is not an independent lookup.
    // Do not feed it back into the set of opaque parameter providers.
    private readonly HashSet<MethodInfo> _parameterBaseRows = new();

    // ECMA sequence 0 is the return parameter. A null sequence denotes all
    // ordinary parameters when an array has crossed a field or opaque call.
    private void ReachParameterAttributes(MethodInfo method, long? sequence, bool inherit,
        List<AttributeFilter>? admitted, bool construct, List<AttributeFilter>? inherited = null)
    {
        // Suppression of an inherited attribute is per position, not per method.
        var seen = inherit ? new Dictionary<int, HashSet<ClassInfo>>() : null;
        for (MethodInfo? level = method; level is { Handle.IsNil: false };
            level = inherit ? AttributeBaseMethod(level) : null)
        {
            bool declared = level == method;
            if (!declared && _parameterBaseRows.Add(level))
            {
                NoteReflectionMetadataOwner(level.DeclaringClass);
                EmitRowOwnerInFull(level.DeclaringClass);
            }
            var reader = level.Module.Reader;
            foreach (var handle in reader.GetMethodDefinition(level.Handle).GetParameters())
            {
                var parameter = reader.GetParameter(handle);
                int index = parameter.SequenceNumber;
                if ((sequence is null ? index == 0 : index != sequence) || parameter.GetCustomAttributes().Count == 0)
                    continue;
                HashSet<ClassInfo>? previous = null;
                if (seen != null && !seen.TryGetValue(index, out previous))
                    seen.Add(index, previous = new());
                ReachAttributeRows(level.Module, parameter.GetCustomAttributes(), declared ? admitted : inherited ?? admitted,
                    construct, declared, previous);
            }
        }
    }

    private MethodInfo? AttributeBaseMethod(MethodInfo method)
    {
        if (!method.IsVirtual || method.IsNewSlot || method.DeclaringClass.IsInterface)
            return null;
        string signature = ReflectionOverrideSignature(method);
        for (var level = EnsureShape(method.DeclaringClass).BaseClass; level is not null;
            level = EnsureShape(level).BaseClass)
        {
            EnsureCompleted(level);
            foreach (var candidate in LookupMethods(level))
                if (candidate.IsVirtual && candidate.Name == method.Name
                    && (method.VtableSlot >= 0 && candidate.VtableSlot >= 0
                        ? candidate.VtableSlot == method.VtableSlot
                        : ReflectionOverrideSignature(candidate) == signature))
                    return candidate;
        }
        return null;
    }
}
