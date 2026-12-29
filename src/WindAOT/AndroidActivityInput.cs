using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using AndroidActivityCallback = Dn2Cpp.AndroidActivityCallback;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

// Imports the build products of one SDK Activity, never a replacement Main.
// The managed constructor and callback remain executable IL. Tokens are valid
// only in the original module, before ILDiet rewrites its metadata.
internal sealed record AndroidActivityInput(
    string ResourceDirectory, string AssemblyPath, string AssemblyName, string TypeName,
    string JavaClass, string PackageName, Guid ModuleVersionId, int MinSdk, int TargetSdk,
    IReadOnlyDictionary<int, string> Layouts,
    string[] FrameworkPaths, string? Abi, AndroidActivityCallback[] Lifecycle)
{
    // Use this checked document for packaging without reopening the input.
    internal required XElement Manifest { get; init; }
    internal bool? ExtractNativeLibs => (bool?)Manifest.Element("application")!.Attribute(Android + "extractNativeLibs");

    private const string Activity = "Android.App.Activity";
    private const string Bundle = "Android.OS.Bundle";
    private const string Platform = "Mono.Android";
    private const string Designer = "_Microsoft.Android.Resource.Designer";
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

    internal static AndroidActivityInput Read(string directory)
    {
        try
        {
            return Import(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
        }
        catch (AssemblyResolutionException ex)
        {
            throw new InvalidDataException("Cannot resolve Android Activity metadata: " + ex.Message, ex);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("Invalid Android Activity XML: " + ex.Message, ex);
        }
    }

    private static AndroidActivityInput Import(string root)
    {
        CheckPath(root);
        string manifest = FileAt(root, "manifest", "AndroidManifest.xml");
        var doc = ReadXml(manifest);
        Check(doc.Name == "manifest", "expected a merged AndroidManifest.xml");
        foreach (var a in doc.Attributes().Where(a => !a.IsNamespaceDeclaration))
            Check(a.Name == "package" || a.Name == Android + "versionCode" || a.Name == Android + "versionName",
                $"unsupported Android manifest attribute {a.Name}");
        var package = Attr(doc, "package");
        Check(Dotted(package) && package.Contains('.') && package.Length <= 255
            && package.Split('.').All(p => char.IsAsciiLetter(p[0])), "invalid Android package name");
        Children(doc, "uses-sdk", "uses-permission", "application");
        var sdk = Only(doc, "uses-sdk");
        Attributes(sdk, "minSdkVersion", "targetSdkVersion");
        Check(!sdk.HasElements, "unexpected SDK element");
        int min = Sdk(sdk, "minSdkVersion"), target = Sdk(sdk, "targetSdkVersion");
        Check(min <= target, "minSdkVersion exceeds targetSdkVersion");
        var permissions = doc.Elements("uses-permission").Select(permission =>
        {
            Attributes(permission, "name");
            Check(!permission.HasElements, "permission elements cannot contain children");
            string name = Attr(permission, Android + "name");
            Check(name == "android.permission.INTERNET", $"unsupported permission '{name}'");
            return name;
        }).ToArray();

        Check(permissions.Length == permissions.Distinct(StringComparer.Ordinal).Count(),
            "duplicate uses-permission entries");
        var app = Only(doc, "application");
        Attributes(app, "name", "label", "icon", "roundIcon", "allowBackup", "debuggable",
            "extractNativeLibs", "supportsRtl");
        Check((string?)app.Attribute(Android + "extractNativeLibs") is null or "true" or "false",
            "extractNativeLibs must be true or false");
        Check((string?)app.Attribute(Android + "name") is null or "android.app.Application",
            "custom Application classes require Java peer activation");
        Children(app, "activity", "provider");
        var provider = Only(app, "provider");
        Attributes(provider, "name", "authorities", "exported", "initOrder");
        Check(!provider.HasElements && Attr(provider, Android + "name") == "mono.MonoRuntimeProvider"
            && Attr(provider, Android + "exported") == "false"
            && Attr(provider, Android + "authorities") == package + ".mono.MonoRuntimeProvider.__mono_init__",
            "only the SDK runtime initialization provider can be replaced");
        var launcher = Only(app, "activity");
        Attributes(launcher, "name", "label", "exported");
        string java = Attr(launcher, Android + "name");
        Check(Dotted(java) && java.Contains('.') && Attr(launcher, Android + "exported") == "true",
            "expected an exported, fully qualified Activity");
        Children(launcher, "intent-filter");
        var filter = Only(launcher, "intent-filter");
        Attributes(filter);
        Children(filter, "action", "category");
        foreach (var child in filter.Elements())
        {
            Attributes(child, "name");
            Check(!child.HasElements, "unsupported nested launcher intent");
        }
        Check(Attr(Only(filter, "action"), Android + "name") == "android.intent.action.MAIN"
            && Attr(Only(filter, "category"), Android + "name") == "android.intent.category.LAUNCHER",
            "expected a single MAIN / LAUNCHER intent");

        string map = FileAt(root, "bindings", "acw-map.txt");
        string[] owners = File.ReadLines(map).Where(line => line.EndsWith(";" + java, StringComparison.Ordinal))
            .Select(line => line[..line.IndexOf(';')]).Where(line => line.Contains(',')).ToArray();
        Check(owners.Length == 1, "expected one assembly-qualified ACW mapping for the launcher");
        string[] parts = owners[0].Split(", ", StringSplitOptions.None);
        Check(parts.Length == 2 && Dotted(parts[0]) && parts[1].Length != 0
            && parts[1].Split('.').All(s => s.Length != 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')),
            "invalid ACW managed type or assembly name");
        string typeName = parts[0], assembly = parts[1];
        Check(File.ReadLines(map).All(line => !line.StartsWith(owners[0] + ";", StringComparison.Ordinal)
            || line == owners[0] + ";" + java), "ambiguous ACW launcher mapping");

        string path = FileAt(root, "managed", assembly + ".dll");
        using var module = Load(path, assembly);
        string? machine = Architecture(module);
        Check(module.EntryPoint == null && module.GetType("<Module>")?.HasMethods != true,
            "Activity input must be an SDK library without a Main or module initializer");
        var type = module.GetType(typeName) ?? throw Error($"missing Activity type '{typeName}'");
        Check(type.IsPublic && !type.IsAbstract && !type.HasGenericParameters && !type.HasInterfaces
            && IsAndroid(type.BaseType, Activity), "only a direct public Android.App.Activity subclass is supported");
        var marker = type.CustomAttributes.SingleOrDefault(a =>
            IsAndroid(a.AttributeType, "Android.App.ActivityAttribute"));
        Check(marker != null && marker.Properties.Any(p => p.Name == "MainLauncher" && p.Argument.Value is true)
            && marker.Properties.All(p => p.Name != "Label" || (string?)launcher.Attribute(Android + "label") == p.Argument.Value as string),
            "the launcher has no matching ActivityAttribute");
        var ctor = type.Methods.SingleOrDefault(m => m.IsConstructor && !m.IsStatic && !m.HasParameters
            && m.HasThis && !m.ExplicitThis && m.ReturnType.MetadataType == MetadataType.Void);
        var callback = type.Methods.SingleOrDefault(m => m.Name == "OnCreate" && IsCallback(m));
        var lifecycle = new Dictionary<AndroidActivityCallback, MethodDefinition>();
        foreach (var entry in AndroidActivityCallback.Supported)
        {
            var method = type.Methods.SingleOrDefault(m => m.Name == entry.ManagedName && m.IsVirtual && !m.HasParameters);
            if (method == null) continue;
            Check(method.HasThis && !method.ExplicitThis && method.IsFamily && !method.IsNewSlot && !method.HasOverrides
                && !method.HasGenericParameters && method.ReturnType.MetadataType == MetadataType.Void
                && !method.IsAbstract && !method.IsStatic && method.HasBody,
                $"invalid lifecycle override {entry.ManagedName}");
            lifecycle.Add(entry, method);
        }
        if (ctor == null || !ctor.IsPublic || callback == null || !callback.IsVirtual || callback.IsNewSlot
            || !callback.IsFamily || callback.HasOverrides || type.Methods.Any(m => m != ctor && m != callback &&
                !lifecycle.ContainsValue(m) && (m.IsConstructor || m.IsVirtual || m.IsPInvokeImpl || m.IsInternalCall)))
            throw Error("expected a public .ctor() and a single managed OnCreate(Bundle) override");

        string[] files = new[] { Platform, "Java.Interop", "Mono.Android.Runtime", Designer }
            .Select(name => FileAt(root, "managed", name + ".dll")).ToArray();
        using var platform = Load(files[0], Platform);
        using var interop = Load(files[1], "Java.Interop");
        using var runtime = Load(files[2], "Mono.Android.Runtime");
        using var designer = Load(files[3], Designer);
        foreach (var framework in new[] { platform, interop, runtime, designer })
        {
            Check(Architecture(framework) == null, $"expected an architecture-neutral SDK assembly {framework.Name}");
            if (framework != designer)
                Check(Convert.ToHexString(framework.Assembly.Name.PublicKeyToken) == "84E04FF9CFB79065"
                    && (framework.Attributes & ModuleAttributes.StrongNameSigned) != 0, $"unexpected SDK identity {framework.Name}");
        }
        Check(module.AssemblyReferences.Any(a => a.Name == "System.Runtime" && a.Version.Major == 11
            && Convert.ToHexString(a.PublicKeyToken) == "B03F5F7F11D50A3A"), "expected .NET 11 SDK input");
        Reference(module, platform);
        Reference(module, designer);
        Reference(platform, interop);
        Reference(platform, runtime);
        Reference(runtime, interop);
        Check(interop.Assembly.Name.Version.Major == 11, "expected .NET 11 Java.Interop");
        var entries = lifecycle.Keys.OrderBy(x => x.Code).ToArray();
        CheckMappings(root, java, owners[0], type, platform, entries);

        string res = FileAt(root, "resources", "res");
        var resources = ReadResources(FileAt(root, "bindings", "R.txt"), res, designer);
        foreach (string icon in new[] { "icon", "roundIcon" })
            if ((string?)app.Attribute(Android + icon) is string resource)
                Check((resource.StartsWith("@mipmap/", StringComparison.Ordinal) ||
                    resource.StartsWith("@drawable/", StringComparison.Ordinal)) && resources.ContainsKey(resource[1..]),
                    $"missing {icon} resource '{resource}'");
        string appLabel = (string?)app.Attribute(Android + "label") ?? package;
        string label = (string?)launcher.Attribute(Android + "label") ?? appLabel;
        foreach (string value in new[] { label, appLabel })
            Check(value.Length != 0 && !value.Any(char.IsControl) && (!value.StartsWith('@') ||
                value.StartsWith("@string/", StringComparison.Ordinal) && resources.ContainsKey(value[1..])),
                $"unsupported or missing label '{value}'");

        var layouts = resources.Where(x => x.Key.StartsWith("layout/", StringComparison.Ordinal))
            .ToDictionary(x => x.Value, x => x.Key["layout/".Length..]);
        new PeerFlow(module, layouts).CheckRoots(ctor, callback, lifecycle.Values);
        return new(res, path, assembly, typeName, java, package, module.Mvid,
            min, target, layouts, files, machine, entries) { Manifest = doc };
    }

    private static ModuleDefinition Load(string file, string name)
    {
        var module = ModuleDefinition.ReadModule(file);
        if (module.Assembly?.Name.Name == name && module.Kind == ModuleKind.Dll
            && !module.Assembly.CustomAttributes.Any(a =>
                a.AttributeType.FullName == "System.Runtime.CompilerServices.ReferenceAssemblyAttribute"))
            return module;
        module.Dispose();
        throw Error($"expected an implementation assembly for '{name}'");
    }

    private static string? Architecture(ModuleDefinition module)
    {
        Check((module.Attributes & ModuleAttributes.ILOnly) != 0, $"expected IL-only assembly {module.Name}");
        return module.Architecture switch
        {
            TargetArchitecture.I386 => (module.Attributes & ModuleAttributes.Required32Bit) != 0 ? "x86" : null,
            TargetArchitecture.AMD64 => "x86_64",
            TargetArchitecture.ARMv7 => "armeabi-v7a",
            TargetArchitecture.ARM64 => "arm64-v8a",
            _ => throw Error($"unsupported architecture in {module.Name}")
        };
    }

    private static void Reference(ModuleDefinition caller, ModuleDefinition target)
    {
        var refs = caller.AssemblyReferences.Where(a => a.Name == target.Assembly.Name.Name).ToArray();
        Check(refs.Length == 1 && refs[0].FullName == target.Assembly.Name.FullName,
            $"assembly reference mismatch between {caller.Name} and {target.Name}");
    }

    private static bool IsAndroid(TypeReference? type, string name) =>
        type is not null and not TypeSpecification && !type.IsValueType && type.FullName == name &&
        type.Scope is AssemblyNameReference { Name: Platform } id &&
        Convert.ToHexString(id.PublicKeyToken) == "84E04FF9CFB79065";

    private static bool IsCallback(MethodReference m) => m.HasThis && !m.ExplicitThis &&
        m.CallingConvention == MethodCallingConvention.Default && !m.HasGenericParameters &&
        m.ReturnType.MetadataType == MetadataType.Void && m.Parameters.Count == 1 &&
        IsAndroid(m.Parameters[0].ParameterType, Bundle);

    private static void CheckMappings(string root, string java, string managed, TypeDefinition type,
        ModuleDefinition platform, AndroidActivityCallback[] lifecycle)
    {
        string assembly = type.Module.Assembly.Name.Name;
        var map = ReadXml(FileAt(root, "bindings", assembly + ".typemap.xml"));
        Check(map.Name == "api" && Attr(map, "assembly-name") == assembly
            && Attr(map, "assembly-full-name") == type.Module.Assembly.Name.FullName
            && Guid.TryParse(Attr(map, "mvid"), out var id) && id == type.Module.Mvid,
            "Activity typemap has a different assembly or MVID");
        foreach (string direction in new[] { "managed-to-java", "java-to-managed" })
        {
            var entry = Only(Only(map, direction), "entry");
            Check(Attr(entry, "java-name") == java.Replace('.', '/') && Attr(entry, "managed-name") == managed
                && Attr(entry, "managed-type-token-id") == type.MetadataToken.ToInt32().ToString(CultureInfo.InvariantCulture),
                $"Activity {direction} typemap mismatch");
        }
        var jlo = ReadXml(FileAt(root, "bindings", assembly + ".jlo.xml"));
        var acw = Only(jlo, "acw-types");
        var identity = Only(acw, "type");
        Check(Attr(acw, "partial-assembly-name") == assembly && Attr(acw, "module-name") == type.Module.Name
            && Attr(identity, "java-key") == java && Attr(identity, "managed-key") == type.FullName
            && Attr(identity, "assembly-qualified-name") == type.FullName + ", " + type.Module.Assembly.Name.FullName
            && Attr(identity, "partial-assembly-qualified-name") == managed, "ACW type identity mismatch");
        var wrapper = Only(Only(jlo, "jcw-types"), "type");
        Check(Attr(wrapper, "package") + "." + Attr(wrapper, "name") == java
            && Attr(wrapper, "partial_assembly_qualified_name") == managed
            && Attr(wrapper, "extends_type") == "android.app.Activity"
            && Attr(wrapper, "application_java_class") == "android.app.Application",
            "Java wrapper disagrees with the Activity base or type");
        Children(wrapper, "constructors", "methods");
        var ctor = Only(Only(wrapper, "constructors"), "constructor");
        var methods = Only(wrapper, "methods");
        Children(methods, "method");
        Check(methods.Elements().Count() == lifecycle.Length + 1, "lifecycle wrapper count mismatch");
        XElement GetWrapper(string name)
        {
            var matches = methods.Elements().Where(m => Attr(m, "name") == name).ToArray();
            Check(matches.Length == 1, $"missing or duplicate lifecycle wrapper {name}");
            return matches[0];
        }
        var callback = GetWrapper("onCreate");
        Check(!ctor.HasElements && !callback.HasElements && Attr(ctor, "name") == Attr(wrapper, "name")
            && Attr(ctor, "retval") == "void" && Attr(callback, "retval") == "void"
            && Attr(ctor, "jni_signature") == "()V" && Attr(ctor, "method") == "n_.ctor:()V:"
            && Attr(ctor, "is_dynamically_registered") == "True" && Attr(ctor, "managed_parameters") == ""
            && Attr(callback, "is_dynamically_registered") == "True" && Attr(callback, "name") == "onCreate"
            && Attr(callback, "jni_signature") == "(Landroid/os/Bundle;)V", "unsupported Java wrapper signatures");

        var activity = platform.GetType(Activity) ?? throw Error("missing SDK Activity binding");
        var bundle = platform.GetType(Bundle) ?? throw Error("missing SDK Bundle binding");
        static string[] Register(ICustomAttributeProvider target) =>
            target.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "Android.Runtime.RegisterAttribute")
                ?.ConstructorArguments.Select(v => v.Value?.ToString() ?? "").ToArray() ?? [];
        Check(Register(activity).FirstOrDefault() == "android/app/Activity" &&
            Register(bundle).FirstOrDefault() == "android/os/Bundle", "SDK Java type registration mismatch");
        string[] Binding(string name, string? argument)
        {
            var bound = activity.Methods.SingleOrDefault(m => m.Name == name && m.HasThis && m.HasBody
                && m.ReturnType.MetadataType == MetadataType.Void && (argument == null ? !m.HasParameters :
                    m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == argument));
            return bound == null ? [] : Register(bound);
        }
        Check(Binding(".ctor", null) is [".ctor", "()V", _] &&
            Binding("SetContentView", "System.Int32") is ["setContentView", "(I)V", _] &&
            Binding("OnCreate", Bundle) is ["onCreate", "(Landroid/os/Bundle;)V", var handler]
            && handler.Length > 0 && activity.Methods.Any(m => m.Name == handler && m.IsStatic && !m.HasParameters
                && m.HasBody && m.ReturnType.FullName == "System.Delegate")
            && Attr(callback, "method") == $"n_onCreate:(Landroid/os/Bundle;)V:{handler}",
            "SDK Activity binding or callback registration mismatch");
        foreach (var entry in lifecycle)
        {
            var element = GetWrapper(entry.JavaName);
            Check(!element.HasElements && Attr(element, "retval") == "void" &&
                Attr(element, "jni_signature") == "()V" && Attr(element, "is_dynamically_registered") == "True" &&
                Binding(entry.ManagedName, null) is [var name, "()V", var method] && name == entry.JavaName &&
                method.Length > 0 && activity.Methods.Any(m => m.Name == method && m.IsStatic && !m.HasParameters
                    && m.HasBody && m.ReturnType.FullName == "System.Delegate") &&
                Attr(element, "method") == $"n_{entry.JavaName}:()V:{method}",
                $"SDK lifecycle binding mismatch for {entry.ManagedName}");
        }
    }

    private static Dictionary<string, int> ReadResources(string symbols, string res, ModuleDefinition designer)
    {
        var table = new Dictionary<string, int>(StringComparer.Ordinal);
        var ids = new HashSet<int>();
        foreach (string line in File.ReadLines(symbols))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] row = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (row is not ["int", var kind, var name, var raw] || !Identifier(kind) || !Identifier(name)
                || !raw.StartsWith("0x", StringComparison.Ordinal) || raw.Length != 10
                || !int.TryParse(raw.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int id)
                || id <= 0 || !table.TryAdd(kind + "/" + name, id) || !ids.Add(id))
                throw Error($"unsupported or duplicate R.txt entry '{line}'");
        }

        // The value embedded by C# is the SDK's assigned resource ID. The final
        // resource linker may assign another one. Keep all layout IDs by name.
        var constants = designer.GetType(Designer + ".ResourceConstant/Layout")
            ?? throw Error("no generated layout constants");
        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (string dir in Directory.EnumerateFileSystemEntries(res))
        {
            CheckPath(dir);
            string folder = Path.GetFileName(dir);
            string[] parts = folder.Split('-');
            Check(Directory.Exists(dir) && parts[0] is "layout" or "values" or "color" or "drawable" or "mipmap"
                && parts.Skip(1).All(p => p.Length != 0 && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '+')),
                $"unsupported resource folder '{folder}'");
            foreach (string file in Directory.EnumerateFileSystemEntries(dir))
            {
                CheckPath(file);
                Check(File.Exists(file), $"nested resource directories are unsupported: {file}");
                string leaf = Path.GetFileName(file);
                string stem = leaf.EndsWith(".9.png", StringComparison.Ordinal)
                    ? leaf[..^6] : Path.GetFileNameWithoutExtension(file);
                Check(Identifier(stem) && Path.GetExtension(file) is ".xml" or ".png" or ".webp" or ".jpg" or ".jpeg" or ".gif",
                    $"unsupported Android resource file '{leaf}'");
                if (parts[0] != "layout")
                {
                    if (Path.GetExtension(file) == ".xml")
                        foreach (var node in ReadXml(file).DescendantsAndSelf())
                            Check(!node.Attributes().Any(a => a.Name.LocalName == "onClick"
                                || a.Value == "android:onClick"), "unsupported XML callback");
                    continue;
                }
                string name = Path.GetFileNameWithoutExtension(file);
                Check(Path.GetExtension(file) == ".xml" && table.ContainsKey("layout/" + name),
                    $"unknown SDK layout '{name}'");
                if (folder == "layout") files.Add(name);
                foreach (var view in ReadXml(file).DescendantsAndSelf())
                {
                    string tag = view.Name.LocalName;
                    Check(view.Name.Namespace == XNamespace.None && Identifier(tag) && char.IsAsciiLetterUpper(tag[0])
                        && view.Attributes().All(a => a.Name.LocalName is not ("onClick" or "class" or "fragment")),
                        $"unsupported layout element or callback: {view.Name}");
                }
            }
        }
        foreach (var (key, id) in table)
        {
            if (!key.StartsWith("layout/", StringComparison.Ordinal)) continue;
            string name = key["layout/".Length..];
            Check(files.Contains(name) && constants.Fields.Any(f => f.IsLiteral && f.Name == name
                && f.Constant is int literal && literal == id), $"missing or inconsistent SDK layout '{name}'");
        }
        return table;
    }

    private static void CheckPath(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw Error($"symbolic link in Activity input: {path}");
    }

    private static string FileAt(string root, params string[] parts)
    {
        string path = root;
        foreach (string part in parts)
        {
            if (part is "" or "." or ".." || part.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
                throw Error($"invalid file name '{part}'");
            path = Path.Combine(path, part);
            CheckPath(path);
        }
        return path;
    }

    private static XElement ReadXml(string path)
    {
        using var input = File.OpenRead(path);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });
        return XElement.Load(reader);
    }

    private static bool Identifier(string text) => text.Length != 0 && (char.IsAsciiLetter(text[0]) || text[0] == '_')
        && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static bool Dotted(string text) => text.Split('.').All(Identifier);

    private static int Sdk(XElement element, string name) =>
        int.TryParse(Attr(element, Android + name), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            && value is > 0 and <= 999 ? value : throw Error($"invalid {name}");

    private static string Attr(XElement element, XName name) =>
        (string?)element.Attribute(name) ?? throw Error($"missing {name.LocalName} on {element.Name}");

    private static XElement Only(XElement element, string name)
    {
        var matches = element.Elements(name).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : throw Error($"expected exactly one {name} in {element.Name}");
    }

    private static void Children(XElement element, params string[] allowed)
    {
        foreach (var child in element.Elements())
            Check(child.Name.Namespace == XNamespace.None && allowed.Contains(child.Name.LocalName),
                $"unsupported element {child.Name} in {element.Name}");
    }

    private static void Attributes(XElement element, params string[] allowed)
    {
        foreach (var a in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
            Check(a.Name.Namespace == Android && allowed.Contains(a.Name.LocalName),
                $"unsupported {element.Name} attribute {a.Name.LocalName}");
    }

    private static void Check(bool valid, string reason)
    {
        if (!valid) throw Error(reason);
    }

    private static InvalidDataException Error(string reason) => new("Unsupported Android Activity: " + reason);

    // Prove that the borrowed Bundle and the Activity cannot escape a callback.
    // Never run managed code here. A positive tag means every incoming value is
    // a declared R.layout ID. Joins keep a tag, never a compile-time layout choice.
    private sealed class PeerFlow(ModuleDefinition module, IReadOnlyDictionary<int, string> layouts)
    {
        private const int Receiver = -1, SavedState = -2, Null = -3, Unset = -4, Integer = 0, Layout = 1;
        private readonly Dictionary<MethodDefinition, int> summaries = [];
        private readonly HashSet<MethodDefinition> active = [];

        internal void CheckRoots(MethodDefinition ctor, MethodDefinition callback, IEnumerable<MethodDefinition> lifecycle)
        {
            Analyze(ctor);
            Analyze(callback);
            foreach (var method in lifecycle) Analyze(method);
        }

        private static int Join(int a, int b)
        {
            if (a == b) return a;
            if (a == Unset || b == Unset) return Unset;
            Check(a >= Integer && b >= Integer, "incompatible Java peer aliases at branch join");
            return Math.Min(a, b);
        }

        private sealed class State(int count)
        {
            internal int[] Locals = Enumerable.Repeat(Unset, count).ToArray();
            internal List<int> Stack = [];
            internal bool BaseCalled, ViewAssigned;

            internal State Copy() => new(0)
            {
                Locals = (int[])Locals.Clone(), Stack = [.. Stack],
                BaseCalled = BaseCalled, ViewAssigned = ViewAssigned
            };

            internal bool Merge(State other)
            {
                Check(Stack.Count == other.Stack.Count && BaseCalled == other.BaseCalled,
                    "inconsistent operand stack or base invocation at branch join");
                bool changed = ViewAssigned && !other.ViewAssigned;
                ViewAssigned &= other.ViewAssigned;
                for (int i = 0; i < Stack.Count; ++i)
                {
                    int tag = Join(Stack[i], other.Stack[i]);
                    changed |= Stack[i] != tag;
                    Stack[i] = tag;
                }
                for (int i = 0; i < Locals.Length; ++i)
                {
                    int tag = Join(Locals[i], other.Locals[i]);
                    changed |= Locals[i] != tag;
                    Locals[i] = tag;
                }
                return changed;
            }

            internal int Pop()
            {
                Check(Stack.Count != 0, "invalid operand stack");
                int tag = Stack[^1];
                Stack.RemoveAt(Stack.Count - 1);
                return tag;
            }

            internal int Number()
            {
                int tag = Pop();
                Check(tag >= Integer, "a Java peer cannot be used as a scalar");
                return tag;
            }
        }

        private static bool IsInteger(TypeReference type) => type.MetadataType is
            MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Boolean;

        private int Analyze(MethodDefinition method)
        {
            if (summaries.TryGetValue(method, out int previous)) return previous;
            Check(method.Module == module && method.HasBody && !method.HasGenericParameters &&
                !method.DeclaringType.HasGenericParameters && !method.Body.HasExceptionHandlers &&
                !method.IsPInvokeImpl && !method.IsInternalCall && method.CallingConvention == MethodCallingConvention.Default
                && !method.DeclaringType.Methods.Any(m => m.IsConstructor && m.IsStatic)
                && active.Add(method), $"unsupported or recursive Activity method {method.FullName}");
            bool helper = method.IsStatic, constructor = method.IsConstructor;
            bool returns = method.ReturnType.MetadataType != MetadataType.Void;
            if (helper)
                Check(!constructor && method.Parameters.All(p => IsInteger(p.ParameterType))
                    && (!returns || IsInteger(method.ReturnType)), $"non-scalar helper {method.FullName}");

            var body = method.Body;
            var states = new Dictionary<Instruction, State>();
            var pending = new Queue<Instruction>();
            void Send(Instruction? target, State state)
            {
                if (target == null) throw Error($"invalid control flow in {method.FullName}");
                if (!states.TryGetValue(target, out var old)) states.Add(target, state.Copy());
                else if (!old.Merge(state)) return;
                pending.Enqueue(target);
            }
            Send(body.Instructions.FirstOrDefault(), new State(body.Variables.Count));
            int? result = null;
            while (pending.TryDequeue(out var ins))
            {
                var state = states[ins].Copy();
                var stack = state.Stack;
                var code = ins.OpCode.Code;
                var problem = $"{method.FullName} at IL_{ins.Offset:x4} ({ins.OpCode})";
                switch (code)
                {
                    case Code.Nop: break;
                    case Code.Ldarg_0: case Code.Ldarg_1: case Code.Ldarg_2: case Code.Ldarg_3:
                    case Code.Ldarg: case Code.Ldarg_S:
                    {
                        int index = ins.Operand is ParameterDefinition p ? p.Index + (helper ? 0 : 1)
                            : code - Code.Ldarg_0;
                        Check(index >= 0 && index < method.Parameters.Count + (helper ? 0 : 1), problem);
                        stack.Add(helper ? Integer : index == 0 ? Receiver : SavedState);
                        break;
                    }
                    case Code.Ldloc_0: case Code.Ldloc_1: case Code.Ldloc_2: case Code.Ldloc_3:
                    case Code.Ldloc: case Code.Ldloc_S:
                    case Code.Stloc_0: case Code.Stloc_1: case Code.Stloc_2: case Code.Stloc_3:
                    case Code.Stloc: case Code.Stloc_S:
                    {
                        bool store = ins.OpCode.StackBehaviourPush == StackBehaviour.Push0;
                        int index = ins.Operand is VariableDefinition v ? v.Index :
                            code - (store ? Code.Stloc_0 : Code.Ldloc_0);
                        Check(index >= 0 && index < state.Locals.Length, problem);
                        if (store)
                        {
                            int tag = state.Pop();
                            var type = body.Variables[index].VariableType;
                            Check(tag >= Integer ? IsInteger(type) :
                                tag == SavedState ? IsAndroid(type, Bundle) :
                                tag == Receiver && type == method.DeclaringType, problem);
                            state.Locals[index] = tag;
                        }
                        else
                        {
                            Check(state.Locals[index] != Unset, problem);
                            stack.Add(state.Locals[index]);
                        }
                        break;
                    }
                    case Code.Ldnull: stack.Add(Null); break;
                    case Code.Ldfld: case Code.Stfld:
                    {
                        // Keep scalar state on the actual managed peer, but never
                        // let a borrowed reference or an unproven layout escape.
                        Check(!helper && ins.Operand is FieldDefinition field && !field.IsStatic &&
                            field.DeclaringType == method.DeclaringType && IsInteger(field.FieldType), problem);
                        if (code == Code.Stfld) state.Number();
                        Check(state.Pop() == Receiver, problem);
                        if (code == Code.Ldfld) stack.Add(Integer);
                        break;
                    }
                    case Code.Ldc_I4:
                        int value = (int)ins.Operand;
                        stack.Add(layouts.ContainsKey(value) ? Layout : Integer);
                        break;
                    case >= Code.Ldc_I4_M1 and <= Code.Ldc_I4_S: stack.Add(Integer); break;
                    case Code.Pop: state.Pop(); break;
                    case Code.Dup:
                        Check(stack.Count != 0, problem);
                        stack.Add(stack[^1]);
                        break;
                    case Code.Conv_I4: case Code.Conv_U4:
                        stack.Add(state.Number());
                        break;
                    case Code.Neg: case Code.Not:
                        state.Number();
                        stack.Add(Integer);
                        break;
                    case Code.Add: case Code.Sub: case Code.Mul: case Code.Div: case Code.Div_Un:
                    case Code.Rem: case Code.Rem_Un: case Code.And: case Code.Or: case Code.Xor:
                    case Code.Shl: case Code.Shr: case Code.Shr_Un:
                    case Code.Add_Ovf: case Code.Add_Ovf_Un: case Code.Mul_Ovf: case Code.Mul_Ovf_Un:
                    case Code.Sub_Ovf: case Code.Sub_Ovf_Un: case Code.Clt: case Code.Clt_Un: case Code.Cgt:
                        state.Number();
                        state.Number();
                        stack.Add(Integer);
                        break;
                    case Code.Ceq: case Code.Cgt_Un:
                        int right = state.Pop(), left = state.Pop();
                        Check((left < Integer) == (right < Integer), problem);
                        stack.Add(Integer);
                        break;
                    case Code.Br: case Code.Br_S:
                        Send((Instruction)ins.Operand, state);
                        continue;
                    case Code.Switch:
                        state.Number();
                        foreach (var target in (Instruction[])ins.Operand) Send(target, state);
                        break;
                    case Code.Brtrue: case Code.Brtrue_S: case Code.Brfalse: case Code.Brfalse_S:
                        state.Pop();
                        Send((Instruction)ins.Operand, state);
                        break;
                    case Code.Call: case Code.Callvirt:
                    {
                        var called = (MethodReference)ins.Operand;
                        if (code == Code.Call && called is MethodDefinition { IsStatic: true } local)
                        {
                            foreach (var _ in local.Parameters) state.Number();
                            int summary = Analyze(local);
                            if (local.ReturnType.MetadataType != MetadataType.Void) stack.Add(summary);
                            break;
                        }
                        Check(!helper && called is not MethodSpecification && IsAndroid(called.DeclaringType, Activity)
                            && called.HasThis && !called.ExplicitThis && !called.HasGenericParameters
                            && called.CallingConvention == MethodCallingConvention.Default &&
                            called.ReturnType.MetadataType == MetadataType.Void, problem);
                        if (!state.BaseCalled)
                        {
                            Check(code == Code.Call && called.Name == method.Name && (method.Name == "OnCreate"
                                ? IsCallback(called) && state.Pop() == SavedState : !called.HasParameters)
                                && state.Pop() == Receiver, $"expected original base callback in {problem}");
                            state.BaseCalled = true;
                        }
                        else
                        {
                            Check(!constructor && called.Name == "SetContentView" && called.Parameters.Count == 1
                                && called.Parameters[0].ParameterType.MetadataType == MetadataType.Int32,
                                $"unsupported Android call in {problem}");
                            int layout = state.Number();
                            Check(layout == Layout && state.Pop() == Receiver, $"unproven layout or receiver in {problem}");
                            state.ViewAssigned = true;
                        }
                        break;
                    }
                    case Code.Ret:
                        int tagValue = returns ? state.Number() : Integer;
                        Check(stack.Count == 0 && (helper || state.BaseCalled && (method.Name != "OnCreate" || state.ViewAssigned)),
                            $"missing base call or layout in {problem}");
                        result = result is int current ? Join(current, tagValue) : tagValue;
                        continue;
                    default:
                        if (ins.OpCode.FlowControl != FlowControl.Cond_Branch) throw Error(problem);
                        state.Number();
                        state.Number();
                        Send((Instruction)ins.Operand, state);
                        break;
                }
                Check(stack.Count <= body.MaxStackSize, problem);
                Send(ins.Next, state);
            }
            if (result == null || states.Count != body.Instructions.Count)
                throw Error($"unverified control flow in {method.FullName}");
            active.Remove(method);
            return summaries[method] = result.Value;
        }
    }
}
