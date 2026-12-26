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
        if (owner is "System.IO.Directory" or "System.IO.DirectoryInfo" && name is "EnumerateFiles" or "GetFiles")
        {
            bool info = owner == "System.IO.DirectoryInfo";
            int start = info ? 0 : 1;
            int count = p.Length - start;
            if (count is < 0 or > 2 || count > 0 && p[start].MetadataType != MetadataType.String ||
                count == 2 && p[start + 1].FullName != "System.IO.SearchOption") return false;
            string search = info ? (name == "EnumerateFiles" ? "EnumerateInfo" : "GetInfo") : name;
            string pattern = count > 0 ? X(start) : Temp(Core.String, c.Literal("*")).Name;
            if (count == 0) Check();
            string option = count == 2 ? X(start + 1) : "0u";
            return Return($"{c.SupportMethod("FileSearch", [], search).Name}({(info ? r : X())}, {pattern}, {option})");
        }
        switch (owner)
        {
            case "System.IO.Path" when name == "GetTempFileName":
                return Return("create_temporary(nullptr, 0)");
            case "System.IO.Path" when name == "GetRandomFileName":
                return Return("from_wide(random_filename())");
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
                    case "Exists": return Return($"file_exists({X()}, false)");
                    case "GetAttributes" when p[0].MetadataType == MetadataType.String: return Return($"file_attributes({X()})");
                    case "Create" when p.Length == 1: return Return($"{c.SupportMethod("Files", [], "Create").Name}({X()})");
                    case "OpenRead": return Return($"{c.SupportMethod("Files", [], "OpenRead").Name}({X()})");
                    case "ReadAllBytes" when p.Length == 1: return Return($"{c.SupportMethod("Files", [], "ReadBytes").Name}({X()})");
                    case "ReadAllText" when p.Length == 1: return Return($"{c.SupportMethod("Files", [], "ReadText").Name}({X()})");
                    case "ReadAllText" when p.Length == 2 && p[1].FullName == "System.Text.Encoding":
                        return Return($"{c.SupportMethod("Files", [], "ReadEncoded").Name}({X()}, {X(1)})");
                    case "WriteAllBytes" when p.Length == 2 && (p[1].IsArray || Meta.Span(p[1])):
                        return Return($"{c.SupportMethod("Files", [], p[1].IsArray ? "WriteBytes" : "WriteSpan").Name}({X()}, {X(1)})");
                    case "WriteAllText" when (p.Length == 2 || p.Length == 3 && p[2].FullName == "System.Text.Encoding") &&
                                             (p[1].MetadataType == MetadataType.String || Meta.Span(p[1])):
                        string contents = X(1);
                        if (Meta.Span(p[1]))
                        {
                            contents = Temp(Core.String, $"from_wide(wide_span(addr({contents})))").Name;
                            Check();
                        }
                        return p.Length == 2
                            ? Return($"{c.SupportMethod("Files", [], "WriteText").Name}({X()}, {contents})")
                            : Return($"{c.SupportMethod("Files", [], "WriteEncoded").Name}({X()}, {contents}, {X(2)})");
                    case "Delete": return Return($"delete_file(absolute_path({X()}))");
                    case "Move": return Return($"move_file({X()}, {X(1)}, {(a.Length == 3 ? X(2) : "false")})");
                }
                break;
            case "System.IO.Stream" when name == "CopyToAsync" && p.Length == 1:
                return Return($"{c.SupportMethod("Files", [], "CopyAsync").Name}({r}, {X()})");
            case "System.IO.RandomAccess" when name == "Read" && Meta.Span(p[1]):
                return Return($"file_read_at({X()}, addr({X(1)}), {X(2)})");
            case "System.IO.Directory":
                if (name == "CreateDirectory" && p.Length == 1)
                    return Return($"file_info({c.Describe(result).Name}, {X()}, true, true)");
                if (name == "CreateTempSubdirectory" && p.Length == 1)
                    return Return($"create_temporary({X()}, {c.Describe(result).Name})");
                if (name == "Exists") return Return($"file_exists({X()}, true)");
                if (name == "Delete" && p.Length is 1 or 2)
                    return Return($"delete_directory(absolute_path({X()}), {(p.Length == 2 ? X(1) : "false")})");
                break;
            case "System.IO.FileInfo": case "System.IO.DirectoryInfo": case "System.IO.FileSystemInfo":
                if (name == ".ctor" && create)
                    return Return($"file_info({c.Describe(env.Owner).Name}, {X()}, {(owner == "System.IO.DirectoryInfo" ? "true" : "false")}, false)");
                if (name == "get_FullName") return Return($"from_wide(resource<FileInfoData>({r})->path)");
                if (name == "get_Name") return Return($"file_info_name({r})");
                if (name == "get_Exists") return Return($"file_info_exists({r})");
                if (name == "get_Length") return Return($"file_attribute({r}, false)");
                if (name == "Delete" && p.Length == 0) return Return($"delete_info({r})");
                if (name == "Delete" && p.Length == 1 && owner == "System.IO.DirectoryInfo")
                    return Return($"delete_directory(resource<FileInfoData>({r})->path, {X()})");
                if (name == "get_LastWriteTimeUtc")
                {
                    var value = Temp(result);
                    Line($"store<uint64_t>(addr({value.Name}), file_attribute({r}, true));");
                    Check();
                    stack.Add(value);
                    return true;
                }
                break;
            case "System.MarshalByRefObject" when name == ".ctor" && !create:
            case "System.EventArgs" when name == ".ctor" && !create:
                return true;
        }
        return false;
    }
}
