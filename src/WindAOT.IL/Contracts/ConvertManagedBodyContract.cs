using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

// ILDiet and the emitter have to agree on the exact CoreLib overloads that
// own IConvertible dispatch, checked conversions and provider-aware parsing.
internal static class ConvertManagedBodyContract
{
    private static SignatureTypeCode PrimitiveResult(string name) => name switch
    {
        "ToBoolean" => SignatureTypeCode.Boolean,
        "ToChar" => SignatureTypeCode.Char,
        "ToSByte" => SignatureTypeCode.SByte,
        "ToByte" => SignatureTypeCode.Byte,
        "ToInt16" => SignatureTypeCode.Int16,
        "ToUInt16" => SignatureTypeCode.UInt16,
        "ToInt32" => SignatureTypeCode.Int32,
        "ToUInt32" => SignatureTypeCode.UInt32,
        "ToInt64" => SignatureTypeCode.Int64,
        "ToUInt64" => SignatureTypeCode.UInt64,
        "ToSingle" => SignatureTypeCode.Single,
        "ToDouble" => SignatureTypeCode.Double,
        _ => 0
    };

    private static bool IsOverflowHelper(string name) =>
        name is "ThrowCharOverflowException" or "ThrowByteOverflowException" or "ThrowSByteOverflowException"
            or "ThrowInt16OverflowException" or "ThrowUInt16OverflowException"
            or "ThrowInt32OverflowException" or "ThrowUInt32OverflowException"
            or "ThrowInt64OverflowException" or "ThrowUInt64OverflowException";

    internal static bool IsName(string? owner, string name) =>
        owner == "System.Convert" && (name is "GetTypeCode" or "IsDBNull" or "ChangeType" or "DefaultToType" or "ToDecimal" or "ToDateTime"
            || PrimitiveResult(name) != 0 || IsOverflowHelper(name));

    // Use the same checked CoreLib entry points for dependency discovery and code generation.
    internal static bool IsMethod(MetadataReader reader, MethodDefinitionHandle handle, string name)
    {
        if (handle.IsNil || !reader.IsAssembly
            || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, "System.Private.CoreLib")) return false;
        var method = reader.GetMethodDefinition(handle);
        var owner = reader.GetTypeDefinition(method.GetDeclaringType());
        bool overflowHelper = IsOverflowHelper(name);
        var access = name == "DefaultToType" ? MethodAttributes.Assembly
            : overflowHelper ? MethodAttributes.Private : MethodAttributes.Public;
        if (!reader.StringComparer.Equals(owner.Namespace, "System") || !reader.StringComparer.Equals(owner.Name, "Convert")
            || !owner.GetDeclaringType().IsNil || owner.GetGenericParameters().Count != 0
            || !reader.StringComparer.Equals(method.Name, name) || method.GetGenericParameters().Count != 0
            || method.Attributes != (access | MethodAttributes.Static | MethodAttributes.HideBySig)
            || method.ImplAttributes != MethodImplAttributes.IL || method.RelativeVirtualAddress == 0) return false;

        var sig = reader.GetBlobReader(method.Signature);
        bool Primitive(SignatureTypeCode code) => sig.RemainingBytes != 0 && sig.ReadByte() == (byte)code;
        bool Named(SignatureTypeKind kind, string typeName)
        {
            if (sig.RemainingBytes < 2 || sig.ReadByte() != (byte)kind
                || sig.ReadTypeHandle() is not { Kind: HandleKind.TypeDefinition, IsNil: false } token) return false;
            var type = reader.GetTypeDefinition((TypeDefinitionHandle)token);
            return type.GetDeclaringType().IsNil && reader.StringComparer.Equals(type.Namespace, "System")
                && reader.StringComparer.Equals(type.Name, typeName);
        }

        bool Target()
        {
            var saved = sig;
            if (Named(SignatureTypeKind.Class, "Type")) return true;
            sig = saved;
            return Named(SignatureTypeKind.ValueType, "TypeCode");
        }

        if (sig.RemainingBytes < 2 || sig.ReadByte() != 0) return false;
        int count = sig.ReadByte();
        bool Source()
        {
            if (sig.RemainingBytes == 0) return false;
            var saved = sig;
            var code = (SignatureTypeCode)sig.ReadByte();
            if (code is SignatureTypeCode.Object or SignatureTypeCode.String)
                return count == 1 || count == 2 && Named(SignatureTypeKind.Class, "IFormatProvider");
            // ECMA-335 II.23.1.16 assigns contiguous codes to Boolean through Double.
            // Decimal and DateTime must be the value types in the same CoreLib.
            if (count != 1) return false;
            if ((byte)code >= (byte)SignatureTypeCode.Boolean && (byte)code <= (byte)SignatureTypeCode.Double)
                return true;
            sig = saved;
            if (Named(SignatureTypeKind.ValueType, "Decimal")) return true;
            sig = saved;
            return Named(SignatureTypeKind.ValueType, "DateTime");
        }

        var result = PrimitiveResult(name);
        bool match = name switch
        {
            "GetTypeCode" => count == 1 && Named(SignatureTypeKind.ValueType, "TypeCode")
                && Primitive(SignatureTypeCode.Object),
            "IsDBNull" => count == 1 && Primitive(SignatureTypeCode.Boolean)
                && Primitive(SignatureTypeCode.Object),
            "ChangeType" => count is 2 or 3 && Primitive(SignatureTypeCode.Object) && Primitive(SignatureTypeCode.Object)
                && Target() && (count == 2 || Named(SignatureTypeKind.Class, "IFormatProvider")),
            "DefaultToType" => count == 3 && Primitive(SignatureTypeCode.Object)
                && Named(SignatureTypeKind.Class, "IConvertible") && Named(SignatureTypeKind.Class, "Type")
                && Named(SignatureTypeKind.Class, "IFormatProvider"),
            "ToDecimal" or "ToDateTime" => Named(SignatureTypeKind.ValueType,
                name == "ToDecimal" ? "Decimal" : "DateTime") && Source(),
            _ when overflowHelper => count == 0 && Primitive(SignatureTypeCode.Void),
            _ => result != 0 && Primitive(result) && Source()
        };
        return match && sig.RemainingBytes == 0;
    }
}
