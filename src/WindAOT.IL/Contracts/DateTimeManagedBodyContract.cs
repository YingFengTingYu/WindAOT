using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// Shared with ILDiet: these managed bodies use the runtime-mapped value fields.
internal static class DateTimeManagedBodyContract
{
    internal static bool IsName(string owner, string name) => owner switch
    {
        "System.DateOnly" => name is "Deconstruct" or "GetEquivalentDateTime" or "ToString",
        "System.TimeOnly" => name == "ToString",
        "System.DateTimeOffset" => name is "Equals" or ".ctor" or "ToString",
        "System.DateTime" => name is "TryAddTicks" or "TryCreate" or ".ctor" or "GetDate"
            or "CreateUnchecked" or "get_InternalKind" or "get_UTicks" or "get_DaysToMonth365" or "get_DaysToMonth366"
            or "ToString" or "TryFormat" or "Parse" or "TryParse" or "ParseExact" or "TryParseExact"
            or "GetDateTimeFormats" or "ToShortDateString" or "ToLongDateString" or "ToShortTimeString" or "ToLongTimeString"
            or "DaysToYear" or "TimeToTicks" or "ThrowTicksOutOfRange" or "ThrowMicrosecondOutOfRange",
        _ => false,
    };

    private static bool Byte(ref BlobReader blob, byte value) =>
        blob.RemainingBytes > 0 && blob.ReadByte() == value;

    private static bool Primitive(ref BlobReader blob, PrimitiveTypeCode value) => Byte(ref blob, (byte)value);

    private static bool NamedValue(ref BlobReader blob, MetadataReader reader, string name, int arity = 0)
    {
        if (!Byte(ref blob, 0x11) || !blob.TryReadCompressedInteger(out int token)
            || (token & 3) != 0 || (token >> 2) == 0
            || (token >> 2) > reader.TypeDefinitions.Count) return false;
        var type = reader.GetTypeDefinition(SRME.TypeDefinitionHandle(token >> 2));
        if (!type.GetDeclaringType().IsNil || type.GetGenericParameters().Count != arity
            || !reader.StringComparer.Equals(type.Namespace, "System") || !reader.StringComparer.Equals(type.Name, name)
            || (type.Attributes & TypeAttributes.Interface) != 0 || type.BaseType.Kind != HandleKind.TypeDefinition)
            return false;
        var baseType = reader.GetTypeDefinition((TypeDefinitionHandle)type.BaseType);
        return baseType.GetDeclaringType().IsNil && reader.StringComparer.Equals(baseType.Namespace, "System")
            && reader.StringComparer.Equals(baseType.Name, name == "DateTimeKind" ? "Enum" : "ValueType");
    }

    private static bool SerializationType(ref BlobReader blob, MetadataReader reader, string name, bool value)
    {
        if (!Byte(ref blob, (byte)(value ? SignatureTypeKind.ValueType : SignatureTypeKind.Class))
            || !blob.TryReadCompressedInteger(out int token) || (token & 3) != 0
            || (token >> 2) == 0 || (token >> 2) > reader.TypeDefinitions.Count) return false;
        var type = reader.GetTypeDefinition(SRME.TypeDefinitionHandle(token >> 2));
        if (!type.GetDeclaringType().IsNil || type.GetGenericParameters().Count != 0
            || !reader.StringComparer.Equals(type.Namespace, "System.Runtime.Serialization")
            || !reader.StringComparer.Equals(type.Name, name) || type.BaseType.Kind != HandleKind.TypeDefinition) return false;
        var parent = reader.GetTypeDefinition((TypeDefinitionHandle)type.BaseType);
        return parent.GetDeclaringType().IsNil && reader.StringComparer.Equals(parent.Namespace, "System")
            && reader.StringComparer.Equals(parent.Name, value ? "ValueType" : "Object");
    }

    private static bool FormatProvider(ref BlobReader blob, MetadataReader reader)
    {
        if (!Byte(ref blob, (byte)SignatureTypeKind.Class) || !blob.TryReadCompressedInteger(out int token)
            || (token & 3) != 0 || (token >> 2) == 0 || (token >> 2) > reader.TypeDefinitions.Count) return false;
        var type = reader.GetTypeDefinition(SRME.TypeDefinitionHandle(token >> 2));
        return type.GetDeclaringType().IsNil && type.GetGenericParameters().Count == 0
            && (type.Attributes & TypeAttributes.Interface) != 0
            && reader.StringComparer.Equals(type.Namespace, "System")
            && reader.StringComparer.Equals(type.Name, "IFormatProvider");
    }

    private static bool FormatSpan(ref BlobReader blob, MetadataReader reader, bool destination)
    {
        if (!Byte(ref blob, 0x15) || !NamedValue(ref blob, reader, destination ? "Span`1" : "ReadOnlySpan`1", 1)
            || !Byte(ref blob, 1) || blob.RemainingBytes == 0) return false;
        var element = (PrimitiveTypeCode)blob.ReadByte();
        return element == PrimitiveTypeCode.Char || destination && element == PrimitiveTypeCode.Byte;
    }

    // DateTime has one parser for strings and spans. The exact overloads take
    // a matching format argument or a string array, followed by provider/styles.
    private static bool ParseSignature(MetadataReader reader, string name, BlobReader blob)
    {
        bool exact = name is "ParseExact" or "TryParseExact";
        bool tryParse = name is "TryParse" or "TryParseExact";
        if (!Byte(ref blob, 0) || !blob.TryReadCompressedInteger(out int count)
            || !(tryParse ? Primitive(ref blob, PrimitiveTypeCode.Boolean) : NamedValue(ref blob, reader, "DateTime")))
            return false;

        var input = blob;
        bool span = FormatSpan(ref input, reader, destination: false);
        if (span) blob = input;
        else if (!Primitive(ref blob, PrimitiveTypeCode.String)) return false;

        int options = count - 1 - (tryParse ? 1 : 0);
        if (exact)
        {
            options--;
            var formats = blob;
            bool multiple = Byte(ref formats, 0x1D) && Primitive(ref formats, PrimitiveTypeCode.String);
            if (multiple) blob = formats;
            else if (!(span ? FormatSpan(ref blob, reader, destination: false) : Primitive(ref blob, PrimitiveTypeCode.String)))
                return false;
            if (options != 2 && !(options == 1 && !tryParse && !span && !multiple)) return false;
        }
        else if (options is < 0 or > 2 || (options == 0 && span && !tryParse)) return false;
        return (options == 0 || FormatProvider(ref blob, reader))
            && (options < 2 || DateTimeFormatInfoManagedBodyContract.NamedEnum(ref blob, reader, "System.Globalization", "DateTimeStyles"))
            && (!tryParse || DateTimeRef(ref blob, reader)) && blob.RemainingBytes == 0;
    }

    private static bool Int32Ref(ref BlobReader blob) =>
        Byte(ref blob, 0x10) && Primitive(ref blob, PrimitiveTypeCode.Int32);

    private static bool DateTimeRef(ref BlobReader blob, MetadataReader reader) =>
        Byte(ref blob, 0x10) && NamedValue(ref blob, reader, "DateTime");

    private static bool Header(ref BlobReader blob, bool instance, int count) =>
        Byte(ref blob, instance ? (byte)0x20 : (byte)0) && Byte(ref blob, (byte)count);

    private static bool Signature(MetadataReader reader, string owner, string name, BlobReader blob,
        out MethodAttributes attributes, out MethodImplAttributes implementation)
    {
        attributes = MethodAttributes.Assembly | MethodAttributes.HideBySig;
        implementation = MethodImplAttributes.IL;
        bool matched;
        if (owner == "System.DateTimeOffset" && name != "ToString")
        {
            if (name == ".ctor")
            {
                attributes = MethodAttributes.Public | MethodAttributes.HideBySig
                    | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
                // The other nine-argument overload takes Calendar in place of microsecond.
                if (!Header(ref blob, true, 9) || !Primitive(ref blob, PrimitiveTypeCode.Void)) return false;
                for (int i = 0; i < 8; i++)
                    if (!Primitive(ref blob, PrimitiveTypeCode.Int32)) return false;
                return NamedValue(ref blob, reader, "TimeSpan") && blob.RemainingBytes == 0;
            }
            attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig;
            return Header(ref blob, false, 2) && Primitive(ref blob, PrimitiveTypeCode.Boolean)
                && NamedValue(ref blob, reader, "DateTimeOffset") && NamedValue(ref blob, reader, "DateTimeOffset")
                && blob.RemainingBytes == 0;
        }
        if (owner == "System.DateOnly" && name != "ToString")
        {
            if (name == "Deconstruct")
            {
                attributes = MethodAttributes.Public | MethodAttributes.HideBySig;
                matched = Header(ref blob, true, 3) && Primitive(ref blob, PrimitiveTypeCode.Void)
                    && Int32Ref(ref blob) && Int32Ref(ref blob) && Int32Ref(ref blob);
            }
            else
                matched = Header(ref blob, true, 0) && NamedValue(ref blob, reader, "DateTime");
            return matched && blob.RemainingBytes == 0;
        }
        switch (name)
        {
            case "GetDateTimeFormats":
            {
                attributes = MethodAttributes.Public | MethodAttributes.HideBySig;
                if (!Byte(ref blob, 0x20) || !blob.TryReadCompressedInteger(out int count)
                    || !Byte(ref blob, (byte)SignatureTypeCode.SZArray) || !Primitive(ref blob, PrimitiveTypeCode.String))
                    return false;
                if (count == 0) return blob.RemainingBytes == 0;
                var first = blob;
                if (count == 1 && Primitive(ref first, PrimitiveTypeCode.Char)) return first.RemainingBytes == 0;
                matched = (count == 1 || count == 2 && Primitive(ref blob, PrimitiveTypeCode.Char))
                    && FormatProvider(ref blob, reader);
                break;
            }
            case "ToShortDateString" or "ToLongDateString" or "ToShortTimeString" or "ToLongTimeString":
                attributes = MethodAttributes.Public | MethodAttributes.HideBySig;
                matched = Header(ref blob, true, 0) && Primitive(ref blob, PrimitiveTypeCode.String);
                break;
            case "ToString":
            {
                if (!Byte(ref blob, 0x20) || !blob.TryReadCompressedInteger(out int count)
                    || !Primitive(ref blob, PrimitiveTypeCode.String)) return false;
                attributes = MethodAttributes.Public | MethodAttributes.HideBySig;
                if (count == 0)
                {
                    attributes |= MethodAttributes.Virtual;
                    return blob.RemainingBytes == 0;
                }
                var single = blob;
                if (count == 1 && Primitive(ref single, PrimitiveTypeCode.String))
                    return single.RemainingBytes == 0;
                // Only DateTime.ToString(IFormatProvider) also implements IConvertible.
                if (count == 2 || owner == "System.DateTime")
                    attributes |= MethodAttributes.Final | MethodAttributes.Virtual | MethodAttributes.NewSlot;
                matched = (count == 1 || count == 2 && Primitive(ref blob, PrimitiveTypeCode.String))
                    && FormatProvider(ref blob, reader);
                break;
            }
            case "TryFormat":
                attributes = MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.Virtual
                    | MethodAttributes.NewSlot | MethodAttributes.HideBySig;
                matched = Header(ref blob, true, 4) && Primitive(ref blob, PrimitiveTypeCode.Boolean)
                    && FormatSpan(ref blob, reader, destination: true) && Int32Ref(ref blob)
                    && FormatSpan(ref blob, reader, destination: false) && FormatProvider(ref blob, reader);
                break;
            case "Parse" or "TryParse" or "ParseExact" or "TryParseExact":
                attributes = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig;
                return ParseSignature(reader, name, blob);
            case "TryAddTicks":
                matched = Header(ref blob, true, 2) && Primitive(ref blob, PrimitiveTypeCode.Boolean)
                    && Primitive(ref blob, PrimitiveTypeCode.Int64) && DateTimeRef(ref blob, reader);
                break;
            case "TryCreate":
                attributes |= MethodAttributes.Static;
                matched = Header(ref blob, false, 8) && Primitive(ref blob, PrimitiveTypeCode.Boolean);
                for (int i = 0; i < 7 && matched; i++) matched = Primitive(ref blob, PrimitiveTypeCode.Int32);
                matched = matched && DateTimeRef(ref blob, reader);
                break;
            case ".ctor":
            {
                var local = blob;
                matched = Header(ref local, true, 3) && Primitive(ref local, PrimitiveTypeCode.Void)
                    && Primitive(ref local, PrimitiveTypeCode.Int64) && NamedValue(ref local, reader, "DateTimeKind")
                    && Primitive(ref local, PrimitiveTypeCode.Boolean) && local.RemainingBytes == 0;
                attributes |= MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
                if (matched) { blob = local; break; }
                attributes = MethodAttributes.Private | MethodAttributes.HideBySig
                    | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
                var serialization = blob;
                if (Header(ref serialization, true, 2) && Primitive(ref serialization, PrimitiveTypeCode.Void)
                    && SerializationType(ref serialization, reader, "SerializationInfo", false)
                    && SerializationType(ref serialization, reader, "StreamingContext", true))
                {
                    blob = serialization;
                    matched = true;
                    break;
                }
                matched = Header(ref blob, true, 1) && Primitive(ref blob, PrimitiveTypeCode.Void)
                    && Primitive(ref blob, PrimitiveTypeCode.UInt64);
                break;
            }
            case "GetDate":
            {
                var instance = blob;
                matched = Header(ref instance, true, 3) && Primitive(ref instance, PrimitiveTypeCode.Void)
                    && Int32Ref(ref instance) && Int32Ref(ref instance) && Int32Ref(ref instance)
                    && instance.RemainingBytes == 0;
                if (matched) { blob = instance; break; }
                attributes = MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig;
                matched = Header(ref blob, false, 4) && Primitive(ref blob, PrimitiveTypeCode.Void)
                    && Primitive(ref blob, PrimitiveTypeCode.UInt64)
                    && Int32Ref(ref blob) && Int32Ref(ref blob) && Int32Ref(ref blob);
                break;
            }
            case "CreateUnchecked":
                attributes |= MethodAttributes.Static;
                matched = Header(ref blob, false, 1) && NamedValue(ref blob, reader, "DateTime")
                    && Primitive(ref blob, PrimitiveTypeCode.Int64);
                break;
            case "get_InternalKind" or "get_UTicks":
                attributes = MethodAttributes.Private | MethodAttributes.HideBySig | MethodAttributes.SpecialName;
                matched = Header(ref blob, true, 0) && Primitive(ref blob, PrimitiveTypeCode.UInt64);
                break;
            case "get_DaysToMonth365" or "get_DaysToMonth366":
                attributes |= MethodAttributes.Static | MethodAttributes.SpecialName;
                matched = Header(ref blob, false, 0) && Byte(ref blob, 0x15)
                    && NamedValue(ref blob, reader, "ReadOnlySpan`1", 1) && Byte(ref blob, 1)
                    && Primitive(ref blob, PrimitiveTypeCode.UInt32);
                break;
            case "DaysToYear":
                attributes = MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig;
                implementation = MethodImplAttributes.AggressiveInlining;
                matched = Header(ref blob, false, 1) && Primitive(ref blob, PrimitiveTypeCode.UInt32)
                    && Primitive(ref blob, PrimitiveTypeCode.UInt32);
                break;
            case "TimeToTicks":
                attributes = MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig;
                implementation = MethodImplAttributes.AggressiveInlining;
                matched = Header(ref blob, false, 3) && Primitive(ref blob, PrimitiveTypeCode.UInt64)
                    && Primitive(ref blob, PrimitiveTypeCode.Int32) && Primitive(ref blob, PrimitiveTypeCode.Int32)
                    && Primitive(ref blob, PrimitiveTypeCode.Int32);
                break;
            case "ThrowMicrosecondOutOfRange":
                attributes |= MethodAttributes.Static;
                matched = Header(ref blob, false, 0) && Primitive(ref blob, PrimitiveTypeCode.Void);
                break;
            default:
                attributes = MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig;
                matched = Header(ref blob, false, 0) && Primitive(ref blob, PrimitiveTypeCode.Void);
                break;
        }
        return matched && blob.RemainingBytes == 0;
    }

    internal static bool IsDefinition(MetadataReader reader, MethodDefinitionHandle handle, string owner, string name)
    {
        if (!IsName(owner, name) || handle.IsNil || !reader.IsAssembly
            || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, "System.Private.CoreLib")) return false;
        var method = reader.GetMethodDefinition(handle);
        var type = reader.GetTypeDefinition(method.GetDeclaringType());
        if (!reader.StringComparer.Equals(type.Namespace, "System")
            || !reader.StringComparer.Equals(type.Name, owner.Substring(7))
            || !type.GetDeclaringType().IsNil || type.GetGenericParameters().Count != 0
            || (type.Attributes & (TypeAttributes.Interface | TypeAttributes.Abstract | TypeAttributes.Sealed)) != TypeAttributes.Sealed
            || type.BaseType.Kind != HandleKind.TypeDefinition) return false;
        var baseType = reader.GetTypeDefinition((TypeDefinitionHandle)type.BaseType);
        return baseType.GetDeclaringType().IsNil && reader.StringComparer.Equals(baseType.Namespace, "System")
            && reader.StringComparer.Equals(baseType.Name, "ValueType") && reader.StringComparer.Equals(method.Name, name)
            && method.GetGenericParameters().Count == 0 && method.RelativeVirtualAddress != 0
            && Signature(reader, owner, name, reader.GetBlobReader(method.Signature), out var attributes, out var implementation)
            && method.Attributes == attributes && method.ImplAttributes == implementation;
    }
}
