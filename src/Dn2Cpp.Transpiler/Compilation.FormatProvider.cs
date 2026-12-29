namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal MethodInfo? FormatProviderGetFormat { get; private set; }
    internal MethodInfo? FormattableDispatch { get; private set; }

    private MethodInfo? FormattableSlot()
    {
        if (FormattableDispatch is { } slot)
            return slot;
        if (FindClassByFullName("System.IFormattable") is not { } itf)
            return null;
        EnsureCompleted(itf);
        return itf.Methods.FirstOrDefault(m => !m.IsStatic && m.Name == "ToString"
            && m.Signature.ReturnType.IsString && m.Signature.ParameterTypes is
                [{ IsString: true }, { Kind: TypeKind.Class, Class.FullName: "System.IFormatProvider" }])
            ?? throw new NotSupportedException("IFormattable.ToString(string, IFormatProvider) has no supported slot");
    }

    // A boxed hole dispatches the slot on any allocated implementer. A typed
    // struct hole instead reaches just its own implementation, without boxing.
    internal void ReachFormattableDispatch()
    {
        if (FormattableDispatch is not null || FormattableSlot() is not { } slot)
            return;
        FormattableDispatch = slot;
        NoteReferencedType(slot.DeclaringClass);
        ReachUsedVirtual(slot);
        DrainIfIdle();
    }

    internal MethodInfo? InterpolationFormatter(ClassInfo c)
    {
        if (c.IsEnum || c.IntrinsicCppName is not null || CoreIntrinsics.IsIntrinsicType(c.FullName)
            || FormattableSlot() is not { } slot || !ImplementsInterface(c, slot.DeclaringClass))
            return null;
        return ResolveItfImplOrNull(c, slot);
    }

    // A formatting intrinsic can synthesize the only box of a struct or
    // the only use of an enum's runtime identity.
    internal void ReachFormatBox(TypeDesc type)
    {
        if (type is not { Kind: TypeKind.Class, Class: { } cls })
            return;
        // IsEnum and IsValueType describe distinct base types in the model.
        if (EnsureShape(cls).IsEnum)
            NoteTypeIdentityClosure(type, keepSeed: false);
        else if (cls.IsValueType && cls.IntrinsicCppName is null && !CoreIntrinsics.IsIntrinsicType(cls.FullName))
        {
            ReachValueBox(cls);
            DrainIfIdle();
        }
    }

    internal static bool RuntimeFormatProviderConsumer(MethodInfo method) =>
        (method.DeclaringClass.FullName is "System.IFormattable"
            or "System.ISpanFormattable" or "System.IUtf8SpanFormattable"
            || RuntimeDateTimeProviderConsumer(method))
        && method.Signature.ParameterTypes.Length > 0
        && method.Signature.ParameterTypes[^1] is
            { Kind: TypeKind.Class, Class.FullName: "System.IFormatProvider" };

    /// <summary>Reaches the interface slot used when a formatting intrinsic consumes
    /// a managed provider; merely storing or returning that provider creates no edge.</summary>
    internal MethodInfo ReachFormatProviderGetFormat()
    {
        var provider = FindClassByFullName("System.IFormatProvider")
            ?? throw new InvalidOperationException("IFormatProvider is not loaded");
        EnsureCompleted(provider);
        var getFormat = provider.Methods.FirstOrDefault(m => !m.IsStatic && m.Name == "GetFormat"
            && m.Signature.ParameterTypes is
                [{ Kind: TypeKind.Class, Class.FullName: "System.Type" }])
            ?? throw new NotSupportedException("IFormatProvider.GetFormat(Type) has no supported slot");
        ReachUsedVirtual(getFormat);
        NoteReferencedType(provider);
        FormatProviderGetFormat = getFormat;
        return getFormat;
    }

    internal MethodInfo? CultureDateTimeFormat { get; private set; }

    internal void ReachCultureDateTimeFormat()
    {
        // IFormatProvider.GetFormat on a boxed culture crosses the native
        // receiver boundary and must return its cached managed format.
        CultureDateTimeFormat ??= ReachIntrinsicMethod("System.Globalization.CultureInfo", "get_DateTimeFormat",
            CoreIntrinsics.IsCultureIdentityBody);
    }

    // Close each formatting edge when both the date box and its slot have
    // been observed, regardless of discovery order.
    [Flags]
    private enum DateFormatUse { Text = 1, CharSpan = 2, ByteSpan = 4 }
    private DateFormatUse _dateFormatUses;
    private readonly List<ClassInfo> _boxedDates = new();
    internal Dictionary<ClassInfo, MethodInfo> DateTextFormatters { get; } = new();
    internal MethodInfo? DateToChars { get; private set; }
    internal MethodInfo? DateToBytes { get; private set; }

    private void NoteDateTimeFormatUse(DateFormatUse use)
    {
        _dateFormatUses |= use;
        for (int i = 0; i < _boxedDates.Count; i++)
            BindDateTimeFormatters(_boxedDates[i], use);
    }

    private void BindDateTimeFormatters(ClassInfo date, DateFormatUse uses)
    {
        if (uses == 0) return;
        // Only DateTime has dedicated span callbacks. The other boxed span
        // thunks copy the result of their IFormattable.ToString call.
        bool ownSpans = date.FullName == "System.DateTime";
        if ((!ownSpans || (uses & DateFormatUse.Text) != 0) && !DateTextFormatters.ContainsKey(date))
        {
            var text = Resolve(DateFormatUse.Text);
            DateTextFormatters.Add(date, text);
            ReachIntrinsicTypeMethod(text);
        }
        if (!ownSpans) return;
        if ((uses & DateFormatUse.CharSpan) != 0 && DateToChars is null)
            ReachIntrinsicTypeMethod(DateToChars = Resolve(DateFormatUse.CharSpan));
        if ((uses & DateFormatUse.ByteSpan) != 0 && DateToBytes is null)
            ReachIntrinsicTypeMethod(DateToBytes = Resolve(DateFormatUse.ByteSpan));

        MethodInfo Resolve(DateFormatUse use)
        {
            var element = use == DateFormatUse.ByteSpan
                ? System.Reflection.Metadata.PrimitiveTypeCode.Byte : System.Reflection.Metadata.PrimitiveTypeCode.Char;
            return date.EnsureMembers().Methods.FirstOrDefault(m =>
                (use == DateFormatUse.Text
                    ? m.Name == "ToString" && m.Signature.ParameterTypes.Length == 2
                    : m.Name == "TryFormat" && m.Signature.ParameterTypes.Length == 4
                      && m.Signature.ParameterTypes[0].Class?.Context.TypeArgs is [{ Primitive: var p }] && p == element)
                && CoreIntrinsics.IsDateTimeManagedBody(m))
                ?? throw new NotSupportedException($"Missing CoreLib {date.FullName} formatter for {use}");
        }
    }

    internal MethodInfo? ConvertDefaultToType { get; private set; }

    private void NoteDateTimeFormatSlot(MethodInfo method)
    {
        if (method.Module.AssemblyName != "System.Private.CoreLib") return;
        switch (method.DeclaringClass.FullName, method.Name)
        {
            case ("System.IConvertible", "ToType"):
                // The boxed primitive slot has no IL call site. Bind it to the same
                // module-local body that String and Enum call in CoreLib.
                ConvertDefaultToType ??= ReachIntrinsicStaticMethod(method.Module, "System", "Convert",
                    "DefaultToType", CoreIntrinsics.IsConvertDispatcher);
                NoteDateTimeFormatUse(DateFormatUse.Text);
                break;
            case ("System.IFormattable" or "System.IConvertible", "ToString"):
                NoteDateTimeFormatUse(DateFormatUse.Text);
                break;
            case ("System.ISpanFormattable", "TryFormat"):
                NoteDateTimeFormatUse(DateFormatUse.CharSpan);
                break;
            case ("System.IUtf8SpanFormattable", "TryFormat"):
                NoteDateTimeFormatUse(DateFormatUse.ByteSpan);
                break;
        }
    }

    internal MethodInfo ReachDateTimeText(ClassInfo date)
    {
        BindDateTimeFormatters(date, DateFormatUse.Text);
        DrainReachability();
        return DateTextFormatters[date];
    }

    internal void ReachConvertDateTimeFormat()
    {
        NoteDateTimeFormatUse(DateFormatUse.Text);
        DrainIfIdle();
    }

    internal static bool RuntimeDateTimeProviderConsumer(MethodInfo method) =>
        method.DeclaringClass.FullName == "System.IConvertible" && method.Name is "ToString" or "ToType"
        || CoreIntrinsics.IsConvertObjectToString(method);

    // An address or reflection invocation has no known provider at the call site.
    internal void ReachIndirectFormatProvider(MethodInfo method)
    {
        if (!RuntimeFormatProviderConsumer(method))
            return;
        if (RuntimeDateTimeProviderConsumer(method))
            ReachConvertDateTimeFormat();
        ReachFormatProviderGetFormat();
    }
}
