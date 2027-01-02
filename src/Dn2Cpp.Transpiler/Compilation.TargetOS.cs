using System.Reflection;
using System.Reflection.Metadata.Ecma335;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly string? _targetOS;
    private readonly bool _appleSimulator;
    private readonly string? _targetLibc;
    // The architecture suffix is selected by the target C++ compiler. Only
    // the OS part of the portable RID is known at export time.
    internal string? RuntimeIdentifierPrefix => _targetOS switch
    {
        "windows" => "win-",
        "linux" => _targetLibc switch { "musl" => "linux-musl-", "bionic" => "linux-bionic-", _ => "linux-" },
        "android" => "android-",
        _ when TargetsApple => _targetOS + (_appleSimulator ? "simulator-" : "-"),
        _ => null,
    };

    // Globalization properties are visible through AppContext only when supplied.
    // Effective mode defaults still govern lowering when a property is absent.
    internal (string? Invariant, string? Predefined) AppContextGlobalization { get; }
    internal bool InvariantGlobalization { get; }
    internal bool PredefinedCulturesOnly { get; }
    internal bool UseWindowsDateData => !InvariantGlobalization && _targetOS == "windows";
    internal bool UseIcuDateData { get; private set; }
    internal bool UseAppleHybridDateData { get; private set; }
    internal bool UseIcuEraData => UseIcuDateData && (TargetsLinux || TargetsApple);
    internal bool UseNamedEraData => UseIcuEraData || UseAppleHybridDateData;
    internal bool UseAndroidIcu => TargetsAndroid && UseIcuDateData;
    internal bool UseBclNormalization => UseAndroidIcu || (TargetsApple && UseNamedDateData);
    internal bool UseNamedDateData => UseWindowsDateData || UseIcuDateData || UseAppleHybridDateData;
    internal bool NeedsCalendarIcuProbe { get; set; }
    internal bool NeedsCalendarNlsProbe { get; set; }
    internal bool TargetsLinux => _targetOS == "linux";
    internal bool TargetsAndroid => _targetOS == "android";
    internal bool TargetsIosArmv6 => _targetOS == "ios" && _targetCpu == TargetCpu.Armv6;
    internal bool TargetsApple => AppleTarget.SystemFor(_targetOS) != null;
    internal bool UsesUnixPal => TargetsLinux || TargetsAndroid || TargetsApple;
    internal bool UsesUnixWaitSubsystem => TargetsLinux || TargetsApple;
    internal bool TargetsWindows => _targetOS == "windows";
    internal bool TargetsX86Desktop => TargetsWindows && WindowsAppModel == null && _targetCpu == TargetCpu.X86;
    internal bool UsePortableMemoryMaps { get; }
    internal bool IsIntrinsicType(string name) => CoreIntrinsicTypeMaps.IsIntrinsicType(name, UsePortableMemoryMaps);
    internal (string CppType, string TypeInfo)? PortableMap(string? name) =>
        CoreIntrinsicTypeMaps.PortableMap(name, UsePortableMemoryMaps);
    internal string? IntrinsicDefinitionCppType(string name) =>
        CoreIntrinsics.IntrinsicGenericCppType(name) ?? PortableMap(name)?.CppType;
    // Linux supplies System.Native socket and resolver imports. Windows
    // framework IL calls Winsock and binds overlapped I/O through CoreLib.
    // Reachability and newobj must honor the same target.
    internal bool SupportsSocketPal => UsesUnixPal || TargetsWindows;

    // Register actual MethodDefs in the same table consulted by branch
    // liveness, the reachability cut and lowering. Unknown targets keep the IL.
    private void RegisterTargetPredicates(Module module)
    {
        if (!TargetsApple && _targetOS is not ("windows" or "linux" or "android" or "freebsd")
            || module.AssemblyName != "System.Private.CoreLib" || module.Index == 0)
            return;
        var reader = module.Reader;
        // A Windows CoreLib supplied to a cross export does not have the Unix
        // calendar imports, even when the requested target is Unix.
        // iOS uses the hybrid Foundation backend. Its ICU compatibility
        // exports are placeholders, not a dynamically loadable ICU backend.
        if (UsesUnixPal && !InvariantGlobalization)
            for (int i = 1; i <= reader.GetTableRowCount(TableIndex.ModuleRef); ++i)
                if (reader.StringComparer.Equals(reader.GetModuleReference(SRME.ModuleReferenceHandle(i)).Name,
                        "libSystem.Globalization.Native"))
                {
                    if (TargetsApple && _targetOS != "osx") UseAppleHybridDateData = true;
                    else UseIcuDateData = true;
                    break;
                }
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
                    "IsAndroid" => TargetsAndroid,
                    "IsIOS" => _targetOS is "ios" or "maccatalyst",
                    "IsMacCatalyst" => _targetOS == "maccatalyst",
                    "IsTvOS" => _targetOS == "tvos",
                    "IsWatchOS" => _targetOS == "watchos",
                    "IsBrowser" or "IsWasi" => false,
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
