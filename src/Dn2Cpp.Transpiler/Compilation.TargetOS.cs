using System.Reflection;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly string? _targetOS;
    // The architecture suffix is selected by the target C++ compiler. Only
    // the OS part of the portable RID is known at export time.
    internal string? RuntimeIdentifierPrefix => _targetOS switch
    {
        "windows" => "win-",
        "linux" => "linux-",
        _ => null,
    };

    // Globalization properties are visible through AppContext only when supplied.
    // Effective mode defaults still govern lowering when a property is absent.
    internal (string? Invariant, string? Predefined) AppContextGlobalization { get; }
    internal bool InvariantGlobalization { get; }
    internal bool PredefinedCulturesOnly { get; }
    internal bool UseWindowsDateData => !InvariantGlobalization && _targetOS == "windows";
    internal bool TargetsLinux => _targetOS == "linux";
    internal bool TargetsWindows => _targetOS == "windows";
    // Linux supplies System.Native socket and resolver imports. Windows
    // framework IL calls Winsock and binds overlapped I/O through CoreLib.
    // Reachability and newobj must honor the same target.
    internal bool SupportsSocketPal => TargetsLinux || TargetsWindows;

    // Register actual MethodDefs in the same table consulted by branch
    // liveness, the reachability cut and lowering. Unknown targets keep the IL.
    private void RegisterTargetPredicates(Module module)
    {
        if (_targetOS is not ("windows" or "linux" or "osx" or "freebsd")
            || module.AssemblyName != "System.Private.CoreLib" || module.Index == 0)
            return;
        var reader = module.Reader;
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
}
