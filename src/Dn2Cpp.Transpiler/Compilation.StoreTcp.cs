using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Store 8.x has no app-partition Winsock PAL. A StreamSocket is not a
    // native SOCKET: prevent unsupported methods from inspecting or sharing
    // an uninitialized SafeSocketHandle, including through a method group.
    // Phone has a public synchronous Winsock subset. Only use this
    // replacement for Phone when the caller selected it for the whole app.
    private bool UsesStoreTcp { get; }

    internal bool ReplacesStoreSocketBody(MethodInfo m)
    {
        if (!UsesStoreTcp || !m.Module.IsTargetFramework || m.Module.AssemblyName != "System.Net.Sockets") return false;
        if (m.DeclaringClass.FullName == "System.Net.Sockets.NetworkStream")
            // Keep the framework's TimeSpan conversion and range checks. It
            // forwards to Close(int), before the stream marks itself disposed.
            return !m.IsStatic && (m.Name == "get_CanTimeout" || m.Name == "Close"
                && m.Signature.ParameterTypes is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }]);
        if (m.DeclaringClass.FullName != "System.Net.Sockets.Socket") return false;
        if (m.IsStatic) return m.IsPublic && m.Name is "ConnectAsync" or "Select" or "CancelConnectAsync";
        // Socket.Close() calls Dispose(), which dispatches virtual Dispose(bool)
        // before suppressing finalization. Let derived sockets run their cleanup.
        if (m.Name is "Dispose" or "Close" && m.Signature.ParameterTypes.IsEmpty) return false;
        // NetworkStream uses internal overloads for disposal, timeout settings
        // and asynchronous I/O. TcpClient itself calls the public methods.
        return m.IsPublic || m.Name is ".ctor" or "Dispose" or "InternalShutdown" or "ReceiveAsync"
            or "SendAsyncForNetworkStream" or "SetSocketOption";
    }

    private readonly Dictionary<MethodInfo, MethodInfo?> _storeSocketTargets = new();
    internal MethodInfo? StoreSocketTarget(MethodInfo method) => _storeSocketTargets[method];

    private void ReachStoreSocketTarget(MethodInfo method)
    {
        var (module, handle) = RequireShimType("Dn2Cpp.Runtime", "StoreTcp", "Windows Store TCP")
            .FirstOrDefault(item => item.Module.AssemblyName == "Dn2Cpp.Runtime");
        if (module == null) throw new NotSupportedException("Missing Dn2Cpp.Runtime.StoreTcp.");
        string name = method.Name == ".ctor" ? "Create" : method.Name;
        bool Matches(MethodInfo target)
        {
            if (method.IsStatic || !target.IsStatic || target.Name != name || target.Rva == 0) return false;
            var source = method.Signature;
            var dest = target.Signature;
            if (source.GenericParameterCount != 0 || dest.GenericParameterCount != 0
                || !SameTypeArg(source.ReturnType, dest.ReturnType)
                || dest.ParameterTypes.Length != source.ParameterTypes.Length + 1
                || dest.ParameterTypes[0].Class != method.DeclaringClass) return false;
            for (int i = 0; i < source.ParameterTypes.Length; ++i)
                if (!SameTypeArg(source.ParameterTypes[i], dest.ParameterTypes[i + 1])) return false;
            return true;
        }
        var target = module.ClassMap[handle].EnsureMembers().Methods.FirstOrDefault(Matches);
        _storeSocketTargets[method] = target;
        ReachRootInitializer(method);
        if (target != null) ReachEntered(target);
    }
}
