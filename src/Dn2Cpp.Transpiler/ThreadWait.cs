using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    internal static bool IsThreadWaitInfo(ClassInfo type)
    {
        if (type.Module.AssemblyName != "System.Private.CoreLib" || type.Handle.IsNil || type.GenericArity != 0
            || type.IsValueType || type.IsInterface || type.IsEnum || type.IsByRefLike)
            return false;
        var reader = type.Module.Reader;
        var def = reader.GetTypeDefinition(type.Handle);
        return reader.StringComparer.Equals(def.Name, "ThreadWaitInfo")
            && BinaryIntegerEndianContract.IsNamedType(reader, def.GetDeclaringType(), "System.Threading", "WaitSubsystem");
    }

    // Only the backing reference is native. Use CoreLib's volatile read,
    // compare-exchange and constructor, including the low-level wait monitor.
    internal static bool IsThreadWaitManagedBody(MethodInfo method)
    {
        bool getter = method.Name == "get_WaitInfo";
        bool invalid = method.Name == "ThrowInvalidHandleException";
        const string prefix = "<get_WaitInfo>g__AllocateWaitInfo|";
        if (!getter && !invalid && !method.Name.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var owner = method.DeclaringClass;
        if (method.Module.AssemblyName != "System.Private.CoreLib" || owner.Module != method.Module
            || owner.GenericArity != 0 || method.Handle.IsNil || method.Rva == 0
            || method.IsSynthetic || method.PInvoke is not null || method.ImplAttributes != MethodImplAttributes.IL
            || !BinaryIntegerEndianContract.IsNamedType(method.Module.Reader, owner.Handle, "System.Threading", invalid ? "WaitHandle" : "Thread"))
            return false;
        var attributes = MethodAttributes.HideBySig | (invalid ? MethodAttributes.Assembly | MethodAttributes.Static
            : getter ? MethodAttributes.Assembly | MethodAttributes.SpecialName : MethodAttributes.Private);
        var signature = method.Signature;
        var def = method.Module.Reader.GetMethodDefinition(method.Handle);
        if (def.GetDeclaringType() != owner.Handle || def.Attributes != attributes
            || !method.Module.Reader.StringComparer.Equals(def.Name, method.Name)
            || signature.Header.RawValue != (invalid ? 0 : 0x20) || signature.ParameterTypes.Length != 0)
            return false;
        return invalid ? signature.ReturnType.IsVoid
            : signature.ReturnType.Class is { } info && info.Module == method.Module && IsThreadWaitInfo(info);
    }
}

internal sealed partial class Compilation
{
    internal MethodInfo? ThreadWaitExit { get; private set; }

    internal MethodInfo? UnixInvalidWait { get; private set; }

    internal void NoteUnixInvalidWait()
    {
        if (!UsesUnixWaitSubsystem || UnixInvalidWait is not null) return;
        var core = Modules.FirstOrDefault(m => m.AssemblyName == "System.Private.CoreLib");
        if (core is null || RawMetadataDefinition(core, "System.Threading.WaitHandle") is not { } handle)
            return;
        UnixInvalidWait = GetClass(core, handle).EnsureMembers().Methods.FirstOrDefault(m =>
            m.Name == "ThrowInvalidHandleException" && CoreIntrinsics.IsThreadWaitManagedBody(m));
        if (UnixInvalidWait is not null) ReachEntered(UnixInvalidWait);
    }

    private void NoteThreadWaitUse(MethodInfo method)
    {
        if (ThreadWaitExit is not null || method.Name == "ThrowInvalidHandleException"
            || !CoreIntrinsics.IsThreadWaitManagedBody(method)) return;
        var info = method.Signature.ReturnType.Class!;
        ThreadWaitExit = info.EnsureMembers().Methods.SingleOrDefault(m => m.Name == "OnThreadExiting"
            && m.DeclaringClass == info && m.Module == info.Module && m.Rva != 0
            && m.Attributes == (MethodAttributes.Public | MethodAttributes.HideBySig)
            && m.Signature.Header.RawValue == 0x20 && m.Signature.ParameterTypes.Length == 0
            && m.Signature.ReturnType.IsVoid)
            ?? throw new NotSupportedException("CoreLib Thread.WaitInfo requires ThreadWaitInfo.OnThreadExiting()");
        Reach(ThreadWaitExit);
    }
}

internal sealed partial class MethodCompiler
{
    private bool TryThreadWaitStorage(FieldInfo field, ILOpCode op)
    {
        if (field.Name != "_waitInfo" || field.DeclaringClass != Method.DeclaringClass
            || !CoreIntrinsics.IsThreadWaitManagedBody(Method))
            return false;
        if (field.Attributes != FieldAttributes.Assembly || field.IsThreadStatic
            || field.Type.Class is not { } info || info != Method.Signature.ReturnType.Class
            || op is not (ILOpCode.Ldfld or ILOpCode.Ldflda))
            throw new NotSupportedException("Thread.WaitInfo requires its exact CoreLib reference slot");
        var slot = $"dn2cpp_thread_wait_info_slot({Cast(Pop(), "Dn2CppThread*")})";
        string address = CppTypes.StorageOf(field.Type) + "*";
        Push(StackKind.Ptr, address, $"({address}){slot}");
        Top = Top with { StaticType = TypeDesc.MakeByRef(field.Type) };
        if (op == ILOpCode.Ldfld)
            EmitVolatileRead(field.Type, Pop());
        return true;
    }
}
