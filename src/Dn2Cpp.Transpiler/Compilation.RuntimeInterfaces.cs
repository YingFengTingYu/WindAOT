namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal sealed record RuntimeInterfaceBinding(ClassInfo Receiver, ClassInfo Interface,
        MethodInfo Declaration, MethodInfo Target);

    internal readonly List<RuntimeInterfaceBinding> RuntimeInterfaceBindings = [];
    internal readonly Dictionary<MethodInfo, string> RuntimeInterfaceLowerings = new();
    internal readonly HashSet<ClassInfo> RuntimeInterfaceMetadata = [];
    private readonly HashSet<(ClassInfo, MethodInfo)> _runtimeInterfaceBindings = new();

    private static bool RuntimeDispatchInterface(ClassInfo itf) => itf.FullName is
        "System.Reflection.ICustomAttributeProvider" or "System.Reflection.IReflect"
        or "System.Reflection.IReflectableType" or "System.ICloneable"
        or "System.Runtime.Serialization.ISerializable"
        or "System.Runtime.Serialization.IDeserializationCallback"
        or "System.IConvertible" or "System.IAsyncResult"
        || itf.Namespace == "System.Numerics";

    // A registration is a native value containing one handle. Its box
    // still has a managed header. Use the regular unboxing thunks so the
    // byref receiver denotes the slot after the header, including null handles.
    internal static bool IsCancellationRegistration(ClassInfo receiver) =>
        receiver.FullName == "System.Threading.CancellationTokenRegistration"
        && receiver.IsValueType && receiver.IntrinsicCppName == "Dn2CppCancelReg*"
        && receiver.Module.AssemblyName == "System.Private.CoreLib";

    private bool RegistrationInterface(ClassInfo receiver, ClassInfo itf) =>
        IsCancellationRegistration(receiver) && itf.Module == receiver.Module
        && (itf.FullName is "System.IDisposable" or "System.IAsyncDisposable"
            || GenericDefFullName(itf) == "System.IEquatable"
                && itf.Context.TypeArgs is [{ Class: { } argument }] && argument == receiver);

    internal void PrepareRuntimeInterfaces()
    {
        var declarations = _usedVirtualDecls.ToList();
        foreach (var itf in ReferencedTypes.ToList())
        {
            if (!itf.IsInterface)
                continue;
            if (itf.FullName == "System.IConvertible")
                RuntimeInterfaceMetadata.Add(itf.EnsureMembers());
        }
        foreach (var receiver in Classes.ToList())
        {
            bool runtimeReceiver = CoreIntrinsics.RuntimeTypeInfoSymbol(receiver) is not null
                || receiver.IsIntrinsicType;
            if (receiver.IsInterface || receiver.IsEnum || receiver.FullName == "System.String" || ContainsGenericVar(receiver)
                || !runtimeReceiver && (!_allocatedRefTypes.Contains(receiver) || !InheritsFromException(receiver)))
                continue;
            // Native structs need a map only when a box can carry their payload.
            // Primitive box tokens use Primitive TypeDescs rather than allocation rows.
            // Conservative handle candidates alone do not establish a supported box.
            if (runtimeReceiver && EnsureShape(receiver).IsValueType
                && WellKnownPrimitive(receiver.FullName) is null
                && !_allocatedRefTypes.Contains(receiver))
                continue;
            foreach (var declaration in declarations)
            {
                var itf = declaration.DeclaringClass;
                if (!itf.IsInterface || itf.FullName == "System.IConvertible"
                    || declaration.IsStatic || !(RuntimeDispatchInterface(itf) || RegistrationInterface(receiver, itf))
                    || declaration.Context.MethodArgs.Length != 0
                    || !ImplementsInterface(receiver, itf))
                    continue;
                if (!_runtimeInterfaceBindings.Add((receiver, declaration)))
                    continue;
                var target = ResolveItfImplOrNull(receiver, declaration)
                    ?? (runtimeReceiver ? RuntimeFacadeInterfaceTarget(receiver, declaration) : null);
                if (target is null)
                    continue;
                target.EnsureSignature();
                RuntimeInterfaceMetadata.Add(itf);
                if (runtimeReceiver)
                    RuntimeInterfaceBindings.Add(new(receiver, itf, declaration, target));
                string? dispatch = RuntimeInterfaceDispatch(target);
                if (dispatch is not null)
                {
                    RuntimeInterfaceLowerings[target] = dispatch;
                    NoteIntrinsicFtnTarget(target);
                }
                else
                {
                    ReachIntrinsicTypeMethod(target);
                }
            }
        }
    }

    // Reflection handles use abstract CLR facades as their concrete runtime type.
    // Their public abstract slots still have the same native lowering as direct calls.
    private static MethodInfo? RuntimeFacadeInterfaceTarget(ClassInfo receiver, MethodInfo declaration)
    {
        for (var level = receiver; level is not null; level = level.BaseClass)
        {
            if (!level.IsIntrinsicType
                || level.EnsureMembers().MethodsNamed(declaration.Name) is not { } methods)
                continue;
            foreach (var method in methods)
                if (!method.IsStatic && method.IsPublic && method.SigKey == declaration.SigKey)
                    return method;
        }
        return null;
    }

    private static string? RuntimeInterfaceDispatch(MethodInfo target) =>
        CoreIntrinsicTypeMaps.RuntimeInterfaceDispatch(target.DeclaringClass.Module.AssemblyName,
            target.DeclaringClass.FullName, target.DeclaringClass.Module.Owner.UsePortableMemoryMaps);

    internal void ReachRuntimeInterfaceBody(MethodInfo target)
    {
        RuntimeInterfaceLowerings.Remove(target);
        ReachIntrinsicTypeMethod(target);
        DrainReachability();
    }
}
