using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace WindAOT.Evaluation.Mstat;

internal static class Program
{
    private const string Columns = "kind\ttoken\tassembly\tdefinition\towner\tname\tarity\targuments\tsignature\tdisplay\tcanonical\tbytes\tgc\teh\trelatedToken\tsymbol\tflags\theader\trelatedOwner";

    private static string Token(EntityHandle h) => h.IsNil ? "" : $"0x{MetadataTokens.GetToken(h):x8}";
    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
    private static string Form(Canon canon) => canon switch
    {
        Canon.None => "none", Canon.Specific => "specific", Canon.Universal => "universal", _ => "mixed"
    };

    private readonly record struct MemberKey(string Type, string Name, int? Arity,
        string? Arguments, string Header, string Signature)
    {
        public MemberKey(Row row) : this(row.Owner!.Full, row.Name!, row.Arity,
            row.Arguments, row.Header!, row.Signature!) { }
    }

    private static void Observe<T>(Dictionary<T, EntityHandle> keys, T key, EntityHandle handle) where T : notnull
    {
        if (!keys.TryAdd(key, handle) && keys[key] != handle)
            keys[key] = default;
    }

    private static void Write(Mstat input, string destination)
    {
        // Mark every colliding display, including its first occurrence. Do not
        // deduplicate report rows, even when the metadata reference is reused.
        var displays = new Dictionary<string, EntityHandle>();
        var symbols = new Dictionary<string, EntityHandle>();
        var counts = new Dictionary<string, (int Count, long Bytes)>();
        input.Read(row =>
        {
            if (row.Display != null) Observe(displays, row.Display, row.Token);
            if (row.Kind == "method" && !symbols.TryAdd(row.Symbol!, row.Token))
                symbols[row.Symbol!] = default;
            var previous = counts.GetValueOrDefault(row.Kind);
            counts[row.Kind] = (previous.Count + 1, previous.Bytes + row.Bytes.GetValueOrDefault());
        });

        // Compiler-generated thunks can even have identical full signatures.
        // Only retain keys for colliding labels, not all parameter lists.
        var signatures = new Dictionary<MemberKey, EntityHandle>();
        if (displays.ContainsValue(default))
        {
            input.Read(row =>
            {
                if (row.Signature != null && displays[row.Display!].IsNil)
                    Observe(signatures, new MemberKey(row), row.Token);
            });
        }

        using var output = new StreamWriter(destination == "-" ? Console.OpenStandardOutput() :
            new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None),
            new UTF8Encoding(false), 65536) { NewLine = "\n" };
        output.WriteLine(Columns);
        input.Read(row =>
        {
            string? assembly = row.Assembly ?? row.Owner?.Assembly;
            List<string> flags = [];
            if (assembly != null && input.AmbiguousAssemblies.Contains(assembly)) flags.Add("ambiguous-assembly");
            if (row.Display != null && displays[row.Display].IsNil)
            {
                flags.Add("ambiguous-display");
                if (row.Signature != null && signatures[new MemberKey(row)].IsNil)
                    flags.Add("ambiguous-signature");
            }
            if (row.Kind == "method" && symbols[row.Symbol!].IsNil) flags.Add("duplicate-symbol");
            if (row.Kind == "alias")
            {
                flags.Add("target-symbol");
                if (!symbols.TryGetValue(row.Symbol!, out var target) || target != row.Related)
                    flags.Add("unresolved-target");
            }
            if (row.Kind is "resource" or "field" or "frozen") flags.Add("included-in-blobs");
            string?[] values = [row.Kind, Token(row.Token), assembly, row.Owner?.Definition, row.Owner?.Full,
                row.Name, row.Arity?.ToString(), row.Arguments, row.Signature, row.Display, Form(row.Canon),
                row.Bytes?.ToString(), row.Gc?.ToString(), row.Eh?.ToString(), Token(row.Related), row.Symbol,
                string.Join(',', flags), row.Header, row.RelatedOwner];
            output.WriteLine(string.Join('\t', values.Select(v => v == null ? "" : Escape(v))));
        });
        output.Flush();
        foreach (var (kind, total) in counts)
            Console.Error.WriteLine($"{kind}\t{total.Count}\t{total.Bytes}");
    }

    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: MstatReader <input.mstat> <new-output.tsv | ->");
            return args is ["--help"] ? 0 : 2;
        }
        try
        {
            using var stream = File.OpenRead(args[0]);
            using var pe = new PEReader(stream);
            Write(new Mstat(pe), args[1]);
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or BadImageFormatException
            or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"MstatReader: {e.Message}");
            return 1;
        }
    }
}
