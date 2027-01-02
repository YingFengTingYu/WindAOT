using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static class FeatureGuardMetadata
{
    private const string Diagnostics = "System.Diagnostics.CodeAnalysis.";
    internal const string AttributeName = Diagnostics + "FeatureGuardAttribute";
    internal const string SwitchAttributeName = Diagnostics + "FeatureSwitchDefinitionAttribute";
    internal const string StackTraceSwitch = "System.Diagnostics.StackTrace.IsSupported";
    internal const string ResourceKeysSwitch = "System.Resources.UseSystemResourceKeys";
    internal const string StartupHookSwitch = "System.StartupHookProvider.IsSupported";
    internal const string AndroidNativeHttpSwitch = "System.Net.Http.UseNativeHttpHandler";

    // Only switches backed by a native implementation use this path. Do not
    // turn arbitrary runtime properties into ILLink substitutions.
    internal static bool NativeSetting(string name, bool fallback, IReadOnlyDictionary<string, bool> features,
        IReadOnlyDictionary<string, string>? properties)
    {
        bool hasFeature = features.TryGetValue(name, out bool feature);
        if (properties == null || !properties.TryGetValue(name, out string? text))
            return hasFeature ? feature : fallback;
        if (!bool.TryParse(text, out bool value))
            throw new ArgumentException($"Use true or false for '{name}'.");
        if (hasFeature && feature != value)
            throw new ArgumentException($"--feature {name} conflicts with the target runtime property.");
        return value;
    }
    private const string ExpressionDelegateSwitch = "System.Linq.Expressions.CanEmitObjectArrayDelegate";
    private const string RequiresDynamicCode = Diagnostics + "RequiresDynamicCodeAttribute";

    // A feature setting is an explicit ILLink-style substitution. An AppContext
    // default or an adjacent runtimeconfig value alone is not a trimming contract.
    internal static void ValidateSwitch(string name, bool value)
    {
        if (string.IsNullOrWhiteSpace(name) || name[0] == '-' || name != name.Trim())
            throw new ArgumentException("Use a nonempty feature name.");
        if (name == "System.Globalization.Invariant")
            throw new ArgumentException("Use --invariant-globalization for " + name + ".");
        if (name == "System.Globalization.PredefinedCulturesOnly")
            throw new ArgumentException("Use --predefined-cultures-only for " + name + ".");
        if (value && name is "System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported"
            or "System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled"
            or ExpressionDelegateSwitch)
            throw new ArgumentException("An AOT build cannot enable " + name + ".");
    }

    internal static IEnumerable<(MethodDefinitionHandle Getter, bool? Setting)> FoldedGetters(
        MetadataReader reader, IReadOnlyDictionary<string, bool> switches)
    {
        foreach (var handle in reader.PropertyDefinitions)
        {
            var property = reader.GetPropertyDefinition(handle);
            if (!IsStaticBooleanSignature(reader, property.Signature, SignatureKind.Property))
                continue;
            var accessors = property.GetAccessors();
            if (accessors.Getter.IsNil || !accessors.Setter.IsNil)
                continue;
            var getter = reader.GetMethodDefinition(accessors.Getter);
            // A constrained static-virtual call selects its implementation at dispatch.
            const MethodAttributes getterFlags = MethodAttributes.Static | MethodAttributes.SpecialName;
            if ((getter.Attributes & (getterFlags | MethodAttributes.Virtual)) != getterFlags
                || !IsStaticBooleanSignature(reader, getter.Signature))
                continue;
            // An explicit FeatureSwitchDefinition owns the property, including
            // when the switch is absent. Never infer it from a FeatureGuard.
            if (SwitchName(reader, property, out bool requiresDynamicCode) is { } name)
            {
                if (switches.TryGetValue(name, out bool value))
                    yield return (accessors.Getter, value);
                else if (IsExpressionDelegateSwitch(reader, getter, name))
                    yield return (accessors.Getter, null);
            }
            else if (requiresDynamicCode)
                yield return (accessors.Getter, null);
        }
    }

    private static string? SwitchName(MetadataReader reader, PropertyDefinition property, out bool requiresDynamicCode)
    {
        requiresDynamicCode = false;
        foreach (var handle in property.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            switch (PreservationReader.AttributeTypeName(reader, attribute))
            {
                case SwitchAttributeName:
                    if (FixedArgument(reader, attribute, "System.String") is { } name)
                        return name;
                    break;
                case AttributeName:
                    if (FixedArgument(reader, attribute, "System.Type") is { } type
                        && (type == RequiresDynamicCode || type.StartsWith(RequiresDynamicCode + ",", StringComparison.Ordinal)))
                        requiresDynamicCode = true;
                    break;
            }
        }
        return null;
    }

    // ILCompiler configures this feature switch to false in NativeAOT.
    // Match both the assembly and the exact framework switch. Never redirect a
    // user-defined switch or disable expression interpretation itself.
    private static bool IsExpressionDelegateSwitch(MetadataReader reader, MethodDefinition getter, string name)
    {
        if (name != ExpressionDelegateSwitch
            || !reader.StringComparer.Equals(getter.Name, "get_CanEmitObjectArrayDelegate")
            || !reader.IsAssembly || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, "System.Linq.Expressions"))
            return false;
        var type = reader.GetTypeDefinition(getter.GetDeclaringType());
        return reader.StringComparer.Equals(type.Namespace, "System.Dynamic.Utils")
            && reader.StringComparer.Equals(type.Name, "DelegateHelpers") && type.GetDeclaringType().IsNil;
    }

    internal static bool IsStaticBooleanSignature(MetadataReader reader, BlobHandle signature,
        SignatureKind kind = SignatureKind.Method)
    {
        var blob = reader.GetBlobReader(signature);
        return blob.Length == 3 && blob.ReadByte() == (byte)kind
            && blob.ReadByte() == 0 && blob.ReadByte() == (byte)SignatureTypeCode.Boolean;
    }

    private static string? FixedArgument(MetadataReader reader, CustomAttribute attribute, string parameterType)
    {
        var constructor = attribute.Constructor;
        try
        {
            var signature = constructor.Kind == HandleKind.MethodDefinition
                ? reader.GetMethodDefinition((MethodDefinitionHandle)constructor).DecodeSignature(RawSignatureProvider.Instance, null)
                : reader.GetMemberReference((MemberReferenceHandle)constructor).DecodeMethodSignature(RawSignatureProvider.Instance, null);
            if (signature.Header.RawValue != 0x20 || signature.ReturnType != "System.Void"
                || signature.ParameterTypes is not [var parameter] || parameter != parameterType)
                return null;
            var value = reader.GetBlobReader(attribute.Value);
            if (value.ReadUInt16() != 1) return null;
            string? argument = value.ReadSerializedString();
            return value.RemainingBytes >= sizeof(ushort) ? argument : null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }
}
