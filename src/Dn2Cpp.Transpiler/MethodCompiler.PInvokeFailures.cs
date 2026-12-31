namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // NativeAOT emits throwing stubs for unsupported marshallers, before resolving
    // the entry point. Only the assembly declaring the import controls this policy.
    private bool TryEmitMarshalDirectiveFailure(MethodInfo callee, PInvokeInfo pinv)
    {
        var parameters = callee.Signature.ParameterTypes;
        bool indirect = parameters.Any(p => p.Kind is TypeKind.ByRef or TypeKind.SZArray or TypeKind.MDArray);
        bool autoLayout = parameters.Any(p => (p.Kind == TypeKind.ByRef ? p.Element : p) is
            { Kind: TypeKind.Class, Class: { IsValueType: true, IsEnum: false, IsAutoLayout: true, IntrinsicCppName: null } });
        if (!indirect && !autoLayout)
            return false;

        var reader = callee.Module.Reader;
        bool disabled = reader.IsAssembly && reader.GetAssemblyDefinition().GetCustomAttributes().Any(h =>
            Compilation.AttributeTypeName(reader, reader.GetCustomAttribute(h)) ==
                "System.Runtime.CompilerServices.DisableRuntimeMarshallingAttribute");

        // Array elements have a separate marshaller. Do not infer its behavior
        // from a value's layout. Enums use their underlying integer type,
        // and built-in types (e.g. DateTime) have dedicated marshaller rules.
        if (disabled ? !indirect : !autoLayout)
            return false;

        _c.NoteBoundary(Method, "native-throw", pinv.ModuleName, pinv.EntryPoint);
        PopArgs(callee, hasThis: !callee.IsStatic);
        string method = $"[{callee.Module.AssemblyName}]{callee.DeclaringClass.FullName}.{callee.Name}({string.Join(",", parameters)})";
        string message = $"Method '{method}' requires marshalling that is not yet supported by this compiler.";
        var fail = _c.ReachIntrinsicStaticMethod("Dn2Cpp.Runtime.Marshalling", "ThrowDirective",
            m => m.Module.AssemblyName == "Dn2Cpp.Runtime" && m.Signature.ReturnType.IsVoid
                && m.Signature.ParameterTypes is [{ IsString: true }]);
        Push(StackKind.Ref, "Dn2CppString*", _literals.GetOrAdd(message));
        EmitManagedCall(fail, isCallvirt: false);
        // Keep the IL stack shape for translation of the unreachable continuation.
        var result = callee.Signature.ReturnType;
        if (!result.IsVoid)
        {
            string cppType = CppTypes.Of(result);
            Push(CppTypes.KindOf(result), cppType, CppTypes.ZeroInitExpr(cppType));
        }
        return true;
    }
}
