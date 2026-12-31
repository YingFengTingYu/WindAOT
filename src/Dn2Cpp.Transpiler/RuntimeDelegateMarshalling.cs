namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // May be set by several method compilers. Monotone until the emit barrier.
    internal bool UsesRuntimeDelegatePointers;

    internal void NoteNativeDelegate(ClassInfo cls)
    {
        if (!MarshalFnPtrDelegates.Add(cls)) return;
        NoteForceEmit(cls);
        if (!CppTypes.CanExportDelegate(TypeDesc.MakeClass(cls))) return;
        foreach (var parameter in cls.Methods.First(m => m.Name == "Invoke").Signature.ParameterTypes)
            if (parameter is { Kind: TypeKind.SZArray, Element: { } element })
            {
                NoteConstructedArrayElement(element);
                AddConservativeArraySearchType(element);
            }
    }
}

internal sealed partial class MethodCompiler
{
    private void EmitRuntimeDelegatePointer(string value)
    {
        _c.UsesRuntimeDelegatePointers = true;
        Push(StackKind.I8, "intptr_t", $"(intptr_t)dn2cpp_fnptr_for_runtime_delegate({value})");
    }
}

internal sealed partial class CppEmitter
{
    // NativeAOT uses a runtime type lookup when the signature is statically
    // erased (Marshal.GetFunctionPointerForDelegate(Delegate)). Select from
    // concrete delegate types with emitted invokers, never all metadata rows.
    // The static and dynamic paths must return the exact same thunk.
    private IEnumerable<ClassInfo> RuntimeCallbackTypes() =>
        _delegateInvokerClasses.Where(cls => cls.GenericArity == 0 && !cls.IsAbstract && !IsOpaque(cls)
            && CppTypes.CanExportDelegate(TypeDesc.MakeClass(cls)));

    private void EmitRuntimeDelegatePointers(CppOutput output)
    {
        if (!_c.UsesRuntimeDelegatePointers) return;
        var sb = output.BeginDataBlock();
        const string signature = "void* dn2cpp_fnptr_for_runtime_delegate(Dn2CppObject* dg)";
        output.Header.AppendLine(signature + ";");
        sb.AppendLine(signature);
        sb.AppendLine("{");
        sb.AppendLine("    if (!dg) dn2cpp_throw_argument_null_param(\"d\");");
        sb.AppendLine("    if (dn2cpp_type_is_generic_type(dg->type))");
        sb.AppendLine("        dn2cpp_throw_argument_text(&dn2cpp_argument_exception_type, \"The specified Type must not be a generic type.\", \"delegate\");");
        foreach (var cls in RuntimeCallbackTypes().OrderBy(c => c.CppName, StringComparer.Ordinal))
        {
            _c.MarshalFnPtrDelegates.Add(cls);
            sb.AppendLine($"    if (dg->type == {TypeInfoRef(cls, "runtime delegate callback")})");
            sb.AppendLine($"        return dn2cpp_fnptr_for_delegate_{cls.CppName}(dg);");
        }
        sb.AppendLine("    dn2cpp_throw_not_supported_msg(\"No native callback thunk for this delegate signature.\");");
        sb.AppendLine("}");
    }
}
