namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private bool UsesLegacyWindowsDns => TargetsWindows && WindowsAppModel is "store" or "phone80" or "phone81";

    private static bool IsForwardDns(MethodInfo m) =>
        m.Name is "GetHostName" or "GetHostAddresses" or "GetHostAddressesAsync";

    internal bool ReplacesWindowsDnsBody(MethodInfo m)
    {
        if (WindowsAppModel == null || !TargetsWindows || !m.IsPublic || !m.Module.IsTargetFramework
            || m.Module.AssemblyName != "System.Net.NameResolution")
            return false;

        // Begin/EndGetHostAddresses keep their managed TaskToAsyncResult
        // wrappers. Neither IPHostEntry nor DNS records can be constructed
        // faithfully from endpoint pairs, including for numeric inputs.
        bool record = m.Name is "ResolveAddresses" or "ResolveAddressesAsync"
            or "ResolveSrv" or "ResolveSrvAsync" or "ResolveMx" or "ResolveMxAsync"
            or "ResolveTxt" or "ResolveTxtAsync" or "ResolveCName" or "ResolveCNameAsync"
            or "ResolvePtr" or "ResolvePtrAsync" or "ResolveNs" or "ResolveNsAsync";
        // .NET 11's Windows record resolver uses DnsQueryEx, which the
        // Windows 10 SDK also excludes from WINAPI_PARTITION_APP.
        if (m.DeclaringClass.FullName == "System.Net.DnsResolver") return !m.IsStatic && record;
        if (!m.IsStatic || m.DeclaringClass.FullName != "System.Net.Dns") return false;
        return record || UsesLegacyWindowsDns
            && (IsForwardDns(m) || m.Name is "GetHostEntry" or "GetHostEntryAsync"
                or "BeginGetHostEntry" or "EndGetHostEntry" or "GetHostByName" or "GetHostByAddress"
                or "BeginGetHostByName" or "EndGetHostByName" or "Resolve" or "BeginResolve" or "EndResolve");
    }

    // Bind on the reachability thread. Emission can run concurrently and must
    // use the very same overload, including the optional CancellationToken.
    private readonly Dictionary<MethodInfo, MethodInfo> _windowsDnsTargets = new();
    internal MethodInfo? WindowsDnsTarget(MethodInfo method) =>
        IsForwardDns(method) ? _windowsDnsTargets[method] : null;

    private void ReachWindowsDnsTarget(MethodInfo method)
    {
        if (!IsForwardDns(method))
        {
            ReachRootInitializer(method);
            return;
        }
        var (module, handle) = RequireShimType("Dn2Cpp.Runtime", "WindowsDns", "Windows 8.x name resolution")
            .FirstOrDefault(item => item.Module.AssemblyName == "Dn2Cpp.Runtime");
        var sig = method.Signature;
        var target = module?.ClassMap[handle].EnsureMembers().Methods.FirstOrDefault(m =>
            m.Name == method.Name && m.IsStatic && m.Rva != 0
            && m.Signature.Header.RawValue == sig.Header.RawValue
            && m.Signature.GenericParameterCount == sig.GenericParameterCount
            && SameTypeArg(m.Signature.ReturnType, sig.ReturnType)
            && SameParameterTypes(m.Signature, sig))
            ?? throw new NotSupportedException($"Missing Dn2Cpp.Runtime.WindowsDns.{method.Name} overload.");
        _windowsDnsTargets[method] = target;
        ReachEntered(target);
    }
}
