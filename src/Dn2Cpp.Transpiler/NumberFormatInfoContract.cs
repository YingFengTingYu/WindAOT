using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

// CoreLib owns value checks and their order relative to VerifyWritable.
// The native numeric payload owns the field written by each setter.
internal static class NumberFormatInfoContract
{
    internal const string Owner = "System.Globalization.NumberFormatInfo";

    internal readonly record struct Field(string Managed, string Native, PrimitiveTypeCode Type = PrimitiveTypeCode.Int32);

    internal static Field? Slot(string setter) => setter switch
    {
        "set_NumberDecimalDigits" => new("_numberDecimalDigits", "numberDigits"),
        "set_CurrencyDecimalDigits" => new("_currencyDecimalDigits", "currencyDigits"),
        "set_PercentDecimalDigits" => new("_percentDecimalDigits", "percentDigits"),
        "set_NumberNegativePattern" => new("_numberNegativePattern", "numberNegPattern"),
        "set_CurrencyPositivePattern" => new("_currencyPositivePattern", "currencyPosPattern"),
        "set_CurrencyNegativePattern" => new("_currencyNegativePattern", "currencyNegPattern"),
        "set_PercentPositivePattern" => new("_percentPositivePattern", "percentPosPattern"),
        "set_PercentNegativePattern" => new("_percentNegativePattern", "percentNegPattern"),
        "set_PercentDecimalSeparator" => new("_percentDecimalSeparator", "percentDecimal", PrimitiveTypeCode.String),
        "set_PercentGroupSeparator" => new("_percentGroupSeparator", "percentGroup", PrimitiveTypeCode.String),
        "set_PercentSymbol" => new("_percentSymbol", "percentSymbol", PrimitiveTypeCode.String),
        "set_PerMilleSymbol" => new("_perMilleSymbol", "perMilleSymbol", PrimitiveTypeCode.String),
        _ => null,
    };

    internal static bool IsName(string? owner, string name) =>
        owner == Owner && (name == "VerifyWritable" || Slot(name) is not null);

    internal static bool IsDefinition(MetadataReader reader, MethodDefinitionHandle handle, string name)
    {
        if (handle.IsNil || !reader.IsAssembly
            || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, "System.Private.CoreLib"))
            return false;
        var method = reader.GetMethodDefinition(handle);
        var owner = reader.GetTypeDefinition(method.GetDeclaringType());
        bool verify = name == "VerifyWritable";
        var slot = Slot(name);
        var flags = verify ? MethodAttributes.Private : MethodAttributes.Public | MethodAttributes.SpecialName;
        if ((!verify && slot is null) || !reader.StringComparer.Equals(method.Name, name)
            || !reader.StringComparer.Equals(owner.Namespace, "System.Globalization")
            || !reader.StringComparer.Equals(owner.Name, "NumberFormatInfo") || !owner.GetDeclaringType().IsNil
            || owner.GetGenericParameters().Count != 0 || method.GetGenericParameters().Count != 0
            || method.Attributes != (flags | MethodAttributes.HideBySig)
            || method.ImplAttributes != MethodImplAttributes.IL || method.RelativeVirtualAddress == 0)
            return false;
        var signature = reader.GetBlobReader(method.Signature);
        return signature.RemainingBytes == (verify ? 3 : 4) && signature.ReadByte() == 0x20
            && signature.ReadByte() == (verify ? 0 : 1) && signature.ReadByte() == (byte)PrimitiveTypeCode.Void
            && (verify || slot is { } field && signature.ReadByte() == (byte)field.Type);
    }
}
