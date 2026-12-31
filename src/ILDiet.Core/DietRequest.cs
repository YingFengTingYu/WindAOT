using System.Globalization;

namespace Dn2Cpp;

/// <summary>The mutable inputs to one ILDiet run. Each run takes an independent snapshot.</summary>
public sealed class DietRequest
{
    // Direct CLI values used to reach the path and policy validators verbatim.
    // Preserve their diagnostics and ordering even for an explicitly empty argument.
    internal bool IsDirectCommandLine { get; init; }
    internal string? RequestFile { get; private set; }
    internal string Contract { get; private set; } = "";

    public string Input { get; set; } = "";
    public string Output { get; set; } = "ildiet-output";
    public string? TokenMap { get; set; }
    /// <summary>Return original MethodDef tokens for retained bodies to the in-process compiler.</summary>
    public bool MapMethodBodies { get; set; }
    public bool RootNamedMethods { get; set; }
    public bool ShowOutputPath { get; set; } = true;
    public bool CopyAll { get; set; }
    public StrippingLevel StrippingLevel { get; set; } = StrippingLevel.High;
    public long? WorkBudget { get; set; }
    public string? FrameworkAssets { get; set; }
    public TargetFrameworkSelection? VerifiedFramework { get; init; }
    /// <summary>Seed attribute traversal here and trim maps on demand. Overrides UseEntryPointTypeMaps.</summary>
    public string? TypeMapEntryAssembly { get; set; }
    /// <summary>Filter executable type maps without changing the export or constructor policy.</summary>
    public bool UseEntryPointTypeMaps { get; set; }
    /// <summary>
    /// Additional assemblies exporting named UnmanagedCallersOnly methods. Selecting a type map entry or any
    /// export assembly scopes exports to these names plus Input. Otherwise the legacy seed policy is unchanged.
    /// </summary>
    public List<string> UnmanagedEntryPointAssemblies { get; } = new();

    // Protocol v2 hashes the original spelling. Platform selection is case-insensitive.
    private string? _targetSpelling;
    public string? TargetOS
    {
        get;
        set
        {
            _targetSpelling = value;
            field = value?.ToLowerInvariant();
        }
    }

    public bool? InvariantGlobalization { get; set; }
    public bool? PredefinedCulturesOnly { get; set; }
    internal bool IsInvariant => InvariantGlobalization == true;
    internal bool RestrictCultures => PredefinedCulturesOnly ?? IsInvariant;
    internal bool HasGlobalizationProperties => InvariantGlobalization.HasValue || PredefinedCulturesOnly.HasValue;

    public List<string> ReflectionRoots { get; } = new();
    public List<string> References { get; } = new();
    public List<string> LinkXml { get; } = new();
    public List<TrimmingDescriptorFile> TrimmerRootDescriptors { get; } = new();
    public List<string> ProjectRoots { get; } = new();
    public List<string> Features { get; } = new();
    // Explicit boolean substitutions are separate from link.xml feature names.
    public Dictionary<string, bool> FeatureSwitches { get; } = new(StringComparer.Ordinal);
    public List<(string Assembly, string Type)> Roots { get; } = new();
    public List<string> RewriteAssemblies { get; } = new();
    public List<string> SkipAssemblies { get; } = new();
    public List<(string Assembly, string Type)> TypeRoots { get; } = new();
    public List<(string Assembly, string Type, string Method)> MethodRoots { get; } = new();
    public List<(string Assembly, string BaseType)> ConditionalMembers { get; } = new();
    public List<(string NestedType, string Method)> ConditionalNestedMethods { get; } = new();
    public List<(string Assembly, string Type)> SuppressedSeedTypes { get; } = new();
    public List<(string Assembly, string Type)> RegistrationAttributes { get; } = new();
    public List<(string Assembly, string Type, string Method)> ConstructorRegistries { get; } = new();
    public List<string> Cuts { get; } = new();

    /// <summary>Apply the additional ILDiet arguments accepted with a compiler-owned request.</summary>
    public void ApplyArguments(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        foreach (string argument in arguments)
            if (argument is "--request" or "--result")
                throw new NotSupportedException("--ildiet-arg cannot override reserved ILDiet option: " + argument);

        for (int i = 0; i < arguments.Count; i++)
        {
            if (TryApplyArgument(arguments, ref i))
                continue;
            string argument = arguments[i];
            if (!argument.StartsWith('-') || argument is "-o" or "-r" or "--link-xml" or "--project-root"
                or "--link-feature" or "--ildiet-skip-assembly" or "--stripping-level")
                throw DirectInputError(argument);
            throw new NotSupportedException("unknown argument: " + argument);
        }
    }

    internal static NotSupportedException DirectInputError(string argument) =>
        new("--request cannot be combined with direct input option '"
            + argument + "'; pass input, output and retention options to dn2cpp instead");

    // Share the left-to-right option parser with the standalone command line.
    // Budget overrides are repeatable. A token map has a single destination.
    internal bool TryApplyArgument(IReadOnlyList<string> arguments, ref int index)
    {
        string option = arguments[index];
        if (option == "--no-output-path")
        {
            ShowOutputPath = false;
            return true;
        }
        if (option is not ("--work-budget" or "--token-map"))
            return false;
        if (option == "--token-map" && TokenMap is not null)
            throw new NotSupportedException("--token-map may only be specified once");
        if (++index == arguments.Count)
            throw new NotSupportedException("missing value for " + option);
        if (option == "--work-budget")
            WorkBudget = ParseWorkBudget(arguments[index]);
        else
            TokenMap = Path.GetFullPath(arguments[index]);
        return true;
    }

    internal DietRequest Snapshot()
    {
        if (string.IsNullOrEmpty(Input))
            throw new NotSupportedException("an input assembly is required");
        if (WorkBudget is <= 0)
            throw new NotSupportedException("work budget must be a positive integer");
        var copy = new DietRequest
        {
            IsDirectCommandLine = IsDirectCommandLine,
            RequestFile = RequestFile,
            Input = Input,
            Output = IsDirectCommandLine ? Output : Required("ildiet", "output", Output),
            TokenMap = TokenMap is null ? null : Path.GetFullPath(TokenMap),
            MapMethodBodies = MapMethodBodies,
            RootNamedMethods = RootNamedMethods,
            ShowOutputPath = ShowOutputPath,
            CopyAll = CopyAll,
            StrippingLevel = StrippingLevel,
            WorkBudget = WorkBudget,
            FrameworkAssets = FrameworkAssets,
            VerifiedFramework = VerifiedFramework,
            TypeMapEntryAssembly = TypeMapEntryAssembly,
            UseEntryPointTypeMaps = UseEntryPointTypeMaps,
            TargetOS = _targetSpelling,
            InvariantGlobalization = InvariantGlobalization,
            PredefinedCulturesOnly = PredefinedCulturesOnly,
        };
        copy.ReflectionRoots.AddRange(ReflectionRoots);
        copy.References.AddRange(References);
        copy.UnmanagedEntryPointAssemblies.AddRange(UnmanagedEntryPointAssemblies);
        copy.LinkXml.AddRange(LinkXml);
        copy.TrimmerRootDescriptors.AddRange(TrimmerRootDescriptors);
        copy.ProjectRoots.AddRange(ProjectRoots);
        copy.Features.AddRange(Features);
        foreach (var (name, value) in FeatureSwitches)
            copy.FeatureSwitches.Add(name, value);
        copy.Roots.AddRange(Roots);
        copy.RewriteAssemblies.AddRange(RewriteAssemblies);
        copy.SkipAssemblies.AddRange(SkipAssemblies);
        copy.TypeRoots.AddRange(TypeRoots);
        copy.MethodRoots.AddRange(MethodRoots);
        copy.ConditionalMembers.AddRange(ConditionalMembers);
        copy.ConditionalNestedMethods.AddRange(ConditionalNestedMethods);
        copy.SuppressedSeedTypes.AddRange(SuppressedSeedTypes);
        copy.RegistrationAttributes.AddRange(RegistrationAttributes);
        copy.ConstructorRegistries.AddRange(ConstructorRegistries);
        copy.Cuts.AddRange(Cuts);
        if (!IsDirectCommandLine)
        {
            foreach (string path in copy.References) Required("reference", "path", path);
            foreach (string path in copy.LinkXml) Required("linkXml", "path", path);
            foreach (string path in copy.ProjectRoots) Required("projectRoot", "path", path);
        }
        copy.Contract = copy.GetContractDigest();
        return copy;
    }

    private void ValidateFrameworkAssets()
    {
        if (FrameworkAssets is { } assets && (!StrippingLevel.UsesTypeWideRetention() || !StableHash.IsHex(assets)))
            throw new NotSupportedException("frameworkAssets must be a Low framework membership digest");
    }

    /// <summary>Compute the v2 digest from the current policy, independently of paths and budgets.</summary>
    public string GetContractDigest()
    {
        ValidateFrameworkAssets();
        var root = new LinkNode { Name = "ildiet" };
        root.Attributes.Add("copyAll", CopyAll ? "true" : "false");
        root.Attributes.Add("strippingLevel", StrippingLevel.OptionName());
        if (RootNamedMethods) root.Attributes.Add("rootNamedMethods", "true");
        if (FrameworkAssets is { } assets) root.Attributes.Add("frameworkAssets", assets);
        if (VerifiedFramework != null) root.Attributes.Add("targetPack", VerifiedFramework.Identity);
        if (_targetSpelling is { } target) root.Attributes.Add("targetOS", target);
        if (TypeMapEntryAssembly is { } entry)
            root.Attributes.Add("typeMapEntryAssembly", Required("ildiet", "typeMapEntryAssembly", entry));
        if (UseEntryPointTypeMaps) root.Attributes.Add("useEntryPointTypeMaps", "true");
        if (InvariantGlobalization is bool invariant)
            root.Attributes.Add("invariantGlobalization", invariant ? "true" : "false");
        if (PredefinedCulturesOnly is bool predefined)
            root.Attributes.Add("predefinedCulturesOnly", predefined ? "true" : "false");

        void Entry(string element, params (string Key, string Value)[] attributes)
        {
            var node = new LinkNode { Name = element };
            foreach (var (key, value) in attributes)
                node.Attributes.Add(key, IsDirectCommandLine ? value : Required(element, key, value));
            root.Children.Add(node);
        }
        foreach (string item in Features) Entry("feature", ("name", item));
        foreach (var descriptor in TrimmerRootDescriptors) Entry("trimmerRootDescriptor", ("sha256", descriptor.Sha256));
        foreach (string name in UnmanagedEntryPointAssemblies) Entry("unmanagedEntryPointAssembly", ("name", name));
        foreach (var (name, value) in FeatureSwitches)
        {
            FeatureGuardMetadata.ValidateSwitch(name, value);
            Entry("featureSwitch", ("name", name), ("value", value ? "true" : "false"));
        }
        foreach (string item in ReflectionRoots) Entry("reflectionRoot", ("type", item));
        foreach (string item in RewriteAssemblies) Entry("rewriteAssembly", ("name", item));
        foreach (string item in SkipAssemblies) Entry("skipAssembly", ("name", item));
        foreach (string item in Cuts) Entry("cut", ("method", item));
        foreach (var item in Roots) Entry("root", ("assembly", item.Assembly), ("type", item.Type));
        foreach (var item in TypeRoots) Entry("typeRoot", ("assembly", item.Assembly), ("type", item.Type));
        foreach (var item in MethodRoots)
            Entry("methodRoot", ("assembly", item.Assembly), ("type", item.Type), ("method", item.Method));
        foreach (var item in ConditionalMembers)
            Entry("conditionalMembers", ("assembly", item.Assembly), ("baseType", item.BaseType));
        foreach (var item in ConditionalNestedMethods)
            Entry("conditionalNestedMethod", ("type", item.NestedType), ("method", item.Method));
        foreach (var item in SuppressedSeedTypes)
            Entry("suppressDefaultSeeds", ("assembly", item.Assembly), ("type", item.Type));
        foreach (var item in RegistrationAttributes)
            Entry("registrationAttribute", ("assembly", item.Assembly), ("type", item.Type));
        foreach (var item in ConstructorRegistries)
            Entry("constructorRegistry", ("assembly", item.Assembly), ("type", item.Type), ("method", item.Method));
        return ILDietProtocol.ContractDigest(root);
    }

    public static DietRequest Read(string path)
    {
        var root = Dn2Cpp.LinkXml.Parse(path);
        Check(root, "ildiet", "version", "input", "output", "copyAll", "workBudget", "strippingLevel",
            "frameworkAssets", "targetOS", "invariantGlobalization", "predefinedCulturesOnly", "typeMapEntryAssembly",
            "rootNamedMethods", "useEntryPointTypeMaps");
        if (Required(root, "version") != "2")
            throw new NotSupportedException("unsupported ILDiet request version");
        bool? Flag(string name) => root.Attr(name) switch
        {
            null => null,
            "false" => false,
            "true" => true,
            _ => throw new NotSupportedException($"{name} must be true or false"),
        };
        bool? invariant = Flag("invariantGlobalization");
        var request = new DietRequest
        {
            Input = Required(root, "input"),
            Output = Required(root, "output"),
            WorkBudget = root.Attr("workBudget") is { } budget ? ParseWorkBudget(budget) : null,
            StrippingLevel = ParseStrippingLevel(root.Attr("strippingLevel") ?? "high"),
            Contract = ILDietProtocol.ContractDigest(root),
            FrameworkAssets = root.Attr("frameworkAssets"),
            TypeMapEntryAssembly = root.Attr("typeMapEntryAssembly"),
            UseEntryPointTypeMaps = Flag("useEntryPointTypeMaps") ?? false,
            TargetOS = root.Attr("targetOS"),
            InvariantGlobalization = invariant,
            PredefinedCulturesOnly = Flag("predefinedCulturesOnly"),
            CopyAll = Flag("copyAll") ?? false,
            RootNamedMethods = Flag("rootNamedMethods") ?? false,
        };
        request.ValidateFrameworkAssets();
        foreach (var child in root.Children)
        {
            switch (child.Name)
            {
                case "reference": Check(child, "reference", "path"); request.References.Add(Required(child, "path")); break;
                case "unmanagedEntryPointAssembly":
                    Check(child, "unmanagedEntryPointAssembly", "name");
                    request.UnmanagedEntryPointAssemblies.Add(Required(child, "name"));
                    break;
                case "linkXml": Check(child, "linkXml", "path"); request.LinkXml.Add(Required(child, "path")); break;
                case "projectRoot": Check(child, "projectRoot", "path"); request.ProjectRoots.Add(Required(child, "path")); break;
                case "feature": Check(child, "feature", "name"); request.Features.Add(Required(child, "name")); break;
                case "featureSwitch":
                    Check(child, "featureSwitch", "name", "value");
                    string name = Required(child, "name");
                    string text = Required(child, "value");
                    if (text is not ("true" or "false") || !request.FeatureSwitches.TryAdd(name, text == "true"))
                        throw new NotSupportedException("Invalid or duplicate feature switch: " + name);
                    break;
                case "root":
                    Check(child, "root", "assembly", "type");
                    request.Roots.Add((Required(child, "assembly"), Required(child, "type")));
                    break;
                case "reflectionRoot":
                    Check(child, "reflectionRoot", "type");
                    request.ReflectionRoots.Add(Required(child, "type"));
                    break;
                case "skipAssembly":
                    Check(child, "skipAssembly", "name");
                    request.SkipAssemblies.Add(Required(child, "name"));
                    break;
                case "rewriteAssembly":
                    Check(child, "rewriteAssembly", "name");
                    request.RewriteAssemblies.Add(Required(child, "name"));
                    break;
                case "typeRoot":
                case "suppressDefaultSeeds":
                case "registrationAttribute":
                    Check(child, child.Name, "assembly", "type");
                    var selected = (Required(child, "assembly"), Required(child, "type"));
                    if (child.Name == "typeRoot") request.TypeRoots.Add(selected);
                    else if (child.Name == "suppressDefaultSeeds") request.SuppressedSeedTypes.Add(selected);
                    else request.RegistrationAttributes.Add(selected);
                    break;
                case "methodRoot":
                case "constructorRegistry":
                    Check(child, child.Name, "assembly", "type", "method");
                    var method = (Required(child, "assembly"), Required(child, "type"), Required(child, "method"));
                    if (child.Name == "methodRoot") request.MethodRoots.Add(method);
                    else request.ConstructorRegistries.Add(method);
                    break;
                case "conditionalMembers":
                    Check(child, "conditionalMembers", "assembly", "baseType");
                    request.ConditionalMembers.Add((Required(child, "assembly"), Required(child, "baseType")));
                    break;
                case "conditionalNestedMethod":
                    Check(child, "conditionalNestedMethod", "type", "method");
                    request.ConditionalNestedMethods.Add((Required(child, "type"), Required(child, "method")));
                    break;
                case "cut": Check(child, "cut", "method"); request.Cuts.Add(Required(child, "method")); break;
                default: throw new NotSupportedException("unknown request element: " + child.Name);
            }
            if (child.Children.Count != 0) throw new NotSupportedException("request entries cannot have children");
        }
        request.RequestFile = Path.GetFullPath(path);
        return request;
    }

    internal static StrippingLevel ParseStrippingLevel(string value) => value switch
    {
        "high" => StrippingLevel.High,
        "medium" => StrippingLevel.Medium,
        "low" => StrippingLevel.Low,
        _ => throw new NotSupportedException("stripping level must be high, medium or low: " + value),
    };

    internal static long ParseWorkBudget(string value)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long budget) || budget <= 0)
            throw new NotSupportedException("work budget must be a positive integer");
        return budget;
    }

    private static string Required(LinkNode node, string name) => Required(node.Name, name, node.Attr(name));

    private static string Required(string element, string name, string? value) => !string.IsNullOrEmpty(value)
        ? value : throw new NotSupportedException("<" + element + "> requires " + name);

    private static void Check(LinkNode node, string name, params string[] attributes)
    {
        if (node.Name != name) throw new NotSupportedException("expected <" + name + ">");
        foreach (string attribute in node.Attributes.Keys)
            if (!attributes.Contains(attribute)) throw new NotSupportedException("unknown request attribute: " + attribute);
    }

    internal static string Escape(string value) => value.Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal).Replace("'", "&apos;", StringComparison.Ordinal);
}
