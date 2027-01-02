using System.Globalization;
using Dn2Cpp;

namespace WindAOT;

internal sealed class Arguments
{
    internal GlobalizationSettings Globalization { get; private set; }
    internal Dictionary<string, string> RuntimeProperties { get; } = new(StringComparer.Ordinal);
    internal bool StackTraceSupport => FeatureGuardMetadata.NativeSetting(FeatureGuardMetadata.StackTraceSwitch,
        true, FeatureSwitches, RuntimeProperties);
    internal bool UseSystemResourceKeys => FeatureGuardMetadata.NativeSetting(FeatureGuardMetadata.ResourceKeysSwitch,
        false, FeatureSwitches, RuntimeProperties);
    internal bool StartupHookSupport => FeatureGuardMetadata.NativeSetting(FeatureGuardMetadata.StartupHookSwitch,
        false, FeatureSwitches, RuntimeProperties);
    internal FrameworkRequest? RequestedFramework { get; private set; }
    internal bool InvariantGlobalization => Globalization.Invariant;
    internal bool PredefinedCulturesOnly => Globalization.PredefinedOnly;
    internal string InvariantGlobalizationSource => Globalization.InvariantSource;
    internal string PredefinedCulturesOnlySource => Globalization.PredefinedSource;

    internal string Input { get; private set; } = "";
    internal string? Output { get; private set; }
    internal string? Report { get; private set; }
    internal bool Archive { get; private set; }
    internal bool Check { get; private set; }
    internal bool Closure { get; private set; }
    internal bool Trim { get; private set; } = true;
    internal bool Verbose { get; private set; }
    internal bool CompactConsole { get; private set; }
    internal bool CompactTypeof { get; private set; }
    private bool PortableHttp { get; set; }
    internal CryptoProvider Crypto { get; private set; }
    internal string CryptoBackend => Crypto.NativeBackend();
    internal string? TlsProvider { get; private set; }
    internal string? ChainProvider { get; private set; }
    internal string? WindowsSocketProvider { get; private set; }
    internal bool PhoneStreamSocket => WindowsSocketProvider == "streamsocket" && Profile.Windows?.Model is "phone80" or "phone81";
    internal ManagedCryptoRoute Tls => Crypto.TlsRoute(Platform, TlsProvider, Profile.Windows?.Model);
    internal ManagedCryptoRoute Chain => Crypto.ChainRoute(Platform, ChainProvider, Profile.Windows?.Model, Tls);

    // The desktop BCL depends on the target's TLS and socket PALs. Keep
    // portable Linux exports usable without a matching NativeAOT pack.
    internal bool FrameworkHttp => !PortableHttp && WindowsApp == null && Crypto is not (CryptoProvider.MbedTls or CryptoProvider.Disabled) &&
        (Profile.IsApple || Profile.System == TargetSystem.Windows ||
         Profile.System == TargetSystem.Linux && Profile.Cpu is TargetCpu.Auto or TargetCpu.X64 or TargetCpu.Arm64);
    internal Dn2Cpp.ReflectionTrimLevel ReflectionPolicy { get; private set; } = Dn2Cpp.ReflectionTrimLevel.Aggressive;
    internal bool DiscoverRetainedMembers { get; private set; }
    internal Dn2Cpp.ReflectionMemberPolicy ReflectionMembers { get; private set; }
    internal bool PreinitializeStatics { get; private set; }
    internal bool StackTraceLineNumbers { get; private set; }
    internal int Jobs { get; private set; } = 2;
    internal int CppUnitKiB { get; private set; } = 1024;
    internal TargetProfile Profile { get; private set; } = null!;
    internal WindowsPackage? WindowsApp { get; private set; }
    internal string? CustomNativeMain { get; private set; }
    internal bool WindowsLibrary { get; private set; }
    internal bool WindowsDll => WindowsLibrary || CustomNativeMain == "shared";
    internal UwpProject? Uwp { get; private set; }
    internal AppleExport? Apple { get; private set; }
    internal AppleSdkProject? AppleProject { get; private set; }
    internal AppleSdkInput? AppleSdk { get; private set; }
    private bool ExplicitMinimum { get; set; }
    private (bool? Invariant, bool? Predefined) AppleGlobalization { get; set; }
    internal string? RuntimePack { get; private set; }
    internal bool ExternalRuntimePack { get; private set; }
    internal bool LegacyAndroid { get; private set; }
    internal AndroidProject? Android { get; private set; }
    internal AndroidActivityInput? Activity { get; private set; }
    internal AndroidSdkInput? Sdk { get; private set; }
    internal string? AndroidLibrary { get; private set; }
    internal bool AndroidWindow { get; private set; }
    internal List<string> AndroidPermissions { get; } = [];
    internal string? MemberDestination { get; private set; }
    internal string Target => Profile.Architecture;
    internal string Platform => Profile.Platform;
    internal Dictionary<string, bool> FeatureSwitches { get; } = new(StringComparer.Ordinal);
    internal List<string> References { get; } = [];
    internal List<string> DirectPInvokes { get; } = [];
    internal List<string> UnmanagedEntryPointAssemblies { get; } = [];
    internal List<string> Content { get; } = [];
    internal List<string> AndroidArguments { get; } = [];
    internal List<string> ReflectionRoots { get; } = ["System.Enum, System.Private.CoreLib"];
    internal List<RuntimeDirectiveFile> RuntimeDirectives { get; } = new();
    internal List<TrimmingDescriptorFile> TrimmerRootDescriptors { get; } = new();
    internal List<SubstitutionFile> Substitutions { get; } = new();
    internal MethodOrderFile? MethodOrder { get; private set; }

    internal const string Usage = """
        WindAOT 0.3 | dn2cpp | C++11
        windaot <app.dll> --check [--report <new directory>]
        windaot <app.dll> -o <new directory> [--content <directory or file>]
        windaot <app.dll> --windows-project <new archive.zip> [--content <directory or file>]
        windaot <trusted.csproj> --windows-model uwp --target x64 -o <new directory>
        windaot <app.dll> --platform macos --target arm64 --apple-output app --xcode-project <new directory>
        windaot <app.dll> --platform ios --abi simulator --target arm64 -o <new directory>
        windaot --apple-sdk-project <trusted.csproj> --platform ios --abi device --xcode-project <new directory>
        windaot <app.dll> --android-project <new directory> [--abi <comma-separated ABIs>]
        windaot <library.dll> --android-library <name> --android-project <new directory>
        windaot --android-activity <SDK capture> --android-project <new directory>
        windaot --android-sdk <NativeAOT SDK capture> --android-project <new directory>

        -r, --reference <file|directory>   Add a managed assembly or search directory.
        --target <architecture>           x64 (Windows/Linux default), x86, arm64, arm32. Linux also accepts ppc64, ppc64le.
                                          Apple defaults to arm64, or x64 for supported Macs and simulators on Intel.
                                          watchOS devices also accept armv7k and arm64_32 (AArch64 ILP32).
                                          Legacy macOS x86 and iOS armv7/armv6 need matching external PAL archives.
                                          Windows arm32 is experimental (win-arm, MSVC v143).
                                         Experimental Linux targets include armv5, armv6, riscv32, riscv64, ppc32,
                                         mips32, mips32le, mips64, mips64le, s390x, loongarch32, loongarch64, sparc64 and sh4.
        --platform <os>                   windows, linux, android, macos (osx), maccatalyst, ios, tvos, visionos or watchos.
                                          Append simulator for simulator targets. Defaults to host.
        --linux-libc <glibc|musl|bionic>  Linux C ABI (glibc default; experimental musl/Bionic).
        --xcode-project <new directory>   Export CMake and configure an immediately usable .xcodeproj on macOS.
        --apple-sdk <version>             Select an installed Apple SDK version. Otherwise use the selected Xcode default.
        --apple-output <product>          executable (macOS default), app (other Apple platforms), dylib or static.
        --apple-entry <mode>              managed Main owns lifecycle, or console (native Apple host).
        --apple-sdk-project <csproj>      Build a trusted .NET 11 Apple SDK app and import its native bindings.
        --apple-configuration <name>      Apple SDK project build configuration (default Release).
        --apple-tfm <framework>           Apple SDK project TFM for a multi-target project.
        --apple-framework <name>          Link a system framework. Repeatable.
        --apple-native <file>             Include C/C++/Objective-C sources, headers or .a archives. Repeatable.
        --apple-plist <path>              XML Info.plist for an Apple bundle.
        --apple-entitlements <path>       Entitlements for a signed app.
        --apple-team <id>                 Xcode development team (automatic signing unless overridden).
        --apple-sign <identity>           off, - (ad hoc), automatic or a signing identity.
        --apple-provision <name>          Xcode provisioning profile specifier for manual signing.
        --custom-native-main <mode>       Windows x64 desktop host calls __managed__Main (executable or shared).
        --windows-library                 Windows x64 DLL with named UnmanagedCallersOnly exports and no Main.
        --windows-model <model>           desktop (default), uwp (uap), store, phone81 (WinRT), phone80 (native).
        --windows-sdk <version>           Windows 10 SDK build (e.g. 10.0.26100.0) or historical 8.0 / 8.1 SDK.
        --windows-toolset <toolset>       MSVC family, e.g. v143. Only x86/x64 desktop accepts v141_xp.
        --windows-family <family>         UWP universal (default), desktop or mobile (x86 emulator, arm32 device).
        --windows-package <name>          Package identity. Use a distinct name for development.
        --windows-publisher <subject>     Package publisher, e.g. "CN=Example".
        --windows-version <version>       Four-part package version (default 1.0.0.0).
        --windows-product-id <guid>       Stable phone product identifier.
        --windows-socket-provider <name>  Phone 8.x: winsock (default) or streamsocket (outbound TCP only).
        --windows-internet-client         Declare internetClient in a generated AppX or ID_CAP_NETWORKING in a Phone 8.0 XAP.
        --winmd <Windows.winmd>           SDK metadata for raw WinRT interface bindings.
        --uwp-configuration <name>       Build a modern .NET UWP project with MSBuild (default Release).
        --uwp-msbuild <path|dotnet>      MSBuild.exe for UWP/XAML (default) or dotnet for a custom CoreWindow project.
        --uwp-manifest <file|@property>  Custom UWP manifest, or an evaluated MSBuild property containing its path.
        --uwp-assets <dir|@property>     Additional package Assets directory for a custom UWP build.
        --uwp-resources <path|@property> Custom .resw directory or list of relative .resw files for MakePRI.
        --abi <Apple ABI>                 device or simulator, or a complete Apple RID such as iossimulator-x64.
        --abi <Android ABI>               armeabi-v7a, arm64-v8a, x86 or x86_64. Android Studio defaults to all four.
                                         Experimental riscv64 needs a matching pack, invariant mode and API 35+.
        --min-os <version>                Apple deployment target (macOS 14.0, iOS 15.0), Windows version,
                                          Linux glibc ABI or Android API (default 24, riscv64 35).
                                          Windows desktop defaults to 6.1 for x86/x64, 6.2 for arm32 and 10.0 for arm64.
                                          Explicit XP targets are 5.1 for x86 SP3 and 5.2 for x64 SP2.
        --runtime-pack <directory>        Locked platform runtime pack or multi-target bundle.
        --external-runtime-pack <dir>     Explicitly trust an independent windaot-external-v1 pack and its manifest.
        --android-activity <directory>    Import one supported SDK Activity with its compiled resources and bindings.
        --android-sdk <directory>         Experimental .NET Android SDK project, one captured ABI. Also accepts --check.
        --android-library <name>          Export lib<name>.so for an external host. --android-project produces an AAR project.
        --android-window                  Host Main with a SurfaceView and input events (project or check).
        --android-permission <name>       Declare one android.permission.* for the window host. Repeatable.
        --application-id <id>             Apple bundle identifier or Android Studio application ID.
        --android-argument <arg>          Package one fixed Main argument. Repeat to preserve order.
        --compile-sdk <api>               Android SDK used at build time (default 36).
        --target-sdk <api>                Android runtime behavior target (default up to 36).
        --ndk-version <revision>          Android Studio NDK revision (default 27.3.13750724).
                                         Experimental 16.1.4479499 adds armeabi, mips and mips64 (invariant only).
        --invariant-globalization <bool>  Override System.Globalization.Invariant (true or false).
        --predefined-cultures-only <bool> Override System.Globalization.PredefinedCulturesOnly.
        --feature <name> <bool>           Fold FeatureSwitchDefinition getters. Repeatable. Leaves AppContext unchanged.
        --reflection-root <type>          Keep reflection metadata. Repeatable.
        --direct-pinvoke <module[!entry]> Bind an exact native import at link time. Repeatable.
        --preinitstatics                  Evaluate supported application static initializers during export.
        --stack-trace-line-numbers        Embed file paths and lines from matching application portable PDBs.
        --rdxml <file>                    Read NativeAOT runtime directives. Repeatable.
        --descriptor <file>               Read an ILLink root descriptor. Repeatable.
        --substitution <file>             Apply application ILLink substitutions. Repeatable.
        --order <file>                    Order non-generic application methods by NativeAOT symbol (Windows, Apple).
        --generateunmanagedentrypoints <assembly>
                                          Export named unmanaged entries only from the main assembly and
                                          listed application assemblies. Repeatable on Windows desktop and Apple.
        --reflection-trim-level <mode>    aggressive (default), conservative, or none.
        --reflection-discovery <mode>     strict (default) or retained for lookups on trimmed types.
        --reflection-members <mode>       Application method/field rows under aggressive trimming:
                                          default, roots or usage.
        --compact-typeof                  Allow packed reflection metadata for static typeof sites.
        --compact-console                 Use the smaller UTF-8 console on Windows (fewer overloads).
        --portable-http                   Use portable HTTP without managed stream callbacks (desktop Windows Vista+).
        --crypto-backend <mode>           auto/system, portable (Linux or Windows Store/Phone 8.x),
                                          openssl or disabled (Linux only).
        --tls-provider <mode>             SslStream and default chain PAL: system, openssl, mbedtls or disabled.
        --chain-provider <mode>           Override X509Chain in Windows apps: system (UWP), mbedtls or disabled.

        --no-ildiet                       Skip the optional IL pre-trim pass.
        --closure                         Trace reachability and identities in the report or generated/closure.
        --jobs <n>                        Maximum parallel code generation jobs (default 2).
        --cpp-unit-kib <n>                Target size for split C++ files in KiB (default 1024).
        --verbose                         Print detailed diagnostics.

        Each globalization switch overrides the adjacent <app>.runtimeconfig.json setting.
        Invariant defaults to false. PredefinedCulturesOnly defaults to the effective Invariant value.
        References beside the input are resolved from its assembly dependencies.
        Windows/Linux default to x64, Apple to arm64. Select an explicit CPU for other ABIs. Each target needs matching IL.
        The native project requires CMake and a C++ toolchain. No .NET runtime is shipped.
        """;

    internal Arguments ForAndroidAbi(TargetProfile profile, string stage)
    {
        var job = (Arguments)MemberwiseClone();
        job.Profile = profile;
        job.MemberDestination = Path.Combine(Output!, "native", profile.Abi);
        job.Output = Path.Combine(stage, "native", profile.Abi);
        return job;
    }

    internal static Arguments Parse(string[] args)
    {
        var result = new Arguments();
        string? platform = null, architecture = null, abi = null, minimum = null, linuxLibc = null;
        string? model = null, windowsSdk = null, toolset = null, family = null;
        string? package = null, publisher = null, version = null, productId = null, winmd = null;
        bool internetClient = false;
        string? configuration = null, msbuild = null, manifest = null, assets = null, resources = null;
        var directivePaths = new List<string>();
        string? compile = null, target = null, id = null, ndk = null, activity = null, sdkPath = null;
        bool android = false;
        var apple = new AppleExport();
        string? appleProject = null, appleConfiguration = null, appleTfm = null;
        bool cryptoSpecified = false;
        bool? invariant = null, predefined = null;
        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            string Next()
            {
                if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]))
                    throw new ArgumentException($"Missing value for {flag}.");
                return args[i];
            }
            switch (flag)
            {
                case "--check": result.Check = true; break;
                case "--closure": result.Closure = true; break;
                case "--no-ildiet": result.Trim = false; break;
                case "--verbose": result.Verbose = true; break;
                case "--compact-typeof": result.CompactTypeof = true; break;
                case "--compact-console": result.CompactConsole = true; break;
                case "--portable-http": result.PortableHttp = true; break;
                case "--tls-provider":
                    if (result.TlsProvider != null) throw new ArgumentException("Duplicate --tls-provider.");
                    result.TlsProvider = Next();
                    break;
                case "--chain-provider":
                    if (result.ChainProvider != null) throw new ArgumentException("Duplicate --chain-provider.");
                    result.ChainProvider = Next();
                    break;
                case "--crypto-backend":
                    if (cryptoSpecified) throw new ArgumentException("Duplicate --crypto-backend.");
                    cryptoSpecified = true;
                    result.Crypto = CryptoPolicy.Parse(Next());
                    break;
                case "--feature":
                    string name = Next();
                    if (!bool.TryParse(Next(), out bool value))
                        throw new ArgumentException("Use --feature <name> true or false.");
                    FeatureGuardMetadata.ValidateSwitch(name, value);
                    if (!result.FeatureSwitches.TryAdd(name, value))
                        throw new ArgumentException($"Duplicate --feature setting for '{name}'.");
                    break;
                case "--invariant-globalization":
                    invariant = GlobalizationSettings.CommandLine(flag, Next(), invariant);
                    break;
                case "--predefined-cultures-only":
                    predefined = GlobalizationSettings.CommandLine(flag, Next(), predefined);
                    break;
                case "--reflection-discovery":
                    result.DiscoverRetainedMembers = Next() switch
                    {
                        "strict" => false,
                        "retained" => true,
                        _ => throw new ArgumentException("Use --reflection-discovery strict or retained.")
                    };
                    break;
                case "--preinitstatics":
                    result.PreinitializeStatics = true;
                    break;
                case "--stack-trace-line-numbers":
                    result.StackTraceLineNumbers = true;
                    break;
                case "--reflection-members":
                    result.ReflectionMembers = Next() switch
                    {
                        "default" => Dn2Cpp.ReflectionMemberPolicy.Default,
                        "roots" => Dn2Cpp.ReflectionMemberPolicy.Roots,
                        "usage" => Dn2Cpp.ReflectionMemberPolicy.Usage,
                        _ => throw new ArgumentException("Use --reflection-members default, roots or usage.")
                    };
                    break;
                case "--reflection-trim-level":
                    result.ReflectionPolicy = Next() switch
                    {
                        "aggressive" => Dn2Cpp.ReflectionTrimLevel.Aggressive,
                        "conservative" => Dn2Cpp.ReflectionTrimLevel.Conservative,
                        "none" => Dn2Cpp.ReflectionTrimLevel.None,
                        _ => throw new ArgumentException("Use --reflection-trim-level aggressive, conservative or none.")
                    };
                    break;
                case "--report" when result.Report is null: result.Report = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Next())); break;
                case "--output" or "-o" or "--windows-project" or "--android-project" or "--xcode-project" when result.Output is null:
                    result.Archive = flag == "--windows-project";
                    android = flag == "--android-project";
                    apple.Xcode = flag == "--xcode-project";
                    result.Output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Next()));
                    break;
                case "--apple-sdk" when apple.Sdk == null: apple.Sdk = Next(); break;
                case "--apple-output" when apple.Product == null: apple.Product = Next(); break;
                case "--apple-entry" when apple.Entry == null: apple.Entry = Next(); break;
                case "--apple-sdk-project" when appleProject == null: appleProject = Path.GetFullPath(Next()); break;
                case "--apple-configuration" when appleConfiguration == null: appleConfiguration = Next(); break;
                case "--apple-tfm" when appleTfm == null: appleTfm = Next(); break;
                case "--apple-framework": apple.Frameworks.Add(Next()); break;
                case "--apple-native": apple.NativeFiles.Add(Path.GetFullPath(Next())); break;
                case "--apple-plist" when apple.InfoPlist == null: apple.InfoPlist = Path.GetFullPath(Next()); break;
                case "--apple-entitlements" when apple.Entitlements == null: apple.Entitlements = Path.GetFullPath(Next()); break;
                case "--apple-team" when apple.Team == null: apple.Team = Next(); break;
                case "--apple-sign" when apple.Signing == null: apple.Signing = Next(); break;
                case "--apple-provision" when apple.Provisioning == null: apple.Provisioning = Next(); break;
                case "--compile-sdk" when compile == null: compile = Next(); break;
                case "--target-sdk" when target == null: target = Next(); break;
                case "--application-id" when id == null: id = Next(); break;
                case "--ndk-version" when ndk == null: ndk = Next(); break;
                case "--platform" when platform is null: platform = Next(); break;
                case "--linux-libc" when linuxLibc is null: linuxLibc = Next(); break;
                case "--custom-native-main" when result.CustomNativeMain == null:
                    result.CustomNativeMain = Next().ToLowerInvariant();
                    if (result.CustomNativeMain is not ("executable" or "shared"))
                        throw new ArgumentException("--custom-native-main expects executable or shared.");
                    break;
                case "--windows-library" when !result.WindowsLibrary: result.WindowsLibrary = true; break;
                case "--windows-model" when model == null: model = Next(); break;
                case "--windows-sdk" when windowsSdk == null: windowsSdk = Next(); break;
                case "--windows-toolset" when toolset == null: toolset = Next(); break;
                case "--windows-family" when family == null: family = Next(); break;
                case "--windows-package" when package == null: package = Next(); break;
                case "--windows-publisher" when publisher == null: publisher = Next(); break;
                case "--windows-version" when version == null: version = Next(); break;
                case "--windows-product-id" when productId == null: productId = Next(); break;
                case "--windows-socket-provider" when result.WindowsSocketProvider == null:
                    result.WindowsSocketProvider = Next().ToLowerInvariant();
                    break;
                case "--windows-internet-client" when !internetClient: internetClient = true; break;
                case "--uwp-configuration" when configuration == null: configuration = Next(); break;
                case "--uwp-msbuild" when msbuild == null: msbuild = Next(); break;
                case "--uwp-manifest" when manifest == null: manifest = Next(); break;
                case "--uwp-assets" when assets == null: assets = Next(); break;
                case "--uwp-resources" when resources == null: resources = Next(); break;
                case "--winmd" when winmd == null: winmd = Path.GetFullPath(Next()); break;
                case "--target" or "--arch" when architecture == null: architecture = Next(); break;
                case "--abi" when abi == null: abi = Next(); break;
                case "--android-sdk" when sdkPath == null: sdkPath = Path.GetFullPath(Next()); break;
                case "--android-activity" when activity == null: activity = Path.GetFullPath(Next()); break;
                case "--android-library" when result.AndroidLibrary == null: result.AndroidLibrary = Next(); break;
                case "--android-window" when !result.AndroidWindow: result.AndroidWindow = true; break;
                case "--android-permission":
                    string permission = Next();
                    AndroidWindowHost.ValidatePermission(permission);
                    if (result.AndroidPermissions.Contains(permission))
                        throw new ArgumentException($"Duplicate --android-permission '{permission}'.");
                    result.AndroidPermissions.Add(permission);
                    break;
                case "--min-os" when minimum == null: minimum = Next(); break;
                case "--runtime-pack" or "--external-runtime-pack":
                    if (result.RuntimePack != null)
                        throw new ArgumentException("Select exactly one --runtime-pack or --external-runtime-pack.");
                    result.ExternalRuntimePack = flag == "--external-runtime-pack";
                    result.RuntimePack = Path.GetFullPath(Next());
                    break;
                case "--cpp-standard":
                    if (Next() != "11") throw new ArgumentException("Only C++11 is supported.");
                    break;
                case "--jobs":
                    if (!int.TryParse(Next(), out int n) || n < 1) throw new ArgumentException("Use a positive job count.");
                    result.Jobs = n;
                    break;
                case "--cpp-unit-kib":
                    if (!int.TryParse(Next(), out int size) || size <= 0 || size > int.MaxValue / 1024)
                        throw new ArgumentException("Use a positive C++ unit size representable in bytes.");
                    result.CppUnitKiB = size;
                    break;
                case "--reflection-root": result.ReflectionRoots.Add(Next()); break;
                case "--generateunmanagedentrypoints":
                    string assembly = Next();
                    if (string.IsNullOrWhiteSpace(assembly) || assembly != assembly.Trim()
                        || assembly.IndexOfAny(['/', '\\', ':', '\0', ',']) >= 0)
                        throw new ArgumentException("--generateunmanagedentrypoints expects a simple assembly name.");
                    if (!result.UnmanagedEntryPointAssemblies.Contains(assembly, StringComparer.OrdinalIgnoreCase))
                        result.UnmanagedEntryPointAssemblies.Add(assembly);
                    break;
                case "--order" when result.MethodOrder == null:
                    result.MethodOrder = new MethodOrderFile(Path.GetFullPath(Next()));
                    break;
                case "--descriptor":
                    result.TrimmerRootDescriptors.Add(new TrimmingDescriptorFile(Next()));
                    break;
                case "--substitution":
                    result.Substitutions.Add(new SubstitutionFile(Path.GetFullPath(Next())));
                    break;
                case "--rdxml":
                    directivePaths.Add(Path.GetFullPath(Next()));
                    result.RuntimeDirectives.Add(new RuntimeDirectiveFile(directivePaths[^1]));
                    break;
                case "--direct-pinvoke":
                    string selector = Next();
                    if (selector.Contains('\0') || selector.StartsWith('!') || selector.EndsWith('!')
                        || selector.Count(c => c == '!') > 1)
                        throw new ArgumentException("Use --direct-pinvoke module or module!entrypoint.");
                    if (result.DirectPInvokes.Contains(selector))
                        throw new ArgumentException($"Duplicate --direct-pinvoke '{selector}'.");
                    result.DirectPInvokes.Add(selector);
                    break;
                case "--reference" or "-r": result.References.Add(Path.GetFullPath(Next())); break;
                case "--content": result.Content.Add(Path.GetFullPath(Next())); break;
                case "--android-argument":
                    // Empty and whitespace-only arguments are meaningful to Main.
                    if (++i >= args.Length || args[i].Contains('\0'))
                        throw new ArgumentException("Expected a program argument without NUL.");
                    result.AndroidArguments.Add(args[i]);
                    break;
                default:
                    if (result.Input.Length != 0 || flag.StartsWith('-'))
                        throw new ArgumentException($"Unexpected argument '{flag}'. See --help.");
                    result.Input = Path.GetFullPath(flag);
                    break;
            }
        }
        if ((model ?? windowsSdk ?? toolset ?? family ?? package ?? publisher ?? version ?? productId ?? winmd) != null)
        {
            if (android || platform is not (null or "windows"))
                throw new ArgumentException("Windows deployment options require --platform windows.");
            platform = "windows";
        }
        if (sdkPath != null)
        {
            if (result.Input.Length != 0 || !(android || result.Check) || platform is not (null or "android")
                || activity != null || result.AndroidLibrary != null || result.AndroidWindow ||
                result.AndroidPermissions.Count != 0 || result.References.Count != 0 || result.Content.Count != 0 ||
                result.AndroidArguments.Count != 0 || id != null || compile != null || target != null || ndk != null)
                throw new ArgumentException("--android-sdk supplies the application, dependencies, build settings and host for --android-project or --check.");
            var sdk = AndroidSdkInput.Read(sdkPath, result.Check);
            string min = sdk.MinSdk.ToString(CultureInfo.InvariantCulture);
            if ((abi != null && abi != sdk.Abi) || (minimum != null && minimum != min))
                throw new ArgumentException($"The SDK capture requires {sdk.Abi} with --min-os {min}.");
            platform = "android";
            abi = sdk.Abi;
            minimum = min;
            if (android)
            {
                compile = sdk.CompileSdk.ToString(CultureInfo.InvariantCulture);
                target = sdk.TargetSdk.ToString(CultureInfo.InvariantCulture);
                id = sdk.Package;
            }
            result.Input = sdk.Input;
            result.References.AddRange(sdk.References);
            result.AndroidLibrary = sdk.Module;
            result.Sdk = sdk;
            foreach (var (key, value) in sdk.Features)
            {
                if (key == "System.Globalization.Invariant") { CheckSetting(ref invariant, value, key); continue; }
                if (key == "System.Globalization.PredefinedCulturesOnly") { CheckSetting(ref predefined, value, key); continue; }
                result.AddSdkFeature(key, value);
            }
            static void CheckSetting(ref bool? setting, bool value, string name)
            {
                if (setting.HasValue && setting != value)
                    throw new ArgumentException($"{name} conflicts with the SDK capture.");
                setting = value;
            }
        }
        else if (result.AndroidLibrary is { } library)
        {
            if (!char.IsAsciiLetter(library[0]) || library.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
                throw new ArgumentException("--android-library expects a name starting with a letter, followed by letters, digits or underscores.");
            if (platform is not (null or "android") || result.Archive || activity != null ||
                result.AndroidWindow || result.AndroidPermissions.Count != 0 || id != null || target != null ||
                result.AndroidArguments.Count != 0 || result.Content.Count != 0)
                throw new ArgumentException("--android-library requires an Android target without an application host, arguments, assets, permissions, --application-id or --target-sdk.");
            platform = "android";
        }
        if (result.AndroidWindow)
        {
            if (activity != null || !(android || result.Check) || platform is not (null or "android"))
                throw new ArgumentException("--android-window requires a Main executable and an Android project or --check.");
            platform = "android";
        }
        else if (result.AndroidPermissions.Count != 0)
            throw new ArgumentException("--android-permission requires --android-window.");
        if (activity != null)
        {
            if (result.Input.Length != 0 || !(android || result.Check) || platform is not (null or "android"))
                throw new ArgumentException("--android-activity supplies the input for --android-project or --check.");
            if (result.AndroidArguments.Count != 0 || result.References.Count != 0)
                throw new ArgumentException("An Activity uses the SDK's references and has no Main arguments.");
            if (result.Content.Count != 0)
                throw new ArgumentException("Activity exports use SDK resources. --content requires the console host.");
            var sdk = AndroidActivityInput.Read(activity);
            result.Activity = sdk;
            result.Input = sdk.AssemblyPath;
            platform = "android";
            abi ??= sdk.Abi;
            minimum ??= sdk.MinSdk.ToString(CultureInfo.InvariantCulture);
            if (android)
            {
                target ??= sdk.TargetSdk.ToString(CultureInfo.InvariantCulture);
                compile ??= target;
                id ??= sdk.PackageName;
            }
            result.References.AddRange(sdk.FrameworkPaths);
        }
        if (appleProject != null)
        {
            if (result.Input.Length != 0 || AppleTarget.SystemFor(platform) == null
                || !Path.GetExtension(appleProject).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("--apple-sdk-project requires a trusted .csproj and an explicit Apple platform, without another input.");
            if (AppleTarget.SystemFor(platform) is TargetSystem.VisionOS or TargetSystem.WatchOS)
                throw new ArgumentException("visionOS and watchOS use a portable net11.0 assembly and native host, without --apple-sdk-project.");
            result.Input = appleProject;
            result.AppleProject = new AppleSdkProject(appleProject, appleConfiguration ?? "Release", appleTfm, invariant, predefined, id);
            result.ExplicitMinimum = minimum != null;
            result.AppleGlobalization = (invariant, predefined);
        }
        else if ((appleConfiguration ?? appleTfm) != null)
            throw new ArgumentException("--apple-configuration and --apple-tfm require --apple-sdk-project.");
        if (!File.Exists(result.Input)) throw new FileNotFoundException($"Missing input '{result.Input}'.");
        if (result.AppleProject == null && string.Equals(Path.GetExtension(result.Input), ".csproj", StringComparison.OrdinalIgnoreCase))
        {
            if (!OperatingSystem.IsWindows() || model?.ToLowerInvariant() is not ("uwp" or "uap"))
                throw new ArgumentException("Building a trusted .csproj requires Windows and explicit --windows-model uwp.");
            result.Uwp = new UwpProject(result.Input, configuration ?? "Release", msbuild, manifest, assets, resources,
                windowsSdk, minimum, family, package, publisher, version, productId, winmd, invariant, predefined, directivePaths);
        }
        else if ((configuration ?? msbuild ?? manifest ?? assets ?? resources) != null)
            throw new ArgumentException("--uwp-* options require a .csproj input and --windows-model uwp.");
        string host = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux"
            : OperatingSystem.IsMacOS() ? "macos" : throw new PlatformNotSupportedException("Use a Windows, Linux or macOS .NET 11 host.");
        bool isApple = !android && AppleTarget.SystemFor(platform ?? host) != null;
        if (!isApple && (apple.Specified || result.AppleProject != null))
            throw new ArgumentException("Apple options require an Apple --platform.");
        result.LegacyAndroid = ndk == AndroidProject.LegacyRevision;
        if (result.LegacyAndroid && (result.Sdk != null || result.Activity != null || result.AndroidWindow))
            throw new NotSupportedException("Android NDK r16b currently supports the console and external library hosts.");
        result.RuntimePack ??= WindAOT.RuntimePack.Installed;
        if (android)
        {
            if (linuxLibc != null) throw new ArgumentException("--linux-libc requires a Linux target.");
            if (platform is not (null or "android"))
                throw new ArgumentException("--android-project requires an Android target.");
            // A library does not impose a targetSdk on its consuming application.
            result.Android = new AndroidProject(architecture, abi, minimum, compile,
                result.AndroidLibrary == null || result.Sdk != null ? target : compile, id, ndk, result.RuntimePack);
            result.Profile = result.Android.Profiles[0];
        }
        else
        {
            if (result.AndroidArguments.Count != 0)
                throw new ArgumentException("--android-argument requires --android-project.");
            if (compile != null || target != null || id != null && !isApple || (ndk != null && !result.LegacyAndroid))
                throw new ArgumentException("--compile-sdk, --target-sdk, --application-id and modern --ndk-version require --android-project.");
            string os = platform ?? host;
            // A single concrete framework cannot be reused by arbitrary CMake toolchains.
            if (!isApple && os != "android" && architecture is null or "auto") architecture = "x64";
            if (isApple && architecture is null or "auto" && OperatingSystem.IsMacOS() &&
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64 &&
                AppleTarget.SystemFor(os) != TargetSystem.VisionOS &&
                (os is "macos" or "osx" or "maccatalyst" || os.EndsWith("simulator", StringComparison.Ordinal) || abi == "simulator") && abi?.Contains('-') != true)
                architecture = "x64";
            if (windowsSdk == null && model?.ToLowerInvariant() is "uwp" or "uap")
                windowsSdk = WindowsPackage.InstalledSdk(architecture!);
            result.Profile = TargetProfile.Resolve(os, architecture, abi, minimum, model, windowsSdk, toolset, family,
                linuxLibc: linuxLibc, appleSdk: apple.Sdk);
            if (result.Profile.IsApple)
            {
                apple.Identifier = id;
                apple.Resolve(result.Profile, result.AppleProject != null);
                result.Apple = apple;
            }
            AndroidProject.ValidateToolchain(result.Profile, result.LegacyAndroid);
        }
        if (result.WindowsSocketProvider != null)
        {
            if (result.WindowsSocketProvider is not ("winsock" or "streamsocket"))
                throw new ArgumentException("--windows-socket-provider requires winsock or streamsocket.");
            if (result.Profile.Windows?.Model is not ("phone80" or "phone81"))
                throw new ArgumentException("--windows-socket-provider requires --windows-model phone80 or phone81.");
        }
        if (internetClient && result.Uwp != null)
            throw new ArgumentException("Set internetClient in the UWP project's package manifest instead of using --windows-internet-client.");
        if (internetClient && result.Profile.Windows is not { Packaged: true })
            throw new ArgumentException("--windows-internet-client requires a packaged Windows target.");
        if (result.PortableHttp && result.Profile.Windows is { Packaged: false, Minimum: "5.1" or "5.2" })
            throw new ArgumentException("--portable-http requires Windows Vista or later. For XP omit this option to use the default desktop HTTP transport.");
        if (result.Profile.Windows is { Packaged: true } deployment)
        {
            if (result.Uwp == null)
                result.WindowsApp = new WindowsPackage(deployment, result.Input, package, publisher, version, productId,
                    winmd, internetClient: internetClient);
            // Desktop ConsolePal probes GetStdHandle, which is not supplied by
            // packaged activation. Use the UTF-8 PAL and the host-owned streams.
            result.CompactConsole = true;
            result.TlsProvider ??= "disabled";
        }
        else if ((package ?? publisher ?? version ?? productId ?? winmd) != null)
            throw new ArgumentException("Package identity options and --winmd require a packaged --windows-model.");
        if (result.AndroidWindow)
        {
            if (result.Profile.AndroidApi < 24)
                throw new ArgumentException("--android-window requires --min-os 24 or later.");
            if (result.Android is { CompileSdk: < 30 })
                throw new ArgumentException("--android-window requires --compile-sdk 30 or later.");
        }
        if (result.Activity is { } app)
        {
            foreach (var profile in result.Android?.Profiles ?? [result.Profile])
            {
                if (app.Abi != null && app.Abi != profile.Abi)
                    throw new ArgumentException($"The SDK assembly targets {app.Abi}, not {profile.Abi}. Capture the matching ABI.");
                if (profile.AndroidApi < app.MinSdk)
                    throw new ArgumentException($"The SDK Activity requires Android API {app.MinSdk} or newer.");
            }
            if (target != null && int.Parse(target, CultureInfo.InvariantCulture) < app.TargetSdk)
                throw new ArgumentException($"The SDK Activity targets API {app.TargetSdk}. Do not lower targetSdk.");
        }
        if (result.Archive && result.Profile.System != TargetSystem.Windows)
            throw new ArgumentException("--windows-project requires a Windows target.");
        if (result.MethodOrder != null && result.Profile.System != TargetSystem.Windows &&
            (!isApple || result.Apple?.Product == "static"))
            throw new ArgumentException("--order requires a Windows target or a linked Apple image.");
        if (result.UnmanagedEntryPointAssemblies.Count != 0 && !isApple &&
            (result.Profile.System != TargetSystem.Windows || result.WindowsApp != null || result.Uwp != null))
            throw new ArgumentException("--generateunmanagedentrypoints requires an Apple or Windows desktop target.");
        if (result.WindowsLibrary && result.CustomNativeMain != null)
            throw new ArgumentException("--windows-library and --custom-native-main select different entry point contracts.");
        if ((result.WindowsLibrary || result.CustomNativeMain != null) && (result.Profile.System != TargetSystem.Windows ||
            result.Profile.Cpu != TargetCpu.X64 || result.WindowsApp != null || result.Uwp != null))
            throw new ArgumentException((result.WindowsLibrary ? "--windows-library" : "--custom-native-main") +
                " requires a Windows x64 desktop target.");
        if (result.CompactConsole && result.Platform != "windows")
            throw new ArgumentException("--compact-console is only applicable to Windows.");
        if (result.Check && (result.Content.Count > 0 || result.Output != null))
            throw new ArgumentException("For --check use --report instead of a project output or --content.");
        if (!result.Check && result.Report != null)
            throw new ArgumentException("--report requires --check.");
        if (result.Check && result.Closure && result.Report == null)
            throw new ArgumentException("--check --closure requires --report.");
        if (!result.Check && result.Output == null)
            result.Output = Path.GetFullPath(Path.Combine("generated", Path.GetFileNameWithoutExtension(result.Input)));
        if (result.Sdk is { } capture)
            foreach (var (name, value) in capture.RuntimeProperties)
                result.RuntimeProperties.Add(name, value);
        if (result.Uwp == null && result.AppleProject == null) result.ReadRuntimeSettings(invariant, predefined);
        if (result.LegacyAndroid && !result.InvariantGlobalization)
            throw new NotSupportedException("Android NDK r16b has no target-matched globalization PAL. " +
                "Use InvariantGlobalization=true or --invariant-globalization true.");
        if (!result.InvariantGlobalization && (result.Android?.UsesPrivatePacks ?? result.Profile.UsesPrivateAndroidPack))
            throw new NotSupportedException("Experimental Android riscv64 has no target-matched globalization PAL. " +
                "Use InvariantGlobalization=true or --invariant-globalization true.");
        _ = result.Chain;
        return result;
    }

    // Bind after MSBuild has selected the target framework and expanded the
    // package manifest, before resolving any managed or native runtime asset.
    internal void BindUwp(UwpInput source)
    {
        var request = Uwp!;
        string sdk = request.Sdk ?? Profile.Windows!.Sdk ?? source.Sdk;
        string minimum = request.Minimum is null or "10.0" ? source.Minimum : request.Minimum;
        if (Version.Parse(sdk) < Version.Parse(source.Sdk) || Version.Parse(minimum) < Version.Parse(source.Minimum))
            throw new ArgumentException($"The project requires SDK {source.Sdk} and minimum {source.Minimum} or newer.");
        Profile = TargetProfile.Resolve("windows", Target, null, minimum, "uwp", sdk, Profile.Windows!.Toolset,
            request.Family ?? source.Family);
        Input = source.Main;
        References.AddRange(source.References);
        foreach (var (name, value) in source.RuntimeProperties)
            RuntimeProperties.Add(name, value);
        AddRuntimeDirectives(source.RuntimeDirectivePaths);
        WindowsApp = new WindowsPackage(Profile.Windows!, Input, request.Package ?? source.Name,
            request.Publisher ?? source.Publisher, request.Version ?? source.Version,
            request.ProductId ?? (request.Package == null && Profile.Windows!.DeviceFamily != "Windows.Desktop"
                ? source.ProductId : null), request.Winmd, source);
        ReadRuntimeSettings(request.Invariant, request.Predefined);
    }

    private void AddRuntimeDirectives(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var directive = new RuntimeDirectiveFile(path);
            if (RuntimeDirectives.All(d => d.Sha256 != directive.Sha256))
                RuntimeDirectives.Add(directive);
        }
    }

    private void AddSdkFeature(string key, bool value)
    {
        FeatureGuardMetadata.ValidateSwitch(key, value);
        if (!FeatureSwitches.TryAdd(key, value) && FeatureSwitches[key] != value)
            throw new ArgumentException($"--feature {key} conflicts with the SDK capture.");
    }

    internal void BindAppleSdk(AppleSdkInput source)
    {
        if (AppleProject == null || Apple == null || Profile.Apple == null)
            throw new InvalidOperationException("Missing Apple SDK project.");
        string minimum = Profile.MinOS!;
        if (AppleTarget.VersionNumber(minimum, "--min-os") < AppleTarget.VersionNumber(source.Minimum, "project minimum"))
        {
            if (ExplicitMinimum)
                throw new ArgumentException($"The Apple SDK project requires at least --min-os {source.Minimum}.");
            minimum = source.Minimum;
        }
        // Generated registrar sources and compiled assets belong to the
        // workload's selected SDK, even if it came from a project default.
        Apple.Sdk = source.SdkVersion;
        Profile = TargetProfile.Resolve(Platform, Target, Profile.Abi, minimum, appleSdk: Apple.Sdk);
        AppleSdk = source;
        Input = source.Main;
        References.AddRange(source.References);
        AddRuntimeDirectives(source.RuntimeDirectivePaths);
        foreach (var descriptor in source.Descriptors)
            if (TrimmerRootDescriptors.All(d => d.Sha256 != descriptor.Sha256))
                TrimmerRootDescriptors.Add(descriptor);
        Apple.Identifier ??= source.BundleIdentifier;
        Apple.InfoPlist = source.InfoPlist;
        Apple.Entitlements ??= source.Entitlements;
        if (source.HasSigningSettings && Apple.Signing is "off" or "-")
            Console.Error.WriteLine("warning: SDK signing credentials are not imported. Select --apple-team or --apple-sign and --apple-provision to sign the exported target.");
        if (Apple.Signing == "off" && Apple.Entitlements != null && !Profile.Apple!.Simulator)
            Console.Error.WriteLine("warning: preserving apple/Entitlements.plist for a later signing step. This export is unsigned.");
        Apple.Frameworks.AddRange(source.Frameworks);
        foreach (var pair in source.RuntimeProperties)
            RuntimeProperties.Add(pair.Key, pair.Value);
        // The workload evaluates globalization with the requested command-line
        // overrides. Use the ordinary runtimeconfig reader for those options.
        foreach (var (key, value) in source.Features)
            if (key is not ("System.Globalization.Invariant" or "System.Globalization.PredefinedCulturesOnly"))
                AddSdkFeature(key, value);
        ReadRuntimeSettings(AppleGlobalization.Invariant, AppleGlobalization.Predefined);
        if (source.Features.TryGetValue("System.Globalization.Invariant", out bool invariant)
                && invariant != InvariantGlobalization ||
            source.Features.TryGetValue("System.Globalization.PredefinedCulturesOnly", out bool predefined)
                && predefined != PredefinedCulturesOnly)
            throw new ArgumentException("The requested globalization options conflict with the Apple SDK capture.");
    }

    private void ReadRuntimeSettings(bool? invariant, bool? predefined)
    {
        Globalization = GlobalizationSettings.Resolve(Input, invariant, predefined, out var requested, RuntimeProperties);
        if (WindowsApp != null)
        {
            if (Globalization.InvariantText == null)
                Globalization = Globalization with { InvariantText = "true", InvariantSource = "windows-app" };
            if (!InvariantGlobalization)
                throw new NotSupportedException("Packaged Windows applications currently require --invariant-globalization true.");
        }
        if (Profile.IsApple && Profile.System != TargetSystem.MacOS && !InvariantGlobalization)
        {
            const string hybrid = "System.Globalization.Hybrid";
            if (FeatureSwitches.TryGetValue(hybrid, out bool enabled) && !enabled)
                throw new ArgumentException($"{Profile.Platform} requires hybrid globalization or --invariant-globalization true.");
            FeatureSwitches[hybrid] = true;
        }
        _ = StackTraceSupport;
        _ = UseSystemResourceKeys;
        _ = StartupHookSupport;
        RequestedFramework = requested;
    }
}
