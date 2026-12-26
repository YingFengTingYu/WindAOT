using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly Dictionary<string, (int Id, ModuleDefinition Module)> assemblyIds = [];
    private bool needsResources;

    internal int AssemblyId(ModuleDefinition module)
    {
        if (!assemblyIds.TryGetValue(module.Name, out var known))
        {
            known = (assemblyIds.Count + 1, module);
            assemblyIds.Add(module.Name, known);
        }
        return known.Id;
    }
    internal string ResourceTable()
    {
        needsResources = true;
        return "embedded_resources";
    }
    private void WriteResourceTable(StringBuilder sb)
    {
        if (!needsResources) return;
        List<string> entries = [];
        foreach (var (id, module) in assemblyIds.Values)
        {
            if (module == Support || module.TypeSystem.Object.Definition().Module == module ||
                module.Assembly.Name.Name.StartsWith("System.", StringComparison.Ordinal)) continue;
            foreach (var res in module.Resources.OfType<EmbeddedResource>())
            {
                string key = "resource_" + entries.Count;
                var bytes = res.GetResourceData();
                ConstantArray(sb, "byte", key, bytes);
                entries.Add($"    {{{id}u, {WideLiteral(res.Name)}, {key}, {bytes.Length}u}},");
            }
        }
        sb.AppendLine("WA_API const EmbeddedData embedded_resources[] = {");
        foreach (string entry in entries) sb.AppendLine(entry);
        sb.AppendLine("    {0u, nullptr, nullptr, 0u}\n};");
    }
}

internal sealed partial class MethodEmitter
{
    private bool DesktopFiles(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName, r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }
        switch (owner)
        {
            case "System.Reflection.Assembly":
                switch (name)
                {
                    case "GetExecutingAssembly": case "GetEntryAssembly":
                        int id = c.AssemblyId(name == "GetEntryAssembly" ? c.Module : Method.Module);
                        return Return($"shared_instance(assembly_objects[{id}], {c.Describe(result).Name}, {id})");
                    case "GetManifestResourceNames":
                        return Return($"resource_names({r}->length, {c.ResourceTable()}, {c.Describe(result).Name})");
                    case "GetManifestResourceStream" when p.Length == 1:
                        var bytes = new ArrayType(Core.Byte);
                        var data = Temp(bytes, $"resource_bytes({r}->length, {X()}, {c.ResourceTable()}, {c.Describe(bytes).Name})");
                        Check();
                        return Return($"{c.SupportMethod("Files", [], "Embedded").Name}({data.Name})");
                }
                break;
            case "System.IO.File":
                switch (name)
                {
                    case "Exists": return Return($"file_exists({X()})");
                    case "Create" when p.Length == 1: return Return($"{c.SupportMethod("Files", [], "Create").Name}({X()})");
                    case "OpenRead": return Return($"{c.SupportMethod("Files", [], "OpenRead").Name}({X()})");
                    case "ReadAllBytes" when p.Length == 1: return Return($"{c.SupportMethod("Files", [], "ReadBytes").Name}({X()})");
                    case "ReadAllText" when p.Length == 1: return Return($"{c.SupportMethod("Files", [], "ReadText").Name}({X()})");
                    case "WriteAllBytes" when p.Length == 2 && (p[1].IsArray || Meta.Span(p[1])):
                        return Return($"{c.SupportMethod("Files", [], p[1].IsArray ? "WriteBytes" : "WriteSpan").Name}({X()}, {X(1)})");
                    case "WriteAllText" when p.Length == 2 && p[1].MetadataType == MetadataType.String:
                        return Return($"{c.SupportMethod("Files", [], "WriteText").Name}({X()}, {X(1)})");
                    case "Delete": return Return($"delete_file(wide({X()}))");
                    case "Move": return Return($"move_file({X()}, {X(1)}, {(a.Length == 3 ? X(2) : "false")})");
                }
                break;
            case "System.IO.Stream" when name == "CopyToAsync" && p.Length == 1:
                return Return($"{c.SupportMethod("Files", [], "CopyAsync").Name}({r}, {X()})");
            case "System.IO.RandomAccess" when name == "Read" && Meta.Span(p[1]):
                return Return($"file_read_at({X()}, addr({X(1)}), {X(2)})");
            case "System.IO.Directory" when name == "CreateDirectory":
                return Return($"file_info({c.Describe(result).Name}, {X()}, true)");
            case "System.IO.FileInfo": case "System.IO.DirectoryInfo": case "System.IO.FileSystemInfo":
                if (name == ".ctor" && create) return Return($"file_info({c.Describe(env.Owner).Name}, {X()}, false)");
                if (name == "get_Length") return Return($"file_attribute({r}, false)");
                if (name == "Delete") return Return($"delete_file(resource<FileInfoData>({r})->path)");
                if (name == "get_LastWriteTimeUtc")
                {
                    var value = Temp(result);
                    Line($"store<uint64_t>(addr({value.Name}), file_attribute({r}, true));");
                    Check();
                    stack.Add(value);
                    return true;
                }
                if (name == "EnumerateFiles" && p.Length == 1)
                {
                    var item = ((GenericInstanceType)result).GenericArguments[0];
                    return Return($"enumerate_files({r}, {X()}, {c.Describe(new ArrayType(item)).Name}, {c.Describe(item).Name})");
                }
                break;
            case "System.IO.TextReader" when name == "ReadLine":
                return Return($"{c.SupportMethod("Lines", [], "ReadLine").Name}({r})");
            case "System.MarshalByRefObject" when name == ".ctor" && !create:
            case "System.EventArgs" when name == ".ctor" && !create:
                return true;
        }
        return false;
    }
}
