namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal MethodInfo? FormatProviderGetFormat { get; private set; }
    internal MethodInfo? FormattableDispatch { get; private set; }
    internal MethodInfo? CustomFormatterDispatch { get; private set; }

    // A handler with a user provider asks for ICustomFormatter even if all
    // holes have a built-in format or the formatter lives on another object.
    internal void ReachCustomFormatterDispatch()
    {
        if (CustomFormatterDispatch is not null)
            return;
        var itf = FindClassByFullName("System.ICustomFormatter")
            ?? throw new NotSupportedException("Custom interpolation requires ICustomFormatter");
        EnsureCompleted(itf);
        var slot = itf.Methods.FirstOrDefault(m => !m.IsStatic && m.Name == "Format"
            && m.Signature.ReturnType.IsString && m.Signature.ParameterTypes is
                [{ IsString: true }, { IsObject: true }, { Kind: TypeKind.Class, Class.FullName: "System.IFormatProvider" }])
            ?? throw new NotSupportedException("ICustomFormatter.Format has no supported slot");
        CustomFormatterDispatch = slot;
        ReachFormatProviderGetFormat();
        NoteReferencedType(itf);
        ReachUsedVirtual(slot);
        DrainIfIdle();
    }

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
            || method.DeclaringClass.FullName == "System.IConvertible" && method.Name == "ToType"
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

    // A DateTime box by itself needs no formatters. Conversely an interface
    // used only on other types needs no DateTime implementation. Record both
    // sides so that either discovery order can close the edge.
    [Flags]
    private enum DateFormatUse { Text = 1, CharSpan = 2, ByteSpan = 4 }
    private DateFormatUse _dateFormatUses;
    private ClassInfo? _boxedDateTime;
    internal MethodInfo? DateToString { get; private set; }
    internal MethodInfo? DateToChars { get; private set; }
    internal MethodInfo? DateToBytes { get; private set; }

    private void NoteDateTimeFormatUse(DateFormatUse use)
    {
        _dateFormatUses |= use;
        if (_boxedDateTime is { } date)
            BindDateTimeFormatters(date, use);
    }

    private void BindDateTimeFormatters(ClassInfo date, DateFormatUse uses)
    {
        if ((uses & DateFormatUse.Text) != 0 && DateToString is null)
            ReachIntrinsicTypeMethod(DateToString = Resolve(DateFormatUse.Text));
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
                ?? throw new NotSupportedException($"Missing CoreLib DateTime formatter for {use}");
        }
    }

    private void NoteDateTimeFormatSlot(MethodInfo method)
    {
        if (method.Module.AssemblyName != "System.Private.CoreLib") return;
        switch (method.DeclaringClass.FullName, method.Name)
        {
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
        return DateToString!;
    }

    internal void ReachConvertDateTimeFormat()
    {
        NoteDateTimeFormatUse(DateFormatUse.Text);
        DrainIfIdle();
    }

    internal static bool RuntimeDateTimeProviderConsumer(MethodInfo method) =>
        method.DeclaringClass.FullName == "System.IConvertible" && method.Name == "ToString"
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
