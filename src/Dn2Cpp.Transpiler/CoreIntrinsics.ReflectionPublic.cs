using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    internal static bool IsModuleAttributeDataSlot(MethodInfo method) =>
        method.Name == "GetCustomAttributesData" && method.DeclaringClass.FullName == "System.Reflection.Module"
        && IsReflectionManagedBody(method);

    private static bool IsAttributeArgumentsGetter(MethodInfo method) =>
        ReflectionManagedBodyContract.IsAttributeArgumentsName(method.Name) && IsReflectionManagedBody(method);

    internal static bool IsAttributeArgumentsSlot(MethodInfo method) =>
        method.DeclaringClass.FullName == "System.Reflection.CustomAttributeData" && IsAttributeArgumentsGetter(method);

    internal static bool IsAssemblyGetExecutingAssembly(MethodInfo method) =>
        method.Name == "GetExecutingAssembly"
        && method.DeclaringClass.FullName == "System.Reflection.Assembly"
        && method.DeclaringClass.Module == method.Module && method.Module.AssemblyName == "System.Private.CoreLib"
        && method.IsPublic && method.IsStatic && !method.Handle.IsNil && !method.IsSynthetic && method.PInvoke is null
        && method.Signature is { Header.RawValue: 0, GenericParameterCount: 0, ParameterTypes.Length: 0,
            ReturnType: { Kind: TypeKind.Class, Class: { } result } }
        && result == method.DeclaringClass;

    internal static bool IsAssemblyCollectibilitySlot(MethodInfo method) =>
        method.Name == "get_IsCollectible" && method.DeclaringClass.FullName == "System.Reflection.Assembly"
        && IsReflectionManagedBody(method);

    internal static bool IsReflectionManagedBody(MethodInfo method) =>
        ReflectionManagedBodyContract.IsName(method.DeclaringClass.FullName, method.Name)
        && method.DeclaringClass.Module == method.Module
        && method.Context.TypeArgs.Length == 0 && method.Context.MethodArgs.Length == 0
        && !method.IsSynthetic && method.PInvoke is null
        && ReflectionManagedBodyContract.IsDefinition(method.Module.Reader, method.Handle,
            method.DeclaringClass.FullName, method.Name);

    internal static string? ReflectionNativeReceiverUnsupported(MethodInfo method) =>
        ReflectionManagedBodyContract.NativeReceiverUnsupported(method.DeclaringClass.FullName, method.Name) is { } message
        && IsReflectionManagedBody(method) ? message : null;

    internal static bool IsMemberInfoPropertyName(string? owner, string name) =>
        owner == "System.Reflection.MemberInfo" && name is
            "get_Name" or "get_DeclaringType" or "get_ReflectedType" or "get_MemberType";

    internal static bool IsMemberInfoProperty(MethodInfo method)
    {
        if (!IsMemberInfoPropertyName(method.DeclaringClass.FullName, method.Name)
            || method.Module.AssemblyName != "System.Private.CoreLib" || method.Handle.IsNil
            || method.DeclaringClass.Module != method.Module || method.IsSynthetic || method.PInvoke is not null
            || method.Context.TypeArgs.Length != 0 || method.Context.MethodArgs.Length != 0
            || method.Attributes != (MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot
                | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.Abstract))
            return false;
        var signature = method.Signature;
        return signature.Header.RawValue == 0x20 && signature.GenericParameterCount == 0
            && signature.ParameterTypes.Length == 0 && (method.Name switch
            {
                "get_Name" => signature.ReturnType.IsString,
                "get_MemberType" => signature.ReturnType is { Kind: TypeKind.Class,
                    Class: { FullName: "System.Reflection.MemberTypes", IsEnum: true } },
                _ => signature.ReturnType is { Kind: TypeKind.Class, Class.FullName: "System.Type" },
            });
    }

    internal static bool IsTypeGenericPropertyName(string? owner, string name) =>
        owner == "System.Type" && name is "get_IsConstructedGenericType" or "get_IsGenericType"
            or "get_IsGenericTypeDefinition" or "get_GenericTypeArguments" or "GetGenericArguments";

    internal static bool IsTypeGenericProperty(MethodInfo method) =>
        IsTypeGenericPropertyName(method.DeclaringClass.FullName, method.Name) && IsReflectionManagedBody(method);

    internal static bool IsAbstractTypeQueryName(string? owner, string name) =>
        owner == "System.Type" && name is "GetAttributeFlagsImpl" or "get_GUID";

    internal static bool IsTypeGuid(MethodInfo method) => IsGuidGetter(method, runtime: false);
    internal static bool IsRuntimeTypeGuid(MethodInfo method) => IsGuidGetter(method, runtime: true);

    internal static bool IsTypeGuidAttributeReader(MethodInfo method) =>
        method.Name == "ReadAttribute" && method.Module.AssemblyName == "Dn2Cpp.Runtime"
        && method.DeclaringClass.Module == method.Module && method.DeclaringClass.FullName == "Dn2Cpp.Runtime.TypeGuids"
        && method.Attributes == (MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig)
        && method.Signature is { Header.RawValue: 0, GenericParameterCount: 0, ReturnType.IsString: true,
            ParameterTypes: [{ Class: { FullName: "System.Type", Module.AssemblyName: "System.Private.CoreLib" } }] };

    private static bool IsGuidGetter(MethodInfo method, bool runtime)
    {
        const MethodAttributes getter = MethodAttributes.Public | MethodAttributes.Virtual
            | MethodAttributes.HideBySig | MethodAttributes.SpecialName;
        return method.Name == "get_GUID" && method.Module.AssemblyName == "System.Private.CoreLib"
            && method.DeclaringClass.Module == method.Module && !method.Handle.IsNil && !method.IsSynthetic
            && method.Context.TypeArgs.Length == 0 && method.Context.MethodArgs.Length == 0
            && method.PInvoke is null && method.ImplAttributes == MethodImplAttributes.IL
            && (runtime
                ? method.DeclaringClass.FullName == "System.RuntimeType" && method.DeclaringClass.IsSealed
                    && method.Attributes == getter && method.Rva != 0
                : method.DeclaringClass.FullName == "System.Type" && method.Rva == 0
                    && method.Attributes == (getter | MethodAttributes.Abstract | MethodAttributes.NewSlot))
            && method.Signature is { Header.RawValue: 0x20, GenericParameterCount: 0, ParameterTypes.Length: 0,
                ReturnType: { Kind: TypeKind.Class, Class: { FullName: "System.Guid", IsValueType: true } result } }
            && result.Module == method.Module;
    }

    internal static bool IsTypeAttributeFlags(MethodInfo method)
    {
        if (method.Name != "GetAttributeFlagsImpl" || method.DeclaringClass.FullName != "System.Type"
            || method.Module.AssemblyName != "System.Private.CoreLib" || method.Handle.IsNil
            || method.DeclaringClass.Module != method.Module || method.IsSynthetic || method.PInvoke is not null
            || method.Context.TypeArgs.Length != 0 || method.Context.MethodArgs.Length != 0
            || method.Attributes != (MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.NewSlot
                | MethodAttributes.HideBySig | MethodAttributes.Abstract)
            || method.Rva != 0 || method.ImplAttributes != MethodImplAttributes.IL)
            return false;
        var signature = method.Signature;
        return signature.Header.RawValue == 0x20 && signature.GenericParameterCount == 0
            && signature.ParameterTypes.Length == 0
            && signature.ReturnType is { Kind: TypeKind.Class,
                Class: { FullName: "System.Reflection.TypeAttributes", IsEnum: true } result }
            && result.Module == method.Module;
    }
}
