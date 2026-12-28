namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private string CompileCultureCollation()
    {
        var cls = _method.DeclaringClass;
        if (!CoreIntrinsics.IsCollationSpanMethod(_method, core: true)
            || !CoreIntrinsics.TryGetInvariantCompareInfoFields(cls, out _, out var sort))
            throw new NotSupportedException("CompareInfo requires its CoreLib sort name and span signatures");
        NoteFieldOwnerLayout(cls);
        var receiver = new StackEntry("a0", StackKind.Ref, CppTypes.Of(TypeDesc.MakeClass(cls)));
        string name = FieldAccess(cls, sort, receiver);
        const string left = "(const char16_t*)a1.f__reference, a1.f__length";
        if (_method.Name == "CompareStringCore")
            Emit($"return dn2cpp_locale_compare({name}, {left}, (const char16_t*)a2.f__reference, a2.f__length, a3);");
        else
            Emit($"return dn2cpp_locale_hash({name}, {left}, a2);");
        return RenderWrapperBody("CompareInfo native collation");
    }

    private string CompileInvariantCompareInfoInitializer()
    {
        var cls = _method.DeclaringClass;
        if (!CoreIntrinsics.IsInvariantCompareInfoInitializer(_method)
            || !CoreIntrinsics.TryGetInvariantCompareInfoInitializerFields(cls, out var name, out var sortName, out var asciiOrdinal))
            throw new NotSupportedException("Invariant CompareInfo initialization requires its exact declaration and fields");
        NoteFieldOwnerLayout(cls);
        var receiver = new StackEntry("a0", StackKind.Ref, CppTypes.Of(TypeDesc.MakeClass(cls)));
        const string culture = "((const Dn2CppNumberFormatInfo*)a1)";
        Emit($"dn2cpp_compare_info_require_native_culture({culture});");
        if (_method.Name == ".ctor")
        {
            string legacyName = NewTemp("Dn2CppString*");
            Emit($"{legacyName} = dn2cpp_culture_tostring({culture});");
            Emit($"dn2cpp_gc_store_ref(&{FieldAccess(cls, name, receiver)}, {legacyName});");
        }
        // SortName is evaluated before the receiver's field store. Invariant ICU
        // initialization sets only the ASCII flag; an existing sort handle survives.
        string identity = NewTemp("Dn2CppString*");
        Emit($"{identity} = dn2cpp_culture_sort_name({culture});");
        Emit($"dn2cpp_gc_store_ref(&{FieldAccess(cls, sortName, receiver)}, {identity});");
        Emit($"{FieldAccess(cls, asciiOrdinal, receiver)} = true;");
        return RenderWrapperBody("invariant CompareInfo initialization");
    }
}
