using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal bool Assignable(TypeReference actual, TypeReference expected)
    {
        if (expected.FullName == "System.Object" || expected.Key() == actual.Key()) return true;
        if (actual is ArrayType a && expected is ArrayType b)
            return a.Rank == b.Rank && Category(a.ElementType) == Kind.Reference && Category(b.ElementType) == Kind.Reference &&
                Assignable(a.ElementType, b.ElementType);
        if (expected.IsArray) return false;
        if (Supertypes(actual).Contains(expected.Key())) return true;
        return Windows && expected is GenericInstanceType g && HasVariance(g) && Variant(actual, g) != null;
    }

    private readonly Dictionary<string, HashSet<string>> supertypes = new(StringComparer.Ordinal);
    private HashSet<string> Supertypes(TypeReference actual)
    {
        string key = actual.Key();
        if (supertypes.TryGetValue(key, out var known)) return known;
        var set = new HashSet<string>(StringComparer.Ordinal) { "System.Object", key };
        supertypes.Add(key, set);
        if (Windows && actual is GenericInstanceType) interfaceTypes[key] = actual;
        var binding = new Binding(actual);
        if (Base(actual) is { } parent) set.UnionWith(Supertypes(parent));
        if (actual is ArrayType { IsVector: true } array)
        {
            foreach (string name in ArrayInterfaces) set.Add(name + "<" + array.ElementType.Key() + ">");
        }
        if (!actual.IsArray)
            foreach (var i in actual.Definition().Interfaces) set.UnionWith(Supertypes(binding.Bind(i.InterfaceType)));
        return set;
    }

    internal static string Quoted(string text)
    {
        return "\"" + string.Concat(Encoding.UTF8.GetBytes(text).Select(b =>
            b >= 32 && b < 127 && b != '"' && b != '\\' && b != '?' ? ((char)b).ToString() :
                "\\" + Convert.ToString(b, 8).PadLeft(3, '0'))) + "\"";
    }

    private void WriteTypes(StringBuilder sb)
    {
        foreach (var l in layouts.Values)
        {
            sb.AppendLine($"static constexpr uint32_t {l.Name} = {l.Id}u;");
            if (Category(l.Type) == Kind.Value)
                sb.AppendLine($"struct {l.ValueName} {{ byte bytes[{l.Size}]; }};");
        }
    }

    // Metadata is indexed by a compact type id. Tables keep large applications
    // from turning type tests and GC tracing into huge switch statements.
    private void WriteDescriptors(StringBuilder sb)
    {
        var ids = layouts.ToDictionary(p => p.Key, p => p.Value.Id, StringComparer.Ordinal);
        var types = layouts.Values.ToDictionary(l => l.Type.Key(), l => l.Type, StringComparer.Ordinal);
        foreach (var l in layouts.Values)
            if (l.Type is ArrayType a && Category(a.ElementType) == Kind.Reference)
            {
                // Array covariance also applies if no other instruction needs
                // the element's concrete layout (e.g. an interface array).
                string key = a.ElementType.Key();
                if (ids.TryAdd(key, ids.Count + 1)) types.Add(key, a.ElementType);
            }
        var variants = Windows ? types.Values.Where(HasVariance)
            .ToLookup(t => ((GenericInstanceType)t).ElementType.Key()) : null;
        var arrays = types.Values.Where(t => t.IsArray).ToArray();
        var bases = new List<int>();
        var slots = new List<int>();
        sb.AppendLine("""
            struct TypeRow {
                const char* name;
                uint32_t assembly, stride, element;
                uint32_t bases_begin, bases_end, references_begin, references_end;
            };
            static const TypeRow type_rows[] = {
                {"unknown type", 0, 0, 0, 0, 0, 0, 0},
            """);
        foreach (var l in layouts.Values.OrderBy(l => l.Id))
        {
            int stride = 0, element = 0;
            var matches = Supertypes(l.Type).Where(ids.ContainsKey);
            if (l.Type is ArrayType a)
            {
                stride = l.Size;
                if (Category(a.ElementType) == Kind.Reference) element = ids[a.ElementType.Key()];
                matches = matches.Union(arrays.Where(t => Assignable(l.Type, t)).Select(t => t.Key()));
            }
            if (variants != null)
                matches = matches.Union(Views(l.Type).Keys.SelectMany(k => variants[k])
                    .Where(t => Assignable(l.Type, t)).Select(t => t.Key()));
            int firstBase = bases.Count, firstSlot = slots.Count;
            bases.AddRange(matches.Select(k => ids[k]).Order());
            slots.AddRange(l.References);
            int assembly = AssemblyId(l.Type.Definition().Module);
            sb.AppendLine($"    {{{Quoted(l.Type.FullName)}, {assembly}, {stride}, {element}, " +
                $"{firstBase}, {bases.Count}, {firstSlot}, {slots.Count}}},");
        }
        sb.AppendLine("};");
        ConstantArray(sb, "uint32_t", "base_types", bases);
        ConstantArray(sb, "uint32_t", "reference_slots", slots);
        sb.AppendLine("""
            static const TypeRow& type_row(uint32_t id) {
                return type_rows[id < sizeof(type_rows)/sizeof(type_rows[0]) ? id : 0];
            }
            WA_API const char* type_name(uint32_t id) { return type_row(id).name; }
            WA_API uint32_t assembly_id(uint32_t id) { return type_row(id).assembly; }
            WA_API bool instance(uint32_t actual, uint32_t expected) {
                const TypeRow& row = type_row(actual);
                for (uint32_t i = row.bases_begin; i != row.bases_end; ++i)
                    if (base_types[i] == expected) return true;
                return false;
            }
            WA_API bool is_array(uint32_t id) { return type_row(id).stride != 0; }
            WA_API bool array_accepts(uint32_t array_type, uint32_t actual) {
                return instance(actual, type_row(array_type).element);
            }
            WA_API void trace_object(Ref r) {
                const TypeRow& row = type_row(r->type);
                if (row.references_begin == row.references_end || r->bytes < sizeof(Ref)) return;
                const size_t stride = row.stride ? row.stride : r->bytes;
                for (size_t pos = 0; pos < r->bytes; pos += stride)
                    for (uint32_t i = row.references_begin; i != row.references_end; ++i) {
                        size_t offset = pos + reference_slots[i];
                        if (offset <= r->bytes - sizeof(Ref)) mark(load<Ref>(data(r) + offset));
                    }
            }
            """);
        if (Windows) sb.AppendLine("""
            WA_API size_t array_stride(uint32_t id) {
                uint32_t stride = type_row(id).stride;
                if (!stride) raise(E_ArgumentException);
                return stride;
            }
            """);
    }

    internal IEnumerable<(string Address, bool Interior)> Roots(string variable, TypeReference type)
    {
        switch (Category(type))
        {
            case Kind.Reference: yield return ("&" + variable, false); break;
            case Kind.Address: yield return ("&" + variable, true); break;
            case Kind.Value:
                foreach (int offset in Describe(type).Interior)
                    yield return ($"addr({variable}) + {offset}", true);
                foreach (int offset in Describe(type).References)
                    yield return ($"addr({variable}) + {offset}", false);
                break;
        }
    }

    private static void ConstantArray<T>(StringBuilder sb, string type, string name, IEnumerable<T> items, bool readOnly = true)
    {
        sb.AppendLine($"WA_API {(readOnly ? "const " : "")}{type} {name}[] = {{");
        int count = 0;
        foreach (var chunk in items.Chunk(20))
        {
            sb.AppendLine($"    {string.Join(", ", chunk)},");
            count += chunk.Length;
        }
        if (count == 0) sb.AppendLine("    0");
        sb.AppendLine("};");
    }

    private string ProgramSource(MethodPlan? main)
    {
        var sb = new StringBuilder();
        if (split)
        {
            sb.AppendLine("#define WA_PRIMARY 1");
            sb.AppendLine("#include \"program.hpp\"");
        }
        else Includes(sb);
        if (Windows && main != null)
        {
            sb.AppendLine("#include <fcntl.h>");
            sb.AppendLine("#include <io.h>");
        }
        sb.AppendLine("namespace wa {");
        if (!split)
        {
            WriteTypes(sb);
            WriteLeaves(sb);
        }
        WriteDescriptors(sb);
        WriteTypeInfo(sb);
        if (FieldsUsed) WriteFieldMetadata(sb);
        if (ArrayBoxing) WriteArrayBoxes(sb);
        if (Windows)
        {
            sb.AppendLine("const char* const method_names[] = {");
            foreach (var method in methods.Values) sb.AppendLine($"    {Quoted(method.Display)},");
            sb.AppendLine("};");
            sb.AppendLine($$"""
                #if defined(WINDAOT_DIAGNOSTICS)
                std::atomic<uint64_t> method_hits[{{methods.Count}}]{};
                bool profile_enabled = false;
                bool method_watch[{{methods.Count}}]{};
                static void start_profile() {
                    profile_enabled = GetEnvironmentVariableW(L"WINDAOT_PROFILE", nullptr, 0) != 0;
                    if (!profile_enabled) return;
                    // Opt-in progress for diagnostic builds. IDs are the zero-based
                    // method positions in windaot.json. No input is read from the observer.
                    char ids[2048];
                    DWORD length = GetEnvironmentVariableA("WINDAOT_WATCH", ids, DWORD(sizeof(ids)));
                    if (!length || length >= sizeof(ids)) return;
                    for (const char* at = ids; *at; ) {
                        char* end = nullptr;
                        unsigned long id = std::strtoul(at, &end, 10);
                        if (end == at || (*end && *end != ',')) break;
                        if (id < {{methods.Count}}u) method_watch[id] = true;
                        at = *end ? end + 1 : end;
                    }
                }
                static void report_profile() {
                    if (!profile_enabled) return;
                    for (size_t i = 0; i < {{methods.Count}}u; ++i) {
                        auto count = method_hits[i].load(std::memory_order_relaxed);
                        if (count) std::fprintf(stderr, "[WindAOT] %llu %s\n", static_cast<unsigned long long>(count), method_names[i]);
                    }
                }
                #endif
                """);
            if (Colors) WriteColors(sb);
            WriteDesktopFormatting(sb);
            WriteResourceTable(sb);
        }
        foreach (var item in literals)
        {
            sb.AppendLine($"WA_API Ref str{item.Value} = nullptr;");
            ConstantArray(sb, "uint16_t", "chars" + item.Value, item.Key.Select(c => (int)c));
        }
        foreach (var value in rva.Values) ConstantArray(sb, "byte", value.Name, value.Bytes, false);
        foreach (var g in globals.Values) sb.AppendLine($"WA_API {Storage(g.Type)} {g.Name}{{}};");
        if (!split)
            foreach (var m in methods.Values) sb.AppendLine(Prototype(m) + ";");
        foreach (var op in valueBodies) sb.AppendLine(op.Body);
        WriteDispatch(sb);
        if (Windows)
        {
            WriteSafeHandles(sb);
            WriteComContracts(sb);
            WriteCallbacks(sb);
        }
        foreach (var init in initializers.Values)
        {
            sb.AppendLine($$"""
                static Ref {{init.Name}}_failure = nullptr;
                static unsigned {{init.Name}}_state = 0;
                WA_API void {{init.Name}}() {
                    unsigned& state = {{init.Name}}_state;
                    if (state != 0) {
                        if (state == 3) error = {{init.Name}}_failure;
                        return;
                    }
                    state = 1;
                    {{init.Plan.Name}}();
                    state = error ? 3 : 2;
                    if (error) {
                        raise(E_TypeInitializationException);
                        {{init.Name}}_failure = error;
                    }
                }
                """);
        }
        if (MemberLookup) WriteMemberLookup(sb);
        sb.AppendLine("WA_API void trace_globals() {");
        if (MemberLookup) sb.AppendLine("    for (auto& member : member_rows) mark(member.cache);");
        sb.AppendLine("    for (auto obj : type_objects) mark(obj);");
        sb.AppendLine("    for (auto obj : assembly_objects) mark(obj);");
        if (Windows) sb.AppendLine("    trace_windows();");
        if (FieldsUsed) sb.AppendLine("    for (auto& field : instance_fields) mark(field.cache);");
        foreach (int n in literals.Values) sb.AppendLine($"    mark(str{n});");
        foreach (var init in initializers.Values) sb.AppendLine($"    mark({init.Name}_failure);");
        foreach (var g in globals.Values)
            foreach (var slot in Roots(g.Name, g.Type))
                sb.AppendLine($"    mark(load<Ref>({slot.Address}));");
        sb.AppendLine("}");
        if (!split)
            foreach (string body in bodies) sb.AppendLine(body);
        if (main == null)
        {
            WriteExports(sb);
            return sb.ToString();
        }
        if (Windows) sb.AppendLine(RuntimeText.WindowsExit);
        sb.AppendLine("""
            #if defined(WA_WINDOWS)
            static int run(int argc, wchar_t** argv) {
            #else
            static int run(int argc, char** argv) {
            #endif
            #if defined(WA_WINDOWS)
                ManagedExecution execution;
                // Console.Write must preserve embedded LF and CRLF verbatim.
                binary_stdout = _fileno(stdout) >= 0 && _setmode(_fileno(stdout), _O_BINARY) != -1;
                binary_stderr = _fileno(stderr) >= 0 && _setmode(_fileno(stderr), _O_BINARY) != -1;
            #if defined(WINDAOT_DIAGNOSTICS)
                SetUnhandledExceptionFilter(report_native_failure);
                start_profile();
            #endif
            #endif
                if (!check_target()) {
                    std::fputs("WindAOT: target byte order mismatch\n", stderr);
                    return 125;
                }
                int rc = 0;
            """);
        string args = "";
        if (main.Definition.HasParameters)
        {
            var array = Describe(new ArrayType(Core.String));
            sb.AppendLine($$"""
                    Ref args = new_array({{array.Name}}, argc > 0 ? uintptr_t(argc - 1) : 0, sizeof(Ref));
                    const Root entry_roots[] = { { &args, false } };
                    Frame entry_frame(entry_roots);
                    for (int i = 1; i < argc && !error; ++i) {
                        Ref s = {{(Windows ? "from_wide" : "text_from_utf8")}}(argv[i]);
                        store<Ref>(data(args) + (i - 1) * sizeof(Ref), s);
                    }
                """);
            args = "args";
        }
        string call = $"{main.Name}({args})";
        if (Category(main.Result) != Kind.Void) call = $"rc = signed_bits({call})";
        sb.AppendLine($"    if (!error) {call};");
        sb.AppendLine("""
            #if defined(WA_WINDOWS)
                if (!error) wait_for_foreground_threads();
            #endif
                if (error) {
                    std::fprintf(stderr, "Unhandled exception: %s\n", type_name(error->type));
                #if defined(WA_WINDOWS)
                    print_failure();
                #endif
                    rc = 134;
                }
            #if defined(WA_GC_STATS)
                // Report under the heap gate before shutdown collection or ExitProcess.
                report_gc_stats();
            #endif
            #if defined(WA_WINDOWS)
            #if defined(WINDAOT_DIAGNOSTICS)
                report_profile();
            #endif
                collect();
                finish_process(rc);
            #else
                sweep();
            #endif
                return rc;
            }
            } // namespace wa
            #if defined(WA_WINDOWS) && defined(WINDAOT_GUI)
            int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
                int argc = 0;
                auto argv = CommandLineToArgvW(GetCommandLineW(), &argc);
                if (!argv) return 125;
                int result = wa::run(argc, argv);
                LocalFree(argv);
                return result;
            }
            #elif defined(WA_WINDOWS)
            int wmain(int argc, wchar_t** argv) { return wa::run(argc, argv); }
            #else
            int main(int argc, char** argv) { return wa::run(argc, argv); }
            #endif
            """);
        return sb.ToString();
    }
}
