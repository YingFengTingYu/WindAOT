using System.Reflection.Metadata;
using System.Text;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // Only the final measurement pass may contribute a row. The planning
    // pass can visit specializations that never reach the generated program.
    private readonly HashSet<string> _boundaryRows = new(StringComparer.Ordinal);
    internal bool RecordingBoundaries => ReachabilityDiagnostics is not null && Phase == EmitPhase.Emission;

    internal void NoteBoundary(MethodInfo caller, string kind, string owner, string member)
    {
        if (!RecordingBoundaries) return;
        string row = Field(kind) + "\t" + Field(owner) + "\t" + Field(member) + "\t"
            + Field(caller.Module.AssemblyName) + "\t" + Field(caller.CppName);
        lock (_boundaryRows) _boundaryRows.Add(row);
    }

    private static string Field(string text) => text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    // Use the actual assemblies and emitted method instances. Never ask for a
    // new signature decode while reporting a completed reachability graph.
    internal void WriteFrameworkReport(string output, IReadOnlyList<MethodInfo> bodies)
    {
        var text = new StringBuilder();
        void Save(string name)
        {
            File.WriteAllText(Path.Combine(output, "s0-" + name + ".tsv"), text.ToString());
            text.Clear();
        }

        text.AppendLine("assembly\tversion\tmvid\tdeclaredReferences");
        foreach (var module in Modules.OrderBy(m => m.AssemblyName, StringComparer.Ordinal))
        {
            var reader = module.Reader;
            var names = new List<string>();
            foreach (var handle in reader.AssemblyReferences)
                names.Add(Field(reader.GetString(reader.GetAssemblyReference(handle).Name)));
            names.Sort(StringComparer.Ordinal);
            text.Append(Field(module.AssemblyName)).Append('\t')
                .Append(reader.GetAssemblyDefinition().Version.ToString()).Append('\t')
                .Append(reader.GetGuid(reader.GetModuleDefinition().Mvid).ToString("D")).Append('\t')
                .AppendLine(string.Join(",", names.ToArray()));
        }
        Save("assemblies");

        text.AppendLine("assembly\ttype\tmethod\ttoken\thasIL\tsymbol");
        foreach (var method in bodies.OrderBy(m => m.CppName, StringComparer.Ordinal))
        {
            text.Append(Field(method.Module.AssemblyName)).Append('\t')
                .Append(Field(method.DeclaringClass.FullName)).Append('\t')
                .Append(Field(method.Name)).Append('\t')
                .Append(SRME.GetToken(method.Handle).ToString("x8")).Append('\t')
                .Append(method.Rva != 0 ? '1' : '0').Append('\t')
                .AppendLine(Field(method.CppName));
        }
        Save("bodies");

        text.AppendLine("assembly\ttype\truntimeType");
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in Classes)
            if (type.IntrinsicCppName is string alias)
                aliases.Add(Field(type.Module.AssemblyName) + "\t" + Field(type.FullName) + "\t" + Field(alias));
        foreach (var row in aliases.OrderBy(s => s, StringComparer.Ordinal)) text.AppendLine(row);
        Save("runtime-types");

        text.AppendLine("kind\towner\tmember\tcallerAssembly\tcallerSymbol");
        foreach (var row in _boundaryRows.OrderBy(s => s, StringComparer.Ordinal)) text.AppendLine(row);
        Save("boundaries");
    }
}
