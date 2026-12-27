using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // The locale inventory comes from the platform. Keep all other invariant
    // branch decisions intact, including parsing and casing elsewhere in CoreLib.
    internal static bool FoldCultureQuery(MethodInfo caller, string owner, string name, bool fallback) =>
        name == "get_Invariant" && owner == "System.Globalization.GlobalizationMode"
        && caller.Name == "GetCultureInfo" && IsCultureIdentityBody(caller) ? false : fallback;

    // CultureInfo owns a native payload. Collapse only an adjacent, private
    // _cultureData read and a known query. The payload can never escape into
    // generated code as a managed CultureData object.
    internal static string? LocaleQuery(MethodInfo caller, List<Instruction> instructions, int index)
    {
        if (!IsCultureIdentityBody(caller) || (uint)index >= (uint)instructions.Count) return null;
        var call = instructions[index];
        if (call.OpCode is not (ILOpCode.Callvirt or ILOpCode.Call) || (uint)call.Token >> 24 != 0x06) return null;
        var reader = caller.Module.Reader;
        var target = reader.GetMethodDefinition((MethodDefinitionHandle)SRME.EntityHandle(call.Token));
        var owner = target.GetDeclaringType();
        var type = reader.GetTypeDefinition(owner);
        if (!reader.StringComparer.Equals(type.Namespace, "System.Globalization") || !type.GetDeclaringType().IsNil
            || type.GetGenericParameters().Count != 0 || target.GetGenericParameters().Count != 0
            || target.RelativeVirtualAddress == 0 || target.ImplAttributes != MethodImplAttributes.IL) return null;
        string name = reader.GetString(target.Name);
        var sig = reader.GetBlobReader(target.Signature);
        if (call.OpCode == ILOpCode.Call && (target.Attributes & MethodAttributes.Static) != 0)
        {
            if (caller.Name == "GetCultureInfo" && name == "IcuIsEnsurePredefinedLocaleName"
                && reader.StringComparer.Equals(type.Name, "CultureData")
                && sig.RemainingBytes == 4 && sig.ReadByte() == 0 && sig.ReadByte() == 1
                && sig.ReadByte() == (byte)SignatureTypeCode.Boolean && sig.ReadByte() == (byte)SignatureTypeCode.String)
                return name;
            if (caller.Name == "get_Parent" && owner == caller.DeclaringClass.Handle && name == "CreateCultureInfoNoThrow"
                && sig.ReadByte() == 0 && sig.ReadByte() == 2 && sig.ReadByte() == (byte)SignatureTypeKind.Class
                && sig.ReadTypeHandle() == owner && sig.RemainingBytes == 2
                && sig.ReadByte() == (byte)SignatureTypeCode.String && sig.ReadByte() == (byte)SignatureTypeCode.Boolean)
                return name;
            return null;
        }
        if (index == 0 || call.OpCode != ILOpCode.Callvirt || !reader.StringComparer.Equals(type.Name, "CultureData")
            || (target.Attributes & (MethodAttributes.Static | MethodAttributes.Virtual)) != 0
            || sig.RemainingBytes != 3 || sig.ReadByte() != 0x20 || sig.ReadByte() != 0) return null;
        var fieldRead = instructions[index - 1];
        if (fieldRead.OpCode != ILOpCode.Ldfld || (uint)fieldRead.Token >> 24 != 0x04) return null;
        var field = reader.GetFieldDefinition((FieldDefinitionHandle)SRME.EntityHandle(fieldRead.Token));
        var storage = reader.GetBlobReader(field.Signature);
        if (field.GetDeclaringType() != caller.DeclaringClass.Handle || !reader.StringComparer.Equals(field.Name, "_cultureData")
            || (field.Attributes & FieldAttributes.Static) != 0 || storage.ReadByte() != (byte)SignatureKind.Field
            || storage.ReadByte() != (byte)SignatureTypeKind.Class || storage.ReadTypeHandle() != owner
            || storage.RemainingBytes != 0) return null;
        return (caller.Name, name, (SignatureTypeCode)sig.ReadByte()) switch
        {
            ("get_Parent", "get_ParentName", SignatureTypeCode.String) => name,
            ("get_EnglishName", "get_EnglishName", SignatureTypeCode.String) => name,
            ("get_UseUserOverride" or "get_Parent", "get_UseUserOverride", SignatureTypeCode.Boolean) => name,
            _ => null
        };
    }
}

internal sealed partial class MethodCompiler
{
    private bool TryLocaleQuery(List<Instruction> instructions, int index, out int consumed)
    {
        consumed = 0;
        if (!CoreIntrinsicTypeMaps.IsCultureIdentityName(_method.Name) ||
            !CoreIntrinsics.IsCultureIdentityBody(_method)) return false;
        var op = instructions[index].OpCode;
        if (op is ILOpCode.Ldfld or ILOpCode.Ldflda)
        {
            var (owner, field) = ResolveField(instructions[index].Token, op);
            if (owner != _method.DeclaringClass || field.IsStatic) return false;
            if (field.Name == "_parent" && _method.Name == "get_Parent" && field.Type.Class == owner)
            {
                string culture = Cast(Pop(), "const Dn2CppNumberFormatInfo*");
                Push(StackKind.Ptr, "Dn2CppObject**", $"dn2cpp_culture_parent_slot(dn2cpp_null_check({culture}))");
                if (op == ILOpCode.Ldfld) EmitVolatileRead(field.Type, Pop());
                Top = Top with { StaticType = op == ILOpCode.Ldflda ? TypeDesc.MakeByRef(field.Type) : field.Type };
                return true;
            }
            if (field.Name == "_name" && field.Type.IsString && op == ILOpCode.Ldfld && _method.Name == "get_Parent")
            {
                string culture = Cast(Pop(), "const Dn2CppNumberFormatInfo*");
                Push(StackKind.Ref, "Dn2CppString*", $"dn2cpp_culture_name(dn2cpp_null_check({culture}))");
                return true;
            }
            if (field.Name != "_cultureData" || op != ILOpCode.Ldfld) return false;
            consumed = 1;
        }
        else if (op != ILOpCode.Call) return false;
        var query = CoreIntrinsics.LocaleQuery(_method, instructions, index + consumed);
        if (query == null || (consumed != 0 && _labels.Contains(instructions[index + consumed].Offset))) return false;
        if (query == "IcuIsEnsurePredefinedLocaleName")
        {
            string name = Cast(Pop(), "Dn2CppString*");
            Push(StackKind.I4, "int32_t", $"dn2cpp_culture_is_predefined({name})");
        }
        else if (query == "CreateCultureInfoNoThrow")
        {
            string use = Cast(Pop(), "int32_t");
            string parent = Cast(Pop(), "Dn2CppString*");
            Push(StackKind.Ref, "const Dn2CppNumberFormatInfo*", $"dn2cpp_culture_try_new_name({parent}, {use} != 0)");
            Top = Top with { StaticType = _method.Signature.ReturnType };
        }
        else
        {
            string culture = Cast(Pop(), "const Dn2CppNumberFormatInfo*");
            if (query == "get_UseUserOverride")
                Push(StackKind.I4, "int32_t", $"dn2cpp_culture_use_user_override(dn2cpp_null_check({culture}))");
            else
            {
                string api = query == "get_ParentName" ? "dn2cpp_culture_parent_name" : "dn2cpp_culture_english_name";
                Push(StackKind.Ref, "Dn2CppString*", $"{api}(dn2cpp_null_check({culture}))");
            }
        }
        Comp.NoteBoundary(_method, "locale-query", query == "CreateCultureInfoNoThrow"
            ? "System.Globalization.CultureInfo" : "System.Globalization.CultureData", query);
        return true;
    }
}
