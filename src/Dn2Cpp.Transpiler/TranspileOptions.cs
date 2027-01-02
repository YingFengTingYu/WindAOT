namespace Dn2Cpp;

/// <summary>The transpile argument bundle: every lever the CLIs pass down through
/// <see cref="TranspileDriver"/> into <see cref="Compilation.Create"/>, with each
/// default declared exactly once — here, so no caller can declare a divergent one.
/// Public because the Godot-free console CLI builds one; the members whose types are
/// internal (<see cref="Backend"/>, <see cref="ExternalGenericResolver"/>) are
/// internal, and their defaults are what that caller wants.</summary>
public sealed record TranspileOptions
{
    /// <summary>Collect per-identity dependency diagnostics alongside generated sources or measurements.</summary>
    public bool TraceClosure { get; init; }
    internal ClosureReport? ClosureReport { get; init; }

    /// <summary>Keep reachable attributed implementations out of line and emit
    /// their DeClang target manifest.</summary>
    public bool Obfuscate { get; init; }

    /// <summary>The input assembly — module 0 of the load set.</summary>
    public string Input { get; init; } = "";

    /// <summary>Reference assemblies (<c>-r</c>), loaded after the input.</summary>
    public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();

    /// <summary>Output directory for the generated C++ (and the <c>--measure</c>
    /// report).</summary>
    public string OutDir { get; init; } = ".";

    /// <summary>Strip unreachable managed code before constructing the transpiler
    /// model. <c>--no-ildiet</c> selects the original DLLs.</summary>
    public bool UseILDiet { get; init; } = true;

    /// <summary>Target operating system for evaluating CoreLib platform checks.
    /// Omit it when the same generated sources target more than one OS.</summary>
    public string? TargetOS { get; init; }
    public string? TargetLibc { get; init; }

    /// <summary>Validated target implementation files keyed by simple assembly name.
    /// When supplied this is the only automatic framework search space. A pack can
    /// put System.Private.CoreLib in a different directory from System.Runtime.</summary>
    public IReadOnlyDictionary<string, string>? TargetFrameworkPaths { get => VerifiedFramework?.Paths ?? field; init; }
    public TargetFrameworkSelection? VerifiedFramework { get; init; }

    /// <summary>Entry assembly for .NET 11 interop type map attributes.
    /// Other reference assemblies supply maps only through explicit target edges.</summary>
    public string? TypeMapEntryAssembly { get; init; }

    internal bool UseEntryPointTypeMaps => TypeMapEntryAssembly is null && !HotupdateBase
        && TargetOS?.ToLowerInvariant() is "win" or "windows"
        && WindowsAppModel is null && Backend is null or ConsoleBackend;

    /// <summary>Additional assemblies with native exports. In an explicit export
    /// contract, only named UnmanagedCallersOnly methods in these assemblies and
    /// the primary input are roots. Unnamed callbacks are discovered by ldftn.</summary>
    public IReadOnlyList<string> UnmanagedEntryPointAssemblies { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> RootAssemblies { get; init; } = Array.Empty<string>();

    /// <summary>Enable the cross-heap GC bridge for a host that registers JavaMarshal.</summary>
    public bool JavaMarshalEnabled { get; init; }

    /// <summary>Host runtime properties for the original BCL's AppContext data store.</summary>
    public IReadOnlyDictionary<string, string>? RuntimeProperties { get; init; }

    /// <summary>Use System.Net.Http's own connection pool, stream callbacks,
    /// proxy and TLS settings on targets that supply its native dependencies.</summary>
    public bool UseFrameworkHttp { get; init; }

    /// <summary>Explicit constants for FeatureSwitchDefinition getters. These do not set AppContext data.</summary>
    public IReadOnlyDictionary<string, bool> FeatureSwitches { get; init; } = new Dictionary<string, bool>();

    /// <summary>Build the target application without culture-specific data or native collation.</summary>
    public bool? InvariantGlobalization
    {
        get => InvariantProperty is { } text ? bool.Parse(text) : null;
        init => InvariantProperty = BooleanText(value);
    }

    /// <summary>Follow the target's invariant setting when no explicit value is supplied.</summary>
    public bool? PredefinedCulturesOnly
    {
        get => PredefinedProperty is { } text ? bool.Parse(text) : null;
        init => PredefinedProperty = BooleanText(value);
    }

    // Store each flag once. Updating an option via a record copy must also
    // replace its AppContext representation, including a reset to null.
    internal string? InvariantProperty { get; private init; }
    internal string? PredefinedProperty { get; private init; }
    private static string? BooleanText(bool? flag) => flag switch { true => "true", false => "false", null => null };

    /// <summary>Read both target properties without losing the original AppContext strings.
    /// A null argument leaves that property absent.</summary>
    public TranspileOptions WithGlobalizationProperties(string? invariant, string? predefined)
    {
        static string? Checked(string? text, string parameter) =>
            text is null || bool.TryParse(text, out _) ? text : throw new ArgumentException("Expected true or false.", parameter);
        return this with
        {
            InvariantProperty = Checked(invariant, nameof(invariant)),
            PredefinedProperty = Checked(predefined, nameof(predefined))
        };
    }

    internal bool IsInvariant => InvariantGlobalization == true;
    internal bool RestrictCultures => PredefinedCulturesOnly ?? IsInvariant;

    /// <summary>High and Medium use member-level reachability. Low also retains declared
    /// primary input types and the members of statically used non-framework types.</summary>
    public StrippingLevel StrippingLevel { get; init; } = StrippingLevel.High;

    /// <summary>Directory for stripped DLLs; null selects <c>OutDir/ildiet</c>.</summary>
    public string? ILDietOutput { get; init; }

    /// <summary>Loaded assembly names to copy unchanged through ILDiet without adding executable roots.</summary>
    public IReadOnlyList<string> ILDietSkipAssemblies { get; init; } = Array.Empty<string>();

    /// <summary>Optional original-to-output token map outside the managed output directory.</summary>
    public string? ILDietTokenMap { get; init; }

    /// <summary>Optional positive graph work budget. Exhaustion preserves all assemblies.</summary>
    public long? ILDietWorkBudget { get; init; }

    /// <summary>Show the managed output directory in the trimmer log.</summary>
    public bool ShowILDietOutputPath { get; init; } = true;

    /// <summary>Additional legacy options interpreted by the same parser as the standalone CLI.
    /// Ignored when ILDiet is disabled. Request and result paths are reserved.</summary>
    public IReadOnlyList<string> ILDietArguments { get; init; } = Array.Empty<string>();

    /// <summary>Explicit linker descriptor files, in addition to project discovery.</summary>
    public IReadOnlyList<string> LinkXmlFiles { get; init; } = Array.Empty<string>();

    /// <summary>External ILLink descriptors using the same selectors as ILLink.Descriptors.xml.</summary>
    public IReadOnlyList<TrimmingDescriptorFile> TrimmerRootDescriptors { get; init; } = [];

    /// <summary>Explicit runtime directives, including closed generic reflection roots.</summary>
    public IReadOnlyList<RuntimeDirectiveFile> RuntimeDirectives { get; init; } = Array.Empty<RuntimeDirectiveFile>();

    /// <summary>Application ILLink substitutions, applied in command-line order after embedded XML.</summary>
    public IReadOnlyList<SubstitutionFile> Substitutions { get; init; } = Array.Empty<SubstitutionFile>();

    /// <summary>Optional explicit method layout for Windows COFF output.</summary>
    public MethodOrderFile? MethodOrder { get; init; }

    /// <summary>A closed load set must never resolve references beside its rewritten DLLs.</summary>
    internal AssemblyLoadSet? ResolvedLoadSet { get; init; }

    /// <summary>Original directory of System.Object's assembly, for reading resource-only
    /// sibling assemblies after ILDiet has rewritten the loaded module paths.</summary>
    internal string? BclResourceDirectory { get; init; }

    /// <summary>ILDiet validated cut selectors against the original metadata.</summary>
    internal bool CutMethodsValidated { get; init; }

    /// <summary>Verified companion publication state, used for contract diagnostics.</summary>
    internal bool ILDietRegistriesRewritten { get; init; }
    internal IReadOnlyList<ILDietAssemblyMode> ILDietAssemblyModes { get; init; } = Array.Empty<ILDietAssemblyMode>();
    internal string ILDietFallback { get; init; } = "none";

    /// <summary>Self-hosting feasibility harness (<c>--measure</c>): collect and
    /// report observed per-body failures instead of emitting C++. Failed scans can
    /// leave dependencies undiscovered; this mode does not establish full coverage.</summary>
    public bool Measure { get; init; }

    /// <summary>Maximum number of method bodies compiled concurrently
    /// (<c>--jobs</c>). Zero selects <see cref="Environment.ProcessorCount"/>;
    /// a positive value sets an explicit limit. Negative values are rejected by
    /// <see cref="TranspileDriver"/>.</summary>
    public int MaxDegreeOfParallelism { get; init; }

    /// <summary>Opt-in (<c>--verbose</c>): expand the driver's end-of-run reports that
    /// print a count by default into their per-item detail. A flag rather than an env
    /// knob — those reports answer "what did this build quietly decline to do", and an
    /// answer you have to already know to ask for is no answer; a flag is in
    /// <c>--help</c>.</summary>
    public bool Verbose { get; init; }

    /// <summary>Opt-in (<c>--auto-ref</c>): eagerly load the transitive
    /// shared-framework reference closure before Build() so external generic
    /// instantiations resolve without an explicit <c>-r</c> per dependency.</summary>
    public bool AutoRef { get; init; }

    /// <summary>Canonical shared-generics grouping
    /// (<see cref="Compilation.SharedGenericsEnabled"/>). Default on; off
    /// (<c>--no-shared-generics</c>), every generic instantiation compiles
    /// monomorphically, byte-identical to the pre-sharing output.</summary>
    public bool SharedGenerics { get; init; } = true;

    /// <summary>Opt-in (<c>--shadow-stack</c>): plant a Dn2CppShadowFrame guard in
    /// every compiled body's prologue for exact throw traces
    /// (<see cref="Compilation.ShadowStackEnabled"/>).</summary>
    public bool ShadowStack { get; init; }

    /// <summary>Include portable PDB source locations in managed stack traces.</summary>
    public bool StackTraceLineNumbers { get; init; }

    /// <summary>Emit liveness markers needed for Emscripten's Boehm collector.
    /// The general-purpose emitter keeps them for portable exports.</summary>
    public bool EmitWebGcLiveness { get; init; } = true;

    /// <summary>Poll at managed entries and loop headers on platforms without preemptive GC suspension.</summary>
    public bool EmitCooperativeGcPolls { get; init; }

    /// <summary>Native Windows application model. Desktop exports leave this unset.</summary>
    public string? WindowsAppModel { get; init; }

    /// <summary>Select the outbound StreamSocket implementation on Windows Phone 8.x.</summary>
    public bool PhoneStreamSocket { get; init; }

    /// <summary>Use the smaller fixed UTF-8 console path on Windows. The default
    /// routes text through the managed writers and follows the console code page.
    /// Standard byte streams are independent of this choice.</summary>
    public bool CompactConsole { get; init; }

    /// <summary>Opt-in (<c>--fast-linq</c>): run System.Linq's speed-optimized
    /// variant instead of the size-optimized one
    /// (<see cref="Compilation.ConstFoldedGetter"/>).</summary>
    public bool FastLinq { get; init; }

    /// <summary>MSVC floating-point model recorded for the native build.
    /// Precise permits optimizations that can quiet signaling NaNs.</summary>
    public FloatingPointMode FloatingPointMode { get; init; } = FloatingPointMode.Strict;

    /// <summary>Hot-update base build (<c>--hotupdate-base</c>): the emitter adds
    /// the ABI-contract hash constant, the driver writes the base-abi.json sidecar
    /// (docs/BPI-FORMAT.md), and the compilation takes the hot-update posture
    /// (see <see cref="HotUpdatePosture"/>).</summary>
    public bool HotupdateBase { get; init; }

    /// <summary>Hot-update base build: the <c>--hotupdate-refs</c> roots — extra
    /// patch-bindable instantiations/methods to force-emit even when the base
    /// program never uses them (HybridCLR's AOTGenericReferences).</summary>
    public IReadOnlyList<string>? HotupdateRefs { get; init; }

    /// <summary>Assembly simple names (<c>--no-adopt-async</c>, repeatable) whose
    /// [AsyncMethodBuilder] task types are NOT adopted into the intrinsic Task
    /// family — their real IL transpiles through the general pipeline.</summary>
    public IReadOnlyList<string>? NoAdoptAsync { get; init; }

    /// <summary>Method cut specs (<c>--cut "DeclType::Method"</c>, repeatable):
    /// subtree cut at reachability, call sites neutralized to the default result
    /// (the backend bounded-set semantics as a per-run lever).</summary>
    public IReadOnlyList<string>? CutMethods { get; init; }

    /// <summary>Override the stripping level's reflection member-table policy
    /// (<c>--reflection-trim-level</c>). Low defaults to None, Medium to
    /// Conservative, and High to Aggressive. Hot-update images keep the tables
    /// for patch binding regardless of this option.</summary>
    public ReflectionTrimLevel? ReflectionTrimLevel { get; init; }

    /// <summary>Discover only retained member rows through Type lookups. The default
    /// reports incomplete metadata. This does not change the linker keep set, the
    /// rules for invoking a row or the validity of handles and signatures.</summary>
    public bool DiscoverRetainedMembers { get; init; }

    public ReflectionMemberPolicy ReflectionMembers { get; init; }

    /// <summary>Interpret supported application type initializers at compile time.</summary>
    public bool PreinitializeStatics { get; init; }

    /// <summary>Types whose reflection metadata is kept when trimming is enabled
    /// (<c>--reflection-root</c>, repeatable). A root
    /// matching no loaded type is a hard error.</summary>
    public IReadOnlyList<string>? ReflectionRoots { get; init; }

    /// <summary>Enable automatic packed metadata storage. When false,
    /// every record uses native storage regardless of per-type format selectors.</summary>
    public bool CompressMetadata { get; init; } = true;

    /// <summary>Allow packed metadata for static typeof sites. Does not change
    /// preservation, explicit formats, attributes or hot-update images.</summary>
    public bool CompactTypeof { get; init; }

    /// <summary>Exact type selectors followed by <c>=native</c> or <c>=packed</c>.
    /// Overrides automatic native metadata for static typeof sites without preserving
    /// any type or member. An optional assembly simple name precedes <c>::</c>.
    /// Disabling <see cref="CompressMetadata"/> forces native storage.</summary>
    public IReadOnlyList<string>? ReflectionMetadataFormats { get; init; }

    /// <summary>Project directories recursively searched for files named exactly
    /// <c>link.xml</c>. Direct CLI use performs no search unless a root is supplied.</summary>
    public IReadOnlyList<string> ProjectRoots { get; init; } = Array.Empty<string>();

    /// <summary>Unity linker feature names enabled for conditional
    /// <c>feature=</c> directives in <c>link.xml</c>.</summary>
    public IReadOnlyList<string> LinkFeatures { get; init; } = Array.Empty<string>();

    /// <summary>Assembly simple names (<c>--no-manifest-resources</c>, repeatable)
    /// whose embedded manifest resources are DROPPED from the image: the assembly's
    /// registry row carries the <c>resourcesDropped</c> bit instead of a resource
    /// table, so a run-time query that misses throws a catchable
    /// <c>PlatformNotSupportedException</c> naming the assembly and the remedy —
    /// never the null/empty that means "no such resource" in real .NET. A name
    /// matching no loaded assembly is a hard error: a typo silently becoming a no-op
    /// drop would keep shipping the bytes the flag was written to shed. A flag and
    /// never an environment variable — it changes the C++ a *successful* transpile
    /// emits, which the self-host fixpoint forbids the environment to do.</summary>
    public IReadOnlyList<string>? NoManifestResources { get; init; }

    /// <summary>Manifest resource names kept under <c>--no-manifest-resources</c>
    /// (<c>--manifest-resource-root</c>, repeatable) — the escape hatch, matched by
    /// exact manifest name against the dropped assemblies' embedded resources. A
    /// kept resource stays in the table and answers truthfully; everything else in
    /// the dropped assembly throws. A root matching no resource of any dropped
    /// assembly is a hard error (the <see cref="ReflectionRoots"/> doctrine: a typo
    /// silently becoming a no-op root would surface as a
    /// PlatformNotSupportedException only in the shipped game).</summary>
    public IReadOnlyList<string>? ManifestResourceRoots { get; init; }

    /// <summary>Ordinal <c>module</c> or <c>module!entrypoint</c> selectors from the
    /// repeatable <c>--direct-pinvoke</c> option. A single <c>*</c> selects every
    /// import except CoreLib's private <c>QCall</c> module, which only a selector
    /// naming it admits. Imports not selected here use the runtime loader lazily; framework
    /// PAL imports implemented by the dn2cpp runtime remain direct independently.</summary>
    public IReadOnlyList<string>? DirectPInvokes { get; init; }

    /// <summary>Method-body chunk size cap per emitted C++ translation unit
    /// (overflow spills into generated_N.cpp); a non-positive value keeps
    /// everything in one generated.cpp.</summary>
    public int SplitBytes { get; init; } = 1 << 20;

    /// <summary>Shim assembly simple names (<c>--no-default-ref</c>, repeatable) NOT
    /// injected as conditional default references even when the BCL assembly they
    /// serve is loaded — one name per occurrence, from the fixed set
    /// <see cref="Compilation.IsDefaultRefName"/> validates against (an unknown name
    /// is a hard error in <see cref="TranspileDriver.Run"/>, the one place both CLIs
    /// funnel through). Deliberately per-shim with no blanket "turn them all off"
    /// form: a blanket flag would silently decline a newly added shim in every caller
    /// that already wrote it. A flag and never an environment variable — it changes
    /// the C++ a *successful* transpile emits, which the self-host fixpoint forbids
    /// the environment to do.</summary>
    public IReadOnlyList<string>? NoDefaultRefs { get; init; }

    /// <summary>Directory holding the shim assemblies that ship with this CLI, for
    /// the conditional default-reference injection (<see cref="NoDefaultRefs"/>).
    /// <para><b>Null disables the mechanism entirely</b>, and null is the default: a
    /// caller that does not set this loads exactly the paths it passed, so its output
    /// is byte-identical to a build without the feature. <see cref="TranspileDriver.Run"/>
    /// is the only setter.</para>
    /// <para>Internal on purpose — the shims a transpile injects must be the ones
    /// shipped *with this CLI*, so a caller must not be able to point the injection at
    /// some other directory. The <c>--emit-patch</c> path builds its own
    /// <see cref="Compilation.Create"/> bundle and never sets this, so the patch
    /// converter is outside the mechanism by construction.</para></summary>
    internal string? DefaultRefDir { get; init; }

    /// <summary>The emit backend. Null — the only value the Godot-free console CLI
    /// can produce, the type being internal — means the pure-.NET
    /// <see cref="ConsoleBackend"/>; the resolution lives in
    /// <see cref="TranspileDriver.Run"/>, nowhere else.</summary>
    internal IEmitBackend? Backend { get; init; }

    /// <summary>Hot-update patch converter: resolves a closed generic instantiation
    /// of a base-image type against the base manifest during signature decoding
    /// (the converter never loads the base assembly).</summary>
    internal Func<string, TypeDesc[], TypeDesc?>? ExternalGenericResolver { get; init; }

    /// <summary>Hot-update world without a base build: the patch converter's own
    /// model sets this directly. A <see cref="HotupdateBase"/> build implies the
    /// same posture — <see cref="Compilation"/> reads the OR of the two — so the
    /// driver never has to remember to copy one flag into the other.</summary>
    internal bool HotUpdatePosture { get; init; }

    /// <summary>Diagnostic (<c>--dump-isa-surface &lt;file&gt;</c>): write the platform-ISA
    /// contract surface — every facade family and every public static instruction with its
    /// helper name — as TSV, then stop before reachability; nothing is emitted. Null
    /// (default) transpiles normally.</summary>
    public string? IsaSurfaceDump { get; init; }
}
