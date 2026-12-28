using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly string? _targetOS;

    private static string? ResolveTargetOS(TranspileOptions options)
    {
        static string? Normalize(string? value) => value?.ToLowerInvariant() switch
        {
            "macos" or "darwin" => "osx",
            "win" => "windows",
            var os => os,
        };

        string? explicitOS = Normalize(options.TargetOS);
        string? scanOS = Normalize(options.IlcGraph?.TargetOS);
        if (explicitOS != null && scanOS != null && explicitOS != scanOS)
            throw new NotSupportedException("The target OS differs from the ILC scan.");
        return explicitOS ?? scanOS;
    }

    // Register actual MethodDefs in the same table consulted by branch
    // liveness, the reachability cut and lowering. Unknown targets keep the IL.
    private void RegisterTargetPredicates(Module module)
    {
        if (_targetOS is not ("windows" or "linux" or "osx" or "freebsd")
            || module.AssemblyName != "System.Private.CoreLib" || module.Index == 0)
            return;
        var reader = module.Reader;
        if (_ilcGraph?.IsVerifiedApplication(reader.GetGuid(reader.GetModuleDefinition().Mvid)) == true)
            return;
        foreach (var owner in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(owner);
            if (!type.GetDeclaringType().IsNil || !reader.StringComparer.Equals(type.Name, "OperatingSystem")
                || !reader.StringComparer.Equals(type.Namespace, "System") || type.GetGenericParameters().Count != 0)
                continue;
            foreach (var handle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(handle);
                const MethodAttributes mask = MethodAttributes.MemberAccessMask | MethodAttributes.Static | MethodAttributes.PinvokeImpl;
                if ((method.Attributes & mask) != (MethodAttributes.Public | MethodAttributes.Static)
                    || method.RelativeVirtualAddress == 0 || !FeatureGuardMetadata.IsStaticBooleanSignature(reader, method.Signature))
                    continue;
                string name = reader.GetString(method.Name);
                bool? value = name switch
                {
                    "IsWindows" => _targetOS == "windows",
                    "IsLinux" => _targetOS == "linux",
                    "IsMacOS" => _targetOS == "osx",
                    "IsFreeBSD" => _targetOS == "freebsd",
                    "IsAndroid" or "IsBrowser" or "IsIOS" or "IsMacCatalyst"
                        or "IsTvOS" or "IsWatchOS" or "IsWasi" => false,
                    _ => null,
                };
                if (value is not { } answer)
                    continue;
                module.FeatureGuardValues.Add(handle, answer);
                module.FeatureGuardGetters.Add((owner, name), handle);
                _featureGuardGetterNames.Add(name);
            }
            break;
        }
    }

    // An explicit reference alone doesn't activate an ILC application module.
    // The official scan imports its module initializer as a body. A C++-only
    // use also needs it, even if no node was marked by the scanner.
    private readonly HashSet<Module> _activeIlcModules = new();

    internal bool UsesModuleInitializer(Module module) =>
        UsesIlc(module) ? module == AppModule || _activeIlcModules.Contains(module)
            : !IsFrameworkAssemblyName(module.AssemblyName);

    private void ActivateIlcModule(Module module)
    {
        if (!UsesIlc(module) || !_activeIlcModules.Add(module))
            return;
        if (module.ClassMap.TryGetValue(SRME.TypeDefinitionHandle(1), out var global)
            && global.Name == "<Module>" && global.MembersReady && global.StaticCctor is { } initializer
            && !Reachable.Contains(initializer))
            Reach(initializer);
    }
}
