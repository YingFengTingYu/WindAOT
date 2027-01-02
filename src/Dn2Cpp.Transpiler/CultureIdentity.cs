using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // These CoreLib Windows imports are optional. Do not let their presence in
    // a static import table prevent older systems from reaching the fallback.
    internal static readonly string[] CalendarImports =
        ["GetLocaleInfoEx", "ResolveLocaleName", "GetCalendarInfoEx", "EnumCalendarInfoExEx", "EnumTimeFormatsEx"];

    // Only the locale data providers use the OS-specific date path. Parsing,
    // casing and comparisons keep their existing folds.
    // A null result keeps both CoreLib branches for the optional Windows NLS probe.
    internal static bool? FoldCultureQuery(MethodInfo caller, string owner, string name, bool fallback)
    {
        // The SDK invariant switch is a target decision. In particular the
        // named-culture and CompareInfo exemptions below must not enable ICU.
        var compilation = caller.Module.Owner;
        if (compilation.InvariantGlobalization)
            return fallback;
        // Android's tzdata resolves IANA IDs. Cross-platform ID conversion
        // additionally requires ICU and the two CoreLib globalization imports.
        if (compilation.UseAndroidIcu && owner == "System.Globalization.GlobalizationMode"
            && name == "get_Invariant" && caller.Module.AssemblyName == "System.Private.CoreLib"
            && caller.DeclaringClass.FullName == "System.TimeZoneInfo"
            && caller.Name is "TryConvertIanaIdToWindowsId" or "TryConvertWindowsIdToIanaId")
            return false;
        if (compilation.UseBclNormalization && owner == "System.Globalization.GlobalizationMode"
            && name == "get_Invariant" && caller.Module.AssemblyName == "System.Private.CoreLib"
            && caller.DeclaringClass.FullName == "System.Globalization.Normalization")
            return false;
        if (owner == "System.Globalization.GlobalizationMode" && name == "get_Invariant"
            && IsCollationSpanMethod(caller, core: false))
            return false;
        if (compilation.UseNamedDateData && owner == "System.Globalization.GlobalizationMode"
            && caller.Module.AssemblyName == "System.Private.CoreLib" && caller.Module == caller.DeclaringClass.Module)
        {
            // Japanese eras and the current calendar era require their real named ICU data.
            // Keep the original invariant fallback if the optional PAL cannot load ICU.
            if (compilation.TargetsLinux && compilation.UseIcuDateData && name == "get_Invariant"
                && (IsCalendarCurrentEraBody(caller) || IsJapaneseIcuEraBody(caller)))
                return null;
            if (compilation.UseWindowsDateData && name == "get_Invariant" && caller.DeclaringClass.FullName == "System.Globalization.CultureInfo"
                && caller.Name == "GetUserDefaultLocaleName") return false;
            // DefaultCalendar queries the OS even for CultureData.Invariant.
            // Keep its original Gregorian branch when the old system lacks NLS.
            if (name == "get_Invariant" && (caller.Name == "get_OptionalCalendars" && IsCultureIdentityBody(caller)
                || caller.Name == "get_DefaultCalendar" && caller.DeclaringClass.FullName == "System.Globalization.CultureData"
                    && IsDateTimeFormatInfoCalendarDecodedSignature(caller.Signature, caller.Module)))
                return compilation.UseWindowsDateData ? null : false;
            // Two-digit date parsing uses the selected calendar's OS cutoff.
            // Invariant.iTwoDigitYearMax is expressed in Gregorian years. On Unix
            // the non-invariant managed method returns -1, preserving the calendar's default;
            // Windows keeps both branches for its optional native locale query.
            if (name == "get_Invariant"
                && caller.DeclaringClass.FullName == "System.Globalization.CalendarData"
                && caller.Name == "GetTwoDigitYearMax" && caller.Signature.Header.RawValue == 0
                && caller.Signature.ParameterTypes is [{ Class: { FullName: "System.Globalization.CalendarId" } id }]
                && id.Module == caller.Module && caller.Signature.ReturnType.Primitive == PrimitiveTypeCode.Int32)
                return compilation.UseWindowsDateData ? null : false;
            if (name == "get_Invariant" && caller.DeclaringClass.FullName == "System.Globalization.CultureData"
                && (caller.Name is "GetCultureData" or "CreateCultureData" or "GetCalendar" or "DateSeparator" or "get_LongTimes"
                    or "get_ShortTimes" or "get_FirstDayOfWeek" or "get_TimeSeparator"
                    or "GetLocaleInfoCoreUserOverride" or "GetLocaleInfoCore" or "get_CalendarIds"))
                return false;
            if (compilation.UseWindowsDateData && name == "get_UseNls" && (caller.DeclaringClass.FullName, caller.Name) is
                ("System.Globalization.CultureData", "GetCultureData" or "InitCultureDataCore" or "get_ShouldUseUserOverrideNlsData"
                    or "GetTimeFormatsCore" or "GetLocaleInfoCore")
                or ("System.Globalization.CalendarData", "LoadCalendarDataFromSystemCore" or "GetCalendarsCore"))
                return true;
        }
        return name == "get_Invariant" && owner == "System.Globalization.GlobalizationMode"
            && caller.Name == "GetCultureInfo" && IsCultureIdentityBody(caller) ? false : fallback;
    }

    internal static bool IsCalendarCurrentEraBody(MethodInfo method) =>
        method.Module.AssemblyName == "System.Private.CoreLib" && method.Module == method.DeclaringClass.Module
        && method.DeclaringClass.FullName == "System.Globalization.CalendarData" && method.Name == "GetCalendarCurrentEra"
        && method.IsStatic && method.Signature.Header.RawValue == 0
        && method.Signature.ReturnType.Primitive == PrimitiveTypeCode.Int32
        && method.Signature.ParameterTypes is [{ Class: { FullName: "System.Globalization.Calendar" } calendar }]
        && calendar.Module == method.Module;

    private static bool IsJapaneseIcuEraBody(MethodInfo method) =>
        method.Module.AssemblyName == "System.Private.CoreLib" && method.Module == method.DeclaringClass.Module
        && method.DeclaringClass.FullName == "System.Globalization.JapaneseCalendar" && method.Name == "IcuGetJapaneseEras"
        && method.IsStatic && method.Signature.Header.RawValue == 0 && method.Signature.ParameterTypes.Length == 0
        && method.Signature.ReturnType is { Kind: TypeKind.SZArray, Element.Class: { FullName: "System.Globalization.EraInfo" } era }
        && era.Module == method.Module;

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

internal sealed partial class Compilation
{
    internal (MethodInfo Validate, MethodInfo Normalize)? InvariantCultureNames { get; private set; }

    // Invariant CultureData accepts syntactically valid names when the SDK
    // restriction is disabled. Both steps use the original CoreLib methods.
    private void ReachInvariantCultureNames()
    {
        if (!InvariantGlobalization || PredefinedCulturesOnly) return;
        ClassInfo? CultureType(string name)
        {
            if (TypeIndex().TryGetValue(("System.Globalization", name), out var types))
                foreach (var (module, handle) in types)
                    if (module.AssemblyName == "System.Private.CoreLib" && module.Reader.GetTypeDefinition(handle).GetDeclaringType().IsNil)
                        return GetClass(module, handle).EnsureMembers();
            return null;
        }
        if (CultureType("CultureInfo") is not { } culture) return;
        var validate = culture.Methods.FirstOrDefault(m => m.Name == "VerifyCultureName"
            && CoreIntrinsics.IsCultureInfoNameValidator(m));
        var normalize = CultureType("CultureData")?.Methods.FirstOrDefault(m => m.Module == culture.Module
            && m.Rva != 0 && m.Name == "NormalizeCultureName" && m.IsStatic && m.Signature.Header.RawValue == 0
            && m.Signature.GenericParameterCount == 0 && m.Signature.ReturnType.IsString
            && m.Signature.ParameterTypes is [{ IsString: true },
                { Kind: TypeKind.ByRef, Element: { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean } }]);
        if (validate is null || normalize is null)
            throw new NotSupportedException("Missing CoreLib invariant culture name validation or normalization");
        InvariantCultureNames = (validate, normalize);
        ReachIntrinsicTypeMethod(validate);
        Reach(normalize);
    }
}

internal sealed partial class MethodCompiler
{
    // CultureInfo is still a native numeric payload. Its Calendar and
    // DateTimeFormatInfo are actual managed objects. Keep lazy publication,
    // validation and the deep copy rules in the corresponding CoreLib bodies.
    private bool TryCultureStorage(Instruction insn)
    {
        bool eraQuery = Comp.TargetsLinux && Comp.UseIcuDateData && CoreIntrinsics.IsCalendarCurrentEraBody(_method);
        if (!eraQuery && _method.DeclaringClass.FullName is not ("System.Globalization.CultureInfo" or "System.Globalization.DateTimeFormatInfo")
            || _method.Module.AssemblyName != "System.Private.CoreLib"
            || _method.DeclaringClass.Module != _method.Module) return false;
        bool dateFormat = _method.DeclaringClass.FullName == "System.Globalization.DateTimeFormatInfo";
        if (!eraQuery && !dateFormat && !CoreIntrinsics.IsCultureIdentityBody(_method)) return false;
        var (owner, field) = ResolveField(insn.Token, insn.OpCode);
        if (owner.FullName != "System.Globalization.CultureInfo" || field.IsStatic || owner.Module != _method.Module)
            return false;
        bool write = insn.OpCode == ILOpCode.Stfld;
        bool address = insn.OpCode == ILOpCode.Ldflda;
        string Payload() => $"dn2cpp_null_check({Cast(Pop(), "const Dn2CppNumberFormatInfo*")})";
        if (field.Name is "_calendar" or "_dateTimeInfo" && field.Type.Class?.Module == owner.Module)
        {
            string slot = (field.Name, field.Type.Class.FullName) switch
            {
                ("_calendar", "System.Globalization.Calendar") => "dn2cpp_culture_calendar_slot",
                ("_dateTimeInfo", "System.Globalization.DateTimeFormatInfo") => "dn2cpp_culture_date_format_slot",
                _ => throw new NotSupportedException("Invalid culture calendar slot")
            };
            var value = write ? Pop() : null;
            Push(StackKind.Ptr, "Dn2CppObject**", $"{slot}({Payload()})");
            if (value is not null)
            {
                EmitVolatileWrite(field.Type, Pop(), value);
                return true;
            }
            if (!address) EmitVolatileRead(field.Type, Pop());
            Top = Top with { StaticType = address ? TypeDesc.MakeByRef(field.Type) : field.Type };
            return true;
        }
        if (address) return false;
        switch (field.Name)
        {
            case "_cultureData" when !write && (eraQuery || dateFormat || _method.Name == "get_DateTimeFormat"
                    || CoreIntrinsicTypeMaps.IsCultureCalendarGetterName(_method.Name))
                && field.Type.Class?.FullName == "System.Globalization.CultureData" && field.Type.Class.Module == owner.Module:
                // The payload never escapes as a CultureData object. CoreLib owns
                // the date data, the cache and the override vs. no-override keys.
                var data = Comp.ReachIntrinsicStaticMethod(field.Type.Class.FullName, "get_Invariant",
                    m => m.Module == owner.Module && m.Signature.ParameterTypes.Length == 0 && m.Signature.ReturnType.Class == field.Type.Class);
                string payload = Payload();
                string result = DirectCall(data, new List<string>());
                if (!dateFormat && Comp.UseNamedDateData)
                {
                    result = NamedDateData(field.Type.Class, payload, result);
                }
                else Emit($"(void){payload};");
                Push(StackKind.Ref, CppTypes.Of(field.Type), result);
                Top = Top with { StaticType = field.Type };
                return true;
            case "_isReadOnly" when field.Type.Primitive == PrimitiveTypeCode.Boolean:
                if (write)
                {
                    string flag = Cast(Pop(), "int32_t");
                    Emit($"const_cast<Dn2CppNumberFormatInfo*>({Payload()})->isReadOnly = {flag} != 0;");
                }
                else Push(StackKind.I4, "int32_t", $"dn2cpp_nfi_is_read_only({Payload()})");
                return true;
            case "_isInherited" when !write && field.Type.Primitive == PrimitiveTypeCode.Boolean:
                // Construction of derived cultures is rejected at the native
                // base constructor. All valid payloads here are exact cultures.
                Emit($"(void){Payload()};");
                Push(StackKind.I4, "int32_t", "0");
                return true;
            case "_textInfo" when field.Type.Class?.FullName == "System.Globalization.TextInfo":
                if (write)
                {
                    string text = Cast(Pop(), "Dn2CppTextInfo*");
                    Emit($"dn2cpp_culture_store_text({Payload()}, {text});");
                    return true;
                }
                Push(StackKind.Ref, "Dn2CppTextInfo*", $"dn2cpp_culture_cached_text({Payload()})");
                Top = Top with { StaticType = field.Type };
                return true;
            case "_numInfo" when field.Type.Class?.FullName == "System.Globalization.NumberFormatInfo":
                if (write)
                {
                    string number = Cast(Pop(), "const Dn2CppNumberFormatInfo*");
                    Emit($"dn2cpp_gc_store_ref(&const_cast<Dn2CppNumberFormatInfo*>({Payload()})->numberFormat, {number});");
                    return true;
                }
                Push(StackKind.Ref, "const Dn2CppNumberFormatInfo*", $"{Payload()}->numberFormat");
                Top = Top with { StaticType = field.Type };
                return true;
        }
        return false;
    }

    private string NamedDateData(ClassInfo data, string payload, string invariant)
    {
        var factory = Comp.ReachIntrinsicStaticMethod(data.Module, "System.Globalization", "CultureData", "GetCultureData",
            m => m.Module == data.Module && m.Rva != 0 && m.Signature.Header.RawValue == 0
                && m.Signature.ParameterTypes is [{ IsString: true }, { Primitive: PrimitiveTypeCode.Boolean }]
                && m.Signature.ReturnType.Class == data);
        string named = DirectCall(factory, ["name", "use"]);
        if (Comp.UseIcuDateData || Comp.UseAppleHybridDateData)
        {
            // GlobalizationMode.Settings can FailFast when ICU is absent on Unix.
            // iOS CoreLib gets calendar data from Foundation. Its hybrid PAL
            // has no ICU loader and its imports are checked at export time.
            // Calendar and format getters share CultureData. Let CoreLib's
            // DefaultCalendar select and construct its own Calendar subclass.
            Comp.NeedsCalendarIcuProbe |= Comp.UseIcuDateData;
            string probe = Comp.UseIcuDateData ? " || !dn2cpp_calendar_icu_available()" : "";
            return $"([&]() -> {CppTypes.Of(factory.Signature.ReturnType)} {{ "
                + $"auto* culture = {payload}; auto* name = dn2cpp_culture_name(culture); "
                + $"if (!name->length{probe}) return {invariant}; "
                + "bool use = dn2cpp_culture_use_user_override(culture); "
                + $"if (auto* value = {named}) return value; "
                + $"return {invariant}; }}())";
        }
        var forceInvariant = Comp.ReachIntrinsicStaticMethod("System.Globalization.GlobalizationMode", "get_InvariantNoLoad",
            m => m.Module == data.Module && m.Signature.ParameterTypes.Length == 0
                && m.Signature.ReturnType.Primitive == PrimitiveTypeCode.Boolean);
        // NlsGetLocaleInfo and NlsGetCalendars apply the override flag from this same CultureData.
        string disabled = DirectCall(forceInvariant, []);
        Comp.NeedsCalendarNlsProbe = true;
        return $"([&]() -> {CppTypes.Of(factory.Signature.ReturnType)} {{ "
            + $"auto* culture = {payload}; auto* name = dn2cpp_culture_name(culture); "
            + $"if (!name->length || {disabled} || !dn2cpp_calendar_nls_available()) return {invariant}; "
            + "bool use = dn2cpp_culture_use_user_override(culture); "
            + $"if (auto* value = {named}) return value; "
            + $"return {invariant}; }}())";
    }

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
