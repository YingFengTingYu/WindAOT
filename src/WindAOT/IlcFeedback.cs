using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Dn2Cpp;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace WindAOT;

// The scanner owns application admission. Lowering can request more roots,
// but no image is published until ILC has marked all requested bodies.
internal sealed class IlcFeedback(Inputs inputs, string work)
{
    private const string Header = "assembly\tmvid\tsha256\ttoken\trole\treason";
    private const string Extended = Header + "\towner\targuments";
    private readonly SortedDictionary<string, string> _roots = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, ImageInfo> _images = inputs.Libraries.Prepend(inputs.Main).ToDictionary(i => i.Mvid);

    internal int Count => _roots.Count;
    internal int Round { get; private set; }
    internal string? FileName { get; private set; }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\t", "\\t")
        .Replace("\n", "\\n").Replace("\r", "\\r");

    private void Add(string[] cells)
    {
        string key = string.Join('\t', cells[0], cells[1], cells[2], cells[3], cells[4], cells[6], cells[7]);
        _roots.TryAdd(key, string.Join('\t', cells));
    }

    // Upgrade legacy non-generic roots to the explicit owner format when
    // combining them with closed backend requests. The initial scan already
    // verified the root file and rejected open or unsupported definitions.
    private void Import(string source)
    {
        using var reader = File.OpenText(source);
        int width = reader.ReadLine() switch
        {
            Header => 6, Extended => 8,
            _ => throw new InvalidDataException("Invalid backend root file.")
        };
        Dictionary<string, string>? references = null;
        while (reader.ReadLine() is string line)
        {
            string[] cells = line.Split('\t');
            if (cells.Length != width) throw new InvalidDataException("Invalid backend root row.");
            if (width == 6)
            {
                string path = _images.TryGetValue(Guid.Parse(cells[1]), out var image) ? image.File
                    : (references ??= IlcScanner.RuntimePack(out _)).GetValueOrDefault(cells[0] + ".dll")
                        ?? throw new InvalidDataException("Unknown backend root assembly.");
                using var file = File.OpenRead(path);
                using var pe = new PEReader(file);
                var metadata = pe.GetMetadataReader();
                if (metadata.GetGuid(metadata.GetModuleDefinition().Mvid) != Guid.Parse(cells[1]))
                    throw new InvalidDataException("Backend root module changed.");
                var member = SRME.EntityHandle(Convert.ToInt32(cells[3], 16));
                string name = IlcBackendDemand.DeclaringTypeName(metadata, member);
                cells = [.. cells, "[" + cells[0] + "]" + Escape(name), ""];
            }
            Add(cells);
        }
    }

    internal string Expand(IReadOnlyList<IlcBackendDemand> pending, string? initial)
    {
        if (Round == 0 && initial is not null) Import(initial);
        int previous = Count;
        void Include(IlcBackendDemand request)
        {
            if (!_images.TryGetValue(request.Mvid, out var image) || image.Name != request.Assembly)
                throw new InvalidDataException("Cannot add a root for an unverified assembly.");
            Add([Escape(request.Assembly), request.Mvid.ToString("D"), image.Sha256.ToUpperInvariant(),
                request.Token.ToString("x8"), request.Role, Escape(request.Reason),
                Escape(request.Owner), Escape(request.Arguments)]);
        }
        foreach (var request in pending)
            if (request.Frontier)
                Include(request);
        if (Count == previous)
        {
            // A cycle may have no remaining incoming edge in a first-mark log.
            foreach (var request in pending)
            {
                Include(request);
                if (Count != previous) break;
            }
        }
        if (Count == previous)
        {
            var first = pending[0];
            throw new InvalidDataException($"ILC did not authorize {pending.Count} requested application methods. "
                + $"First was {first.Assembly}!{first.Token:x8} ({first.Reason}).");
        }
        FileName = Path.Combine(work, $"backend-{++Round}.tsv");
        using (var stream = new StreamWriter(File.Open(FileName, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false)))
        {
            stream.WriteLine(Extended);
            foreach (string row in _roots.Values)
                stream.WriteLine(row);
        }
        Console.WriteLine($"ILC: {pending.Count} pending application dependencies. "
            + $"Submitting {Count - previous} additional backend roots for scan {Round + 1}.");
        return FileName;
    }
}
