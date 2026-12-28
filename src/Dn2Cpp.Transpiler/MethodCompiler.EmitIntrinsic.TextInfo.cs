using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private const string TextInfoPointer = "Dn2CppTextInfo*";

    private string TextInfoReceiver() => $"dn2cpp_null_check({Cast(Pop(), TextInfoPointer)})";

    private string? CompileTextInfoCasing() =>
        SynthesizeWrapperBody(TextInfoPointer, () =>
        {
            var target = Comp.ResolveTextInfoInvariantCasing(_method);
            var input = target.Signature.ParameterTypes[0];
            string arg = Cast(Pop(), CppTypes.Of(input));
            string receiver = Cast(Pop(), TextInfoPointer);
            Emit($"dn2cpp_null_check({receiver});");
            if (input.IsString)
            {
                Emit($"if ({arg} == nullptr) dn2cpp_throw_argument_null_param(\"str\");");
                EmitStringCasing(arg, _method.Name == "ToUpper", $"{receiver}->name", target);
            }
            else
            {
                EmitNamedRuneCasing(target, arg, $"{receiver}->name");
            }
            return true;
        }, "TextInfo casing");

    // CoreLib checks the public argument before it calls the invariant leaf.
    // On desktop only the I family needs the explicit culture. All other
    // scalars, including surrogate pairs, use the normal Rune body.
    private void EmitNamedRuneCasing(MethodInfo target, string arg, string name)
    {
        if (!Comp.InvariantGlobalization)
        {
            var type = target.Signature.ReturnType;
            string storage = CppTypes.Of(type);
            string copy = NewTemp(storage);
            Emit($"{copy} = {arg};");
            string scalar = StringRuneScalar(type, new StackEntry(copy, StackKind.Struct, storage));
            bool upper = target.Name == "ToUpperInvariant";
            string condition = upper ? $"{scalar} == 0x69 || {scalar} == 0x131" : $"{scalar} == 0x49 || {scalar} == 0x130";
            Emit($"if ({condition}) {scalar} = dn2cpp_char_case_culture((char16_t){scalar}, {(upper ? 1 : 0)}, {name});");
            arg = copy;
        }
        EmitCallResult(target, DirectCall(target, [arg]));
    }

    private bool TryEmitRuneCaseCall(MethodInfo target)
    {
        if (Comp.InvariantGlobalization || Method.Module.AssemblyName != "System.Private.CoreLib"
            || Method.DeclaringClass.FullName != "System.Text.Rune" || !Method.IsStatic || !Method.IsPublic
            || Method.Signature.Header.RawValue != 0 || Method.Signature.ReturnType.Class != Method.DeclaringClass
            || target.Module != Method.Module || !target.IsStatic || target.Signature.Header.RawValue != 0)
            return false;
        if (Method.Name is "ToUpper" or "ToLower" && target.Name == Method.Name + "Invariant"
            && Method.Signature.ParameterTypes is [var input, { Class: { FullName: "System.Globalization.CultureInfo" } culture }]
            && input.Class == Method.DeclaringClass && culture.Module == Method.Module
            && target.DeclaringClass == Method.DeclaringClass && target.Signature.ReturnType.Class == Method.DeclaringClass
            && target.Signature.ParameterTypes is [var arg] && arg.Class == Method.DeclaringClass)
        {
            EmitNamedRuneCasing(target, Cast(Pop(), CppTypes.Of(input)), $"dn2cpp_culture_name({_args[1].Name})");
            return true;
        }
        // Non-ASCII BMP root mappings can differ between the desktop case
        // tables and invariant globalization (for example U+017F).
        if (target.Name is "ToUpper" or "ToLower" && Method.Name == target.Name + "Invariant"
            && Method.Signature.ParameterTypes is [var rune] && rune.Class == Method.DeclaringClass
            && target.DeclaringClass.FullName == "System.Globalization.CharUnicodeInfo"
            && target.Signature.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.UInt32 }
            && target.Signature.ParameterTypes is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.UInt32 }])
        {
            string scalar = NewTemp("uint32_t");
            Emit($"{scalar} = {Cast(Pop(), "uint32_t")};");
            int upper = target.Name == "ToUpper" ? 1 : 0;
            string bmp = $"dn2cpp_char_case_culture((char16_t){scalar}, {upper}, nullptr)";
            string pair = $"dn2cpp_desktop_supplementary_case({scalar}, {upper}, {DirectCall(target, [scalar])})";
            EmitCallResult(target, $"({scalar} <= 0xffffu ? (uint32_t){bmp} : {pair})");
            return true;
        }
        return false;
    }

    private bool TryEmitTextInfoIntrinsic(string name, MethodSignature<TypeDesc> sig)
    {
        if (name == "SetReadOnlyState" && sig.Header.IsInstance && sig.ReturnType.IsVoid
            && sig.ParameterTypes is [{ Primitive: PrimitiveTypeCode.Boolean }]
            && Method.Name == "GetCultureInfo" && CoreIntrinsics.IsCultureIdentityBody(Method))
        {
            var value = Pop();
            var info = TextInfoReceiver();
            // The shared alternate TextInfo is already read-only. Never
            // unfreeze or rewrite the shared object on concurrent cache misses.
            Emit($"if (!{info}->isReadOnly || !({value.Expr})) dn2cpp_throw_invalid_operation();");
            return true;
        }
        if (!sig.Header.IsInstance)
        {
            if (name == "ReadOnly" && sig.ParameterTypes is [{ Class.FullName: TextInfoCasingContract.Owner }])
            {
                string arg = Cast(Pop(), TextInfoPointer);
                Push(StackKind.Ref, TextInfoPointer, $"dn2cpp_textinfo_read_only({arg})");
                Top = Top with { StaticType = sig.ReturnType };
                return true;
            }
            // Internal invariant helpers do not require a TextInfo instance.
            bool upper = name is "ToUpperInvariant" or "ToUpperAsciiInvariant";
            if (!upper && name is not ("ToLowerInvariant" or "ToLowerAsciiInvariant"))
                return false;
            if (sig.ParameterTypes is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char }])
            {
                EmitTextInfoCharCasing(Pop(), upper);
                return true;
            }
            if (sig.ParameterTypes is [{ IsString: true }])
            {
                string arg = Cast(Pop(), "Dn2CppString*");
                Emit($"if ({arg} == nullptr) dn2cpp_throw_argument_null_param(\"str\");");
                EmitStringCasing(arg, upper, "nullptr");
                return true;
            }
            return false;
        }

        if (sig.ParameterTypes.Length == 0)
        {
            switch (name)
            {
                case "Clone":
                    Push(StackKind.Ref, "Dn2CppObject*", $"dn2cpp_textinfo_clone({TextInfoReceiver()})");
                    return true;
                case "ToString":
                    Push(StackKind.Ref, "Dn2CppString*", $"dn2cpp_object_tostring({TextInfoReceiver()})");
                    return true;
                case "GetHashCode":
                    Push(StackKind.I4, "int32_t", $"dn2cpp_object_gethashcode({TextInfoReceiver()})");
                    return true;
                case "get_CultureName":
                    Push(StackKind.Ref, "Dn2CppString*", $"{TextInfoReceiver()}->name");
                    return true;
                case "get_ListSeparator":
                    Push(StackKind.Ref, "Dn2CppString*", $"dn2cpp_textinfo_list_separator({TextInfoReceiver()})");
                    return true;
                case "get_IsReadOnly":
                    Push(StackKind.I4, "int32_t", $"{TextInfoReceiver()}->isReadOnly ? 1 : 0");
                    return true;
                case "get_LCID":
                    Comp.ReachCultureLcid(reverse: false);
                    Push(StackKind.I4, "int32_t", $"{TextInfoReceiver()}->lcid");
                    return true;
            }
            int constant = name switch
            {
                "get_ANSICodePage" => 1252,
                "get_OEMCodePage" => 437,
                "get_MacCodePage" => 10000,
                "get_EBCDICCodePage" => 37,
                "get_IsRightToLeft" => 0,
                _ => -1,
            };
            if (constant < 0)
                return false;
            Emit($"dn2cpp_textinfo_require_invariant({Cast(Pop(), TextInfoPointer)});");
            Push(StackKind.I4, "int32_t", constant.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return true;
        }

        switch (name)
        {
            case "ToUpper" or "ToLower"
                when sig.ParameterTypes is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char }]:
            {
                var value = Pop();
                string receiver = TextInfoReceiver();
                if (Comp.InvariantGlobalization) Emit($"(void){receiver};");
                EmitTextInfoCharCasing(value, name == "ToUpper", $"{receiver}->name");
                return true;
            }
            case "set_ListSeparator" when sig.ParameterTypes is [{ IsString: true }]:
            {
                string value = Cast(Pop(), "Dn2CppString*");
                Emit($"dn2cpp_textinfo_set_list_separator({TextInfoReceiver()}, {value});");
                return true;
            }
            case "Equals" when sig.ParameterTypes is [{ IsObject: true }]:
            {
                string arg = Cast(Pop(), "Dn2CppObject*");
                Push(StackKind.I4, "int32_t", $"dn2cpp_object_equals({TextInfoReceiver()}, {arg})");
                return true;
            }
            case "OnDeserialization" or "System.Runtime.Serialization.IDeserializationCallback.OnDeserialization"
                when sig.ParameterTypes is [{ IsObject: true }]:
                Pop();
                Emit($"(void){TextInfoReceiver()};");
                Emit("dn2cpp_throw_platform_not_supported(\"TextInfo deserialization is not supported\");");
                return true;
        }
        return false;
    }

    private MethodInfo InvariantCaseBody(bool upper, bool text)
    {
        // Use the current CoreLib's Unicode tables, pair handling and
        // reference-preserving string fast path in invariant mode.
        return Comp.ReachIntrinsicStaticMethod("System.Globalization.InvariantModeCasing",
            upper ? "ToUpper" : "ToLower", m =>
                m.Module.AssemblyName == "System.Private.CoreLib"
                && m.Signature.Header.RawValue == 0
                && m.Signature.ParameterTypes is [var arg]
                && Compilation.SameTypeArg(arg, m.Signature.ReturnType)
                && (text ? arg.IsString :
                    arg is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char }));
    }

    private void EmitStringCasing(string source, bool upper, string cultureName, MethodInfo? body = null)
    {
        if (Comp.InvariantGlobalization)
        {
            var target = body ?? InvariantCaseBody(upper, text: true);
            EmitCallResult(target, DirectCall(target, [source]));
            return;
        }
        Push(StackKind.Ref, "Dn2CppString*",
            $"dn2cpp_str_to_case_culture({source}, {(upper ? 1 : 0)}, {cultureName})");
    }

    private void EmitTextInfoCharCasing(StackEntry value, bool upper, string cultureName = "nullptr")
    {
        string character = $"(char16_t)({value.Expr})";
        if (Comp.InvariantGlobalization)
        {
            var target = InvariantCaseBody(upper, text: false);
            EmitCallResult(target, DirectCall(target, [character]));
            return;
        }
        Push(StackKind.I4, "int32_t",
            $"(int32_t)dn2cpp_char_case_culture({character}, {(upper ? 1 : 0)}, {cultureName})");
    }

    private bool TryEmitCultureSpanCasing(string name, MethodSignature<TypeDesc> sig)
    {
        var args = sig.ParameterTypes;
        bool invariant = name is "ToUpperInvariant" or "ToLowerInvariant";
        if (sig.Header.RawValue != 0 || sig.ReturnType is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }
            || args.Length != (invariant ? 2 : 3)
            || args[0].Class?.Module.AssemblyName != "System.Private.CoreLib"
            || args[1].Class?.Module != args[0].Class?.Module
            || !IsReadOnlySpanChar(args[0]) || !IsSpanOfPrimitive(args[1], PrimitiveTypeCode.Char)
            || !invariant && args[2].Class is not { FullName: "System.Globalization.CultureInfo", Module.AssemblyName: "System.Private.CoreLib" })
            return false;

        if (Comp.InvariantGlobalization)
        {
            // These bodies validate overlap before testing capacity, and call
            // InvariantModeCasing with the original source and destination spans.
            if (!invariant) return false; // Normal resolution already keeps the three-argument body.
            var target = Comp.ReachIntrinsicStaticMethod("System.MemoryExtensions", name, m =>
                m.Module.AssemblyName == "System.Private.CoreLib" && m.Signature.Header.RawValue == 0
                && Compilation.SameTypeArg(m.Signature.ReturnType, sig.ReturnType)
                && m.Signature.ParameterTypes is [var source, var dest]
                && Compilation.SameTypeArg(source, args[0]) && Compilation.SameTypeArg(dest, args[1]));
            EmitManagedCall(target, isCallvirt: false);
            return true;
        }
        if (invariant) return false; // The existing span case entry uses root culture.
        string culture = PopCaseCulture(name, explicitCulture: true, requireNonNull: false);
        string dst = NewTemp(CppTypes.Of(args[1]));
        Emit($"{dst} = {Pop().Expr};");
        string src = NewTemp(CppTypes.Of(args[0]));
        Emit($"{src} = {Pop().Expr};");
        Push(StackKind.I4, "int32_t",
            $"dn2cpp_span_case_culture({src}.f__reference, {src}.f__length, {dst}.f__reference, {dst}.f__length, "
            + $"{(name == "ToUpper" ? 1 : 0)}, {culture})");
        return true;
    }

    private string PopCaseCulture(string name, bool explicitCulture, bool requireNonNull)
    {
        if (name is "ToLowerInvariant" or "ToUpperInvariant")
            return "nullptr";
        if (!explicitCulture)
            return "dn2cpp_culture_name(dn2cpp_culture_current())";
        string culture = Cast(Pop(), "const Dn2CppNumberFormatInfo*");
        if (requireNonNull)
        {
            Emit($"if (!({culture})) dn2cpp_throw_argument_null_param(\"culture\");");
            return $"dn2cpp_culture_name({culture})";
        }
        return $"dn2cpp_culture_name(({culture}) ? ({culture}) : dn2cpp_culture_current())";
    }
}
