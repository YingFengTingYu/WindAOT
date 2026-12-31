using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace WindAOT;

internal readonly record struct ImageReference(string Name, Version Version, ulong? Token, bool Neutral);

internal sealed record ImageInfo(string File, string Name, Guid Mvid, string Sha256, ImageReference[] References, bool Gui, bool Entry)
{
    internal static ImageInfo Read(string file, Arguments options)
    {
        using var stream = System.IO.File.OpenRead(file);
        string hash = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata) throw new BadImageFormatException($"Not a managed assembly: {file}");
        var md = pe.GetMetadataReader();
        if (!md.IsAssembly) throw new BadImageFormatException($"Expected an assembly: {file}");
        if (options.Profile.System == Dn2Cpp.TargetSystem.Android)
            AndroidWindowHost.ValidateImports(md, file, options.AndroidWindow);
        string Name(StringHandle handle) => md.GetString(handle);
        var refs = md.AssemblyReferences.Select(md.GetAssemblyReference).Select(r =>
            new ImageReference(Name(r.Name), r.Version, Dn2Cpp.TargetFrameworkAssets.ReferenceToken(md, r),
                r.Culture.IsNil)).ToArray();
        return new(file, Name(md.GetAssemblyDefinition().Name), md.GetGuid(md.GetModuleDefinition().Mvid),
            hash, refs, pe.PEHeaders.PEHeader?.Subsystem == Subsystem.WindowsGui,
            pe.PEHeaders.CorHeader is { EntryPointTokenOrRelativeVirtualAddress: not 0 });
    }
}

internal sealed record Inputs(ImageInfo Main, ImageInfo[] Libraries, RuntimePack Framework)
{
    internal static RuntimePack SelectFramework(Arguments options) =>
        RuntimePack.ResolveTarget(options.Profile, options.RuntimePack, options.LegacyAndroid,
            options.Sdk?.BclVersion, options.InvariantGlobalization, options.ExternalRuntimePack);

    internal static Inputs Resolve(Arguments options) => Resolve(options, null);

    internal static Inputs Resolve(Arguments options, RuntimePack? selectedPack)
    {
        var main = ImageInfo.Read(options.Input, options);
        if (options.Activity is { } activity)
        {
            if (main.Mvid != activity.ModuleVersionId || main.Name != activity.AssemblyName || main.Entry)
                throw new InvalidDataException("The managed Activity changed after SDK import.");
        }
        else if (options.AndroidLibrary != null)
        {
            if (main.Entry)
                throw new ArgumentException("--android-library requires a managed library without Main.");
        }
        else if (options.Apple is { Library: true })
        {
            if (main.Entry)
                throw new ArgumentException("An Apple native library requires a managed library without Main.");
        }
        else if (options.WindowsLibrary)
        {
            if (main.Entry)
                throw new ArgumentException("--windows-library requires a managed library without Main.");
        }
        else if (!main.Entry)
            throw new ArgumentException("Select an executable assembly with a managed entry point.");
        var profile = options.Profile;
        var pack = selectedPack ?? SelectFramework(options);
        if (selectedPack != null && selectedPack.Rid != profile.ImplementationIdentifier)
            throw new InvalidDataException("The published project changed the selected framework target.");
        options.RequestedFramework?.Validate(pack.BaseVersion);
        var images = new Dictionary<string, ImageInfo>(StringComparer.OrdinalIgnoreCase);
        var directories = new List<string> { Path.GetDirectoryName(options.Input)! };
        var pending = new Queue<ImageInfo>();
        void Add(ImageInfo item)
        {
            if (pack.Assemblies.TryGetValue(item.Name, out string? asset))
            {
                if (item == main || !string.Equals(item.File, asset, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new InvalidDataException($"'{item.File}' conflicts with {pack.Rid} implementation '{asset}'.");
                // The driver adds target framework files on demand.
                return;
            }
            if (pack.External && RuntimeBaseline.IsFrameworkName(item.Name))
                throw new InvalidDataException($"External {pack.Rid} pack is missing '{item.Name}'. Do not supply it as a local assembly.");
            if (profile.UsesPrivateAndroidPack && !pack.Bundled && (item.Name.Equals("System.Runtime.Numerics", StringComparison.OrdinalIgnoreCase) ||
                    item.Name.Equals("System.Runtime.InteropServices.JavaScript", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"'{item.Name}' is not verified for {profile.Abi} and cannot be supplied from the host.");
            if (images.TryGetValue(item.Name, out var previous))
            {
                if (item.Sha256 != previous.Sha256)
                    throw new ArgumentException($"Different files define '{item.Name}': {previous.File}, {item.File}");
                return;
            }
            images.Add(item.Name, item);
            pending.Enqueue(item);
        }
        Add(main);
        foreach (string path in options.References)
        {
            if (Directory.Exists(path)) directories.Add(path);
            else
            {
                Add(ImageInfo.Read(path, options));
                directories.Add(Path.GetDirectoryName(path)!);
            }
        }
        // SDK projects can supply a runtime implementation that is only named
        // by a reflection string. An AssemblyRef walk alone cannot discover it.
        // Make these files available to the trimmer without rooting their members.
        foreach (string file in LocalRuntimeAssets(options))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (images.ContainsKey(name) || !File.Exists(file)) continue;
            if (pack.Assemblies.TryGetValue(name, out var selected))
            {
                pack.CheckLocal(file, selected);
                continue;
            }
            var next = ImageInfo.Read(file, options);
            if (!name.Equals(next.Name, StringComparison.OrdinalIgnoreCase))
                throw new BadImageFormatException($"'{file}' defines '{next.Name}', expected '{name}'.");
            Add(next);
        }
        bool TryAddLocal(string name)
        {
            if (images.ContainsKey(name)) return true;
            foreach (string dir in directories)
            {
                string path = Path.Combine(dir, name + ".dll");
                if (!File.Exists(path)) continue;
                var next = ImageInfo.Read(path, options);
                if (!name.Equals(next.Name, StringComparison.OrdinalIgnoreCase))
                    throw new BadImageFormatException($"'{path}' defines '{next.Name}', expected '{name}'.");
                Add(next);
                return true;
            }
            return false;
        }
        // A library called only by native code may have no incoming AssemblyRef.
        // Resolve the explicit names before walking their managed dependencies.
        foreach (string name in options.UnmanagedEntryPointAssemblies)
            if (pack.Assemblies.ContainsKey(name) || !TryAddLocal(name))
                throw new ArgumentException($"Cannot resolve application assembly '{name}' for unmanaged entry points. Supply a reference with -r.");
        while (pending.TryDequeue(out var caller))
        {
            foreach (var reference in caller.References)
            {
                string name = reference.Name;
                if (pack.Assemblies.ContainsKey(name))
                {
                    pack.RequireReference(caller.Name, name, reference.Version, reference.Token, reference.Neutral,
                        sdkTypeMap: options.Sdk?.IsTypeMap(caller) == true);
                    continue;
                }
                if (images.ContainsKey(name)) continue;
                if (pack.External && RuntimeBaseline.IsFrameworkName(name))
                    throw new InvalidDataException($"External {pack.Rid} pack lacks dependency '{name}' used by '{caller.Name}'.");
                if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
                    throw new BadImageFormatException($"Invalid assembly name referenced by {caller.File}.");
                TryAddLocal(name);
            }
        }
        var resolved = new Inputs(main, images.Values.Where(v => v != main).OrderBy(v => v.Name, StringComparer.Ordinal).ToArray(), pack);
        options.Sdk?.Validate(resolved);
        options.WindowsApp?.Bindings.Resolve(resolved);
        return resolved;
    }

    // Use the SDK-selected runtime target. Never enumerate neighboring DLLs,
    // resolve package-relative paths outside the app, or import entire runtime
    // packs. The framework resolver and explicit -r files keep their precedence.
    private static List<string> LocalRuntimeAssets(Arguments options)
    {
        string manifest = Path.ChangeExtension(options.Input, ".deps.json");
        string directory = Path.GetDirectoryName(options.Input)!;
        var result = new List<string>();
        try
        {
            using var stream = File.OpenRead(manifest);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (!root.TryGetProperty("runtimeTarget", out var runtimeTarget)
                || !runtimeTarget.TryGetProperty("name", out var name)
                || name.GetString() is not { } target
                || !root.TryGetProperty("targets", out var targets)
                || !targets.TryGetProperty(target, out var assets)
                || !root.TryGetProperty("libraries", out var libraries))
                throw new JsonException("Missing the selected runtime target or library list.");

            int slash = target.LastIndexOf('/');
            if (slash >= 0)
            {
                string rid = target[(slash + 1)..];
                if (!rid.Equals(options.Profile.ImplementationIdentifier, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Dependency target '{rid}' does not match {options.Profile.ImplementationIdentifier}.");
            }

            foreach (var entry in assets.EnumerateObject())
            {
                if (!entry.Value.TryGetProperty("runtime", out var runtime)
                    || !libraries.TryGetProperty(entry.Name, out var library)
                    || !library.TryGetProperty("type", out var type)
                    || type.GetString() is not ("package" or "project" or "reference")) continue;
                foreach (var asset in runtime.EnumerateObject())
                {
                    string path = asset.Name.Replace('\\', '/');
                    if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase)) continue;
                    if (path.StartsWith('/') || path.IndexOfAny([':', '\0']) >= 0
                        || path.Split('/').Contains(".."))
                        throw new JsonException($"Invalid runtime asset '{path}'.");
                    result.Add(Path.Combine(directory, Path.GetFileName(path)));
                }
            }
        }
        catch (FileNotFoundException) { } // A standalone DLL needs no dependency manifest.
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException($"Invalid dependency manifest '{manifest}': {error.Message}", error);
        }
        return result;
    }

    internal void Verify()
    {
        Framework.Verify();
        foreach (var item in Libraries.Prepend(Main))
        {
            using var stream = File.OpenRead(item.File);
            if (Convert.ToHexString(SHA256.HashData(stream)) != item.Sha256)
                throw new IOException($"Input changed during conversion: {item.File}");
        }
    }
}
