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

    // GetBaseDefinition and inherited attributes walk the same declarations.
    // These rows are neither new lookup sites nor callable body roots. Use
    // definition identity since the emitter recreates open method views.
    private readonly HashSet<(ClassInfo Owner, MethodDefinitionHandle Handle)> _reflectionBaseRows = new();

    private void KeepReflectionBaseRow(MethodInfo level)
    {
        if (level.Handle.IsNil || !_reflectionBaseRows.Add((level.DeclaringClass, level.Handle)))
            return;
        NoteReflectionMetadataOwner(level.DeclaringClass);
        EmitRowOwnerInFull(level.DeclaringClass);
    }

    private void KeepReflectionBaseChain(MethodInfo method)
    {
        if (!method.IsVirtual || method.IsStatic || method.IsNewSlot || method.Handle.IsNil
            || method.DeclaringClass.IsInterface)
            return;
        if (method.Context.MethodArgs.Length != 0)
            method = GenericMethodDefinition(method.DeclaringClass, method.Handle);
        while (ReflectionBaseMethod(method) is { } parent)
        {
            KeepReflectionBaseRow(parent);
            method = parent;
        }
    }

    // ECMA sequence 0 is the return parameter. A null sequence denotes all
    // ordinary parameters when an array has crossed a field or opaque call.
    private void ReachParameterAttributes(MethodInfo method, long? sequence, bool inherit,
        List<AttributeFilter>? admitted, bool construct, List<AttributeFilter>? inherited = null)
    {
        // Suppression of an inherited attribute is per position, not per method.
        var seen = inherit ? new Dictionary<int, HashSet<ClassInfo>>() : null;
        for (MethodInfo? level = method; level is { Handle.IsNil: false };
            level = inherit ? ReflectionBaseMethod(level) : null)
        {
            bool declared = level == method;
            if (!declared)
                KeepReflectionBaseRow(level);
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

    private MethodInfo? ReflectionBaseMethod(MethodInfo method)
    {
        if (!method.IsVirtual || method.IsStatic || method.IsNewSlot || method.DeclaringClass.IsInterface)
            return null;
        string? signature = null;
        for (var level = CompleteReflectionDefinitionOwner(method.DeclaringClass).BaseClass; level is not null;
            level = CompleteReflectionDefinitionOwner(level).BaseClass)
        {
            if (level.Handle.IsNil) continue;
            EnsureCompleted(level);
            foreach (var candidate in LookupMethods(level))
                if (candidate.IsVirtual && !candidate.IsStatic && candidate.Name == method.Name
                    && (method.VtableSlot >= 0 && candidate.VtableSlot >= 0
                        ? candidate.VtableSlot == method.VtableSlot
                        : ReflectionOverrideSignature(candidate) == (signature ??= ReflectionOverrideSignature(method))))
                    return candidate;
        }
        return null;
    }
}
