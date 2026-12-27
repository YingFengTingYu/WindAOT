using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace WindAOT;

internal sealed record ImageInfo(string File, string Name, Guid Mvid, string Sha256, string[] References, bool Gui, bool Entry)
{
    internal static ImageInfo Read(string file)
    {
        using var stream = System.IO.File.OpenRead(file);
        string hash = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata) throw new BadImageFormatException($"Not a managed assembly: {file}");
        var md = pe.GetMetadataReader();
        if (!md.IsAssembly) throw new BadImageFormatException($"Expected an assembly: {file}");
        string Name(StringHandle handle) => md.GetString(handle);
        var refs = md.AssemblyReferences.Select(r => Name(md.GetAssemblyReference(r).Name)).ToArray();
        return new(file, Name(md.GetAssemblyDefinition().Name), md.GetGuid(md.GetModuleDefinition().Mvid),
            hash, refs, pe.PEHeaders.PEHeader?.Subsystem == Subsystem.WindowsGui,
            pe.PEHeaders.CorHeader is { EntryPointTokenOrRelativeVirtualAddress: not 0 });
    }
}

internal sealed record Inputs(ImageInfo Main, ImageInfo[] Libraries)
{
    internal static Inputs Resolve(Arguments options)
    {
        var main = ImageInfo.Read(options.Input);
        if (!main.Entry)
            throw new ArgumentException("Select an executable assembly with a managed entry point.");
        var images = new Dictionary<string, ImageInfo>(StringComparer.OrdinalIgnoreCase);
        var directories = new List<string> { Path.GetDirectoryName(options.Input)! };
        var pending = new Queue<ImageInfo>();
        void Add(ImageInfo item)
        {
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
                Add(ImageInfo.Read(path));
                directories.Add(Path.GetDirectoryName(path)!);
            }
        }
        // Load only explicit references and actual AssemblyRef edges. Neighboring
        // plug-ins, native libraries and unrelated executables are not roots.
        while (pending.TryDequeue(out var caller))
        {
            foreach (string name in caller.References)
            {
                if (images.ContainsKey(name)) continue;
                if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
                    throw new BadImageFormatException($"Invalid assembly name referenced by {caller.File}.");
                foreach (string dir in directories)
                {
                    string path = Path.Combine(dir, name + ".dll");
                    if (!File.Exists(path)) continue;
                    var next = ImageInfo.Read(path);
                    if (!name.Equals(next.Name, StringComparison.OrdinalIgnoreCase))
                        throw new BadImageFormatException($"'{path}' defines '{next.Name}', expected '{name}'.");
                    Add(next);
                    break;
                }
            }
        }
        return new(main, images.Values.Where(v => v != main).OrderBy(v => v.Name, StringComparer.Ordinal).ToArray());
    }

    internal void Verify()
    {
        foreach (var item in Libraries.Prepend(Main))
        {
            using var stream = File.OpenRead(item.File);
            if (Convert.ToHexString(SHA256.HashData(stream)) != item.Sha256)
                throw new IOException($"Input changed during conversion: {item.File}");
        }
    }
}
