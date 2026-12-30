using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Android's .NET 11 CoreCLR pack owns validation, GCHandle conversion,
    // span pinning and the generated bool wrappers. Only the VM imports
    // inside those bodies are supplied by the SDK-enabled runtime.
    private bool TryEmitJavaMarshal(MethodInfo callee, PInvokeInfo import)
    {
        const MethodImportAttributes binding = MethodImportAttributes.ExactSpelling
            | MethodImportAttributes.CallingConventionWinApi;
        const MethodAttributes native = MethodAttributes.Static | MethodAttributes.HideBySig
            | MethodAttributes.PinvokeImpl;
        const string ns = "System.Runtime.InteropServices.Java";
        var module = callee.Module;
        var owner = callee.DeclaringClass;
        var sig = callee.Signature;
        if (!_c.TargetsAndroid || !_c.JavaMarshalEnabled || import.ModuleName != "QCall"
            || import.ImportAttributes != binding || module.Index <= 0
            || module.AssemblyName != "System.Private.CoreLib" || owner.FullName != ns + ".JavaMarshal"
            || callee.Handle.IsNil || owner.Handle.IsNil || callee.Rva != 0
            || callee.ImplAttributes != MethodImplAttributes.PreserveSig
            || sig.Header.RawValue != 0 || sig.GenericParameterCount != 0
            || sig.RequiredParameterCount != sig.ParameterTypes.Length)
            return false;

        var reader = module.Reader;
        if (reader.GetAssemblyDefinition().Version.Major != 11
            || reader.GetMethodDefinition(callee.Handle).GetDeclaringType() != owner.Handle
            || !BinaryIntegerEndianContract.IsNamedType(reader, owner.Handle, ns, "JavaMarshal"))
            return false;

        static bool Scalar(TypeDesc t, PrimitiveTypeCode code) =>
            t.Kind == TypeKind.Primitive && t.Primitive == code && !t.IsCanonPlaceholder;
        static bool VoidPointer(TypeDesc t) =>
            t is { Kind: TypeKind.Pointer, IsFunctionPointer: false, Element.IsVoid: true };
        bool Wrapper(string name) => callee.Attributes == (native | MethodAttributes.Assembly)
            && callee.Name.StartsWith($"<{name}>g____PInvoke|", StringComparison.Ordinal)
            && Scalar(sig.ReturnType, PrimitiveTypeCode.Int32);
        bool LocalStruct(ClassInfo type, string space, string name) =>
            type.Module == module && !type.Handle.IsNil && type.IsValueType
            && BinaryIntegerEndianContract.IsNamedType(reader, type.Handle, space, name);

        var ps = sig.ParameterTypes;
        switch (import.RawEntryPoint)
        {
            case "JavaMarshal_Initialize" when Wrapper("InitializeInternal")
                && ps is [var callback] && Scalar(callback, PrimitiveTypeCode.IntPtr):
                Push(StackKind.I4, "int32_t", $"dn2cpp_java_initialize((intptr_t)({Pop().Expr}))");
                break;
            case "JavaMarshal_CreateReferenceTrackingHandle"
                when callee.Attributes == (native | MethodAttributes.Private)
                && callee.Name == "CreateReferenceTrackingHandleInternal"
                && Scalar(sig.ReturnType, PrimitiveTypeCode.IntPtr)
                && ps is [{ Kind: TypeKind.Class, Class: { } stack }, var context] && VoidPointer(context)
                && LocalStruct(stack, "System.Runtime.CompilerServices", "ObjectHandleOnStack"):
            {
                if (_c.EnsureShape(stack).Fields.Where(f => !f.IsStatic).ToArray() is not
                    [{ Name: "_ptr", Type: { Kind: TypeKind.Pointer, Element.IsObject: true } } pointer])
                    throw new NotSupportedException("JavaMarshal: unexpected ObjectHandleOnStack layout");
                string data = Pop().Expr;
                string slot = Pop().Expr;
                string target = NewTemp("Dn2CppObject*");
                Emit($"std::memcpy(&{target}, ({slot}).{pointer.CppAccess}, sizeof({target}));");
                Push(StackKind.I8, "intptr_t", $"dn2cpp_java_alloc_cross_reference({target}, (intptr_t)({data}))");
                break;
            }
            case "JavaMarshal_GetContext" when Wrapper("GetContextInternal")
                && ps is [var token, { Kind: TypeKind.Pointer, IsFunctionPointer: false, Element: { } p }]
                && Scalar(token, PrimitiveTypeCode.IntPtr) && VoidPointer(p):
            {
                string slot = Cast(Pop(), "void*");
                string handle = Pop().Expr;
                string data = NewTemp("intptr_t");
                string ok = NewTemp("int32_t");
                Emit($"{ok} = dn2cpp_java_try_get_context((intptr_t)({handle}), &{data});");
                Emit($"std::memcpy({slot}, &{data}, sizeof({data}));");
                Push(StackKind.I4, "int32_t", ok);
                break;
            }
            case "JavaMarshal_FinishCrossReferenceProcessing"
                when callee.Attributes == (native | MethodAttributes.Private)
                && callee.Name == "FinishCrossReferenceProcessing" && sig.ReturnType.IsVoid
                && ps is [{ Kind: TypeKind.Pointer, Element: { Kind: TypeKind.Class, Class: { } args } },
                    var count, var array]
                && LocalStruct(args, ns, "MarkCrossReferencesArgs")
                && Scalar(count, PrimitiveTypeCode.UIntPtr) && VoidPointer(array):
            {
                string handles = Cast(Pop(), "void*");
                string length = Pop().Expr;
                string batch = Cast(Pop(), "void*");
                Emit($"dn2cpp_java_finish({batch}, (uintptr_t)({length}), (const Dn2CppGCHandle*)({handles}));");
                break;
            }
            default: return false;
        }
        _c.NoteBoundary(Method, "intrinsic", import.ModuleName, import.EntryPoint);
        return true;
    }
}
