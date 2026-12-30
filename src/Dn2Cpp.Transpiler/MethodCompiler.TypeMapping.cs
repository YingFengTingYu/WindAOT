namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    internal static bool IsTypeMappingIntrinsic(MethodInfo method) =>
        method.Name is "CreateExternalTypeMap" or "CreateProxyTypeMap" or "LookupExternal" or "LookupProxy"
        && method.Module.Owner.TypeMappingEnabled && method.IsStatic
        && method.DeclaringClass.Module == method.Module
        && method.Signature.GenericParameterCount == 0
        && (method.Module.AssemblyName == "System.Private.CoreLib"
            && method.DeclaringClass.FullName == "System.Runtime.InteropServices.TypeMapLazyDictionary"
            && method.Name is "CreateExternalTypeMap" or "CreateProxyTypeMap"
            && method.Signature.ParameterTypes is [{ Class.FullName: "System.RuntimeType" }]
        || method.Module.AssemblyName == "Dn2Cpp.Runtime"
            && method.DeclaringClass.FullName == "Dn2Cpp.Runtime.TypeMapping"
            && method.Name is "LookupExternal" or "LookupProxy"
            && method.Signature.ParameterTypes is [{ Class.FullName: "System.Type" }, _]
            && method.Signature.ReturnType.Class?.FullName == "System.Type");
}

internal sealed partial class MethodCompiler
{
    private bool TryEmitTypeMapping(MethodInfo callee)
    {
        if (!CoreIntrinsics.IsTypeMappingIntrinsic(callee)) return false;
        if (callee.Module.AssemblyName == "System.Private.CoreLib")
        {
            var factory = _c.ReachIntrinsicStaticMethod("Dn2Cpp.Runtime.TypeMapping", callee.Name,
                m => m.Module.AssemblyName == "Dn2Cpp.Runtime"
                    && m.Signature.ReturnType.Class == callee.Signature.ReturnType.Class
                    && m.Signature.ParameterTypes is [{ Class: { FullName: "System.Type" } t }]
                    && t.Module == callee.Module);
            EmitManagedCall(factory, isCallvirt: false);
            return true;
        }
        var external = callee.Name == "LookupExternal";
        string key = Cast(Pop(), external ? "Dn2CppString*" : "Dn2CppType*");
        string group = Cast(Pop(), "Dn2CppType*");
        string lookup = external ? "dn2cpp_typemap_external" : "dn2cpp_typemap_proxy";
        Push(StackKind.Ref, "Dn2CppType*", $"{lookup}({group}, {key})");
        return true;
    }
}
