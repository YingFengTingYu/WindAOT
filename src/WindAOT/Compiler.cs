using System.Reflection;
using System.Text;
using System.Text.Json;
using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler(ModuleDefinition module, Target target, bool trace, ModuleDefinition support)
{
    internal ModuleDefinition Module => module;
    internal ModuleDefinition Support => support;
    internal TypeSystem Core => Module.TypeSystem;
    internal Target Target => target;
    internal bool Windows { get; init; }
    internal bool CheckOnly { get; init; }
    internal int? UnitSize { get; init; }
    private readonly HashSet<string> issues = new(StringComparer.Ordinal);

    internal void Issue(string method, string issue)
    {
        if (!CheckOnly) throw new Diagnostic($"In {method}: {issue}");
        issues.Add($"{issue}\t{method}");
    }

    internal int PrintAudit()
    {
        foreach (string issue in issues.Order(StringComparer.Ordinal)) Console.WriteLine(issue);
        foreach (var group in methods.Values.GroupBy(m => m.Definition.Module.Name).OrderBy(g => g.Key))
            Console.WriteLine($"# {group.Key}: {group.Count()} methods");
        Console.WriteLine($"# {MethodCount} methods, {layouts.Count} layouts, {intrinsics.Count} intrinsics, {issues.Count} diagnostics");
        return issues.Count == 0 ? 0 : 1;
    }
    internal bool Trace => trace;
    internal int MethodCount => methods.Count;

    private static readonly string[] Errors =
    [
        "NullReferenceException", "IndexOutOfRangeException", "DivideByZeroException",
        "OverflowException", "OutOfMemoryException", "InvalidCastException", "ArrayTypeMismatchException",
        "ArgumentException", "ArgumentNullException", "ArgumentOutOfRangeException",
        "InvalidOperationException", "TypeInitializationException", "FormatException"
    ];

    private IEnumerable<string> RuntimeErrors => Windows ? Errors.Concat(new[] {
        "Text.DecoderFallbackException", "Text.EncoderFallbackException", "ObjectDisposedException", "NotSupportedException",
        "OperationCanceledException", "TimeoutException",
        "UnauthorizedAccessException", "IO.IOException", "IO.EndOfStreamException", "IO.FileNotFoundException",
        "IO.DirectoryNotFoundException", "IO.PathTooLongException"
    }) : Errors;

    private readonly Dictionary<string, MethodPlan> methods = [];
    private readonly Queue<MethodPlan> pending = [];
    private readonly Dictionary<string, (string Name, TypeReference Type)> globals = [];
    private readonly Dictionary<string, (string Name, MethodPlan Plan)> initializers = [];
    private readonly Dictionary<string, int> literals = [];
    private readonly Dictionary<string, (string Name, byte[] Bytes)> rva = [];
    private readonly List<string> bodies = [];
    private readonly SortedSet<string> intrinsics = new(StringComparer.Ordinal);
    internal void Intrinsic(MethodReference method) => intrinsics.Add(method.FullName);

    internal MethodPlan Request(MethodDefinition definition, Binding context)
    {
        if (definition.DeclaringType.Framework() && !FrameworkBody(definition.DeclaringType, definition.Name))
            throw new Diagnostic($"Unsupported framework call '{definition.FullName}'.");
        if (definition.CallingConvention == MethodCallingConvention.VarArg)
            throw new Diagnostic($"Managed varargs are unsupported: '{definition.FullName}'.");
        if (!definition.HasBody || definition.IsPInvokeImpl || definition.IsAbstract)
            throw new Diagnostic($"Method '{definition.FullName}' has no compilable IL body.");
        ValidateArguments(definition, context);
        string key = context.Owner.Key() + ":" + definition.MetadataToken.ToInt32() +
                     "<" + string.Join(",", context.MethodArgs.Select(t => t.Key())) + ">";
        if (methods.TryGetValue(key, out var plan)) return plan;
        if (key.Length > 8192 || methods.Count >= 131072)
            throw new Diagnostic($"Method specialization limit reached at '{definition.FullName}'.");
        plan = new MethodPlan(definition, context, methods.Count, $"m{methods.Count}_{Meta.SymbolPart(definition.DeclaringType.Name)}_{Meta.SymbolPart(definition.Name)}");
        methods.Add(key, plan);
        pending.Enqueue(plan);
        return plan;
    }

    private static void ValidateArguments(MethodDefinition def, Binding binding)
    {
        if (def.GenericParameters.Count != binding.MethodArgs.Length ||
            def.DeclaringType.GenericParameters.Count != ((binding.Owner as GenericInstanceType)?.GenericArguments.Count ?? 0))
            throw new Diagnostic($"Open generic call '{def.FullName}'.");
    }

    internal string? Initializer(TypeReference type)
    {
        if (type.IsArray || type.Framework() && !FrameworkIL(type)) return null;
        var cctor = type.Definition().Methods.FirstOrDefault(m => m.IsConstructor && m.IsStatic);
        if (cctor == null) return null;
        if (!initializers.TryGetValue(type.Key(), out var init))
        {
            var plan = Request(cctor, new Binding(type));
            init = ("init_" + plan.Name, plan);
            initializers.Add(type.Key(), init);
        }
        return init.Name;
    }

    internal string Global(TypeReference owner, FieldReference field, TypeReference fieldType)
    {
        var key = owner.Key() + "::" + field.Name;
        if (!globals.TryGetValue(key, out var global))
        {
            global = ($"s{globals.Count}_{Meta.SymbolPart(field.Name)}", fieldType);
            globals.Add(key, global);
            _ = Storage(fieldType);
        }
        return global.Name;
    }

    internal string Literal(string text)
    {
        if (!literals.TryGetValue(text, out int n)) literals.Add(text, n = literals.Count);
        return $"literal(str{n}, chars{n}, {text.Length}u)";
    }

    internal string Rva(FieldReference field, int width = 1)
    {
        var key = field.DeclaringType.Key() + "::" + field.Name + ":" + width;
        if (!rva.TryGetValue(key, out var x))
        {
            var bytes = field.Resolve()?.InitialValue;
            if (bytes == null || bytes.Length == 0) throw new Diagnostic($"Missing initial data for {field.FullName}.");
            if (width < 1 || bytes.Length % width != 0) throw new Diagnostic($"RVA size mismatch: {field}.");
            if (Target.BigEndian && width > 1)
            {
                bytes = bytes.ToArray();
                for (int i = 0; i < bytes.Length; i += width) Array.Reverse(bytes, i, width);
            }
            x = ($"blob{rva.Count}", bytes);
            rva.Add(key, x);
        }
        return x.Name;
    }

    internal string Prototype(MethodPlan plan, bool leaf = false)
    {
        string qualifier = leaf ? "static inline" : plan.Definition.NoInlining ? "WA_API WA_NOINLINE" : "WA_API";
        return $"{qualifier} {Cpp(plan.Result)} {(leaf ? "leaf_" : EntryConvention(plan.Definition))}{plan.Name}(" +
            string.Join(", ", plan.Arguments.Select((t, i) => $"{Storage(t)} a{i}")) + ")";
    }

    private MethodPlan Entry(string? name)
    {
        MethodDefinition? main;
        if (name == null) main = Module.EntryPoint;
        else
        {
            var candidates = Module.GetTypes().SelectMany(t => t.Methods)
                .Where(m => m.IsStatic && m.DeclaringType.FullName + "::" + m.Name == name).ToArray();
            if (candidates.Length != 1)
                throw new Diagnostic($"Expected exactly one static method '{name}', found {candidates.Length}.");
            main = candidates[0];
        }
        if (main == null) throw new Diagnostic("Missing entry point. For a library supply --entry Namespace.Type::Method.");
        if (!main.IsStatic || main.ReturnType.FullName is not ("System.Void" or "System.Int32") ||
            main.Parameters.Count > 1 || main.Parameters.Count == 1 && main.Parameters[0].ParameterType.FullName != "System.String[]")
            throw new Diagnostic($"Expected static void/int main with optional string[] args. Found {main.FullName}.");
        if (main.HasParameters) Describe(new ArrayType(Core.String));
        return Request(main, new Binding(main.DeclaringType));
    }

    internal GeneratedFiles Generate(string? entry, IReadOnlyList<string> selectors)
    {
        Describe(Core.Object);
        Describe(Core.String);
        foreach (string e in RuntimeErrors) Describe(SystemType("System." + e));
        if (entry != null && selectors.Count > 0) throw new Diagnostic("Use either --entry or --export.");
        foreach (var name in selectors) AddExport(name);
        var main = selectors.Count == 0 ? Entry(entry) : null;
        while (pending.Count > 0)
        {
            var plan = pending.Dequeue();
            try
            {
                string body = new MethodEmitter(this, plan).Emit();
                if (!CheckOnly) bodies.Add(body);
            }
            catch (Exception ex) when (ex is Diagnostic or AssemblyResolutionException or ResolutionException or OverflowException)
            {
                Issue(plan.Display, ex.Message);
            }
            if (pending.Count == 0) DiscoverOverrides();
            if (pending.Count == 0) DiscoverMembers();
            if (pending.Count == 0) DiscoverJsonWriters();
        }
        PrepareFieldMetadata();
        PrepareArrayMetadata();
        var resources = Windows && main != null ? WindowsResources.Read(Module.FileName) : null;
        if (CheckOnly) return new([], null, Module.Mvid);
        bool gui = Windows && main != null && Module.Kind == ModuleKind.Windows;
        var parts = MethodUnits(main);
        string program = ProgramSource(main);
        string manifest = JsonSerializer.Serialize(new
        {
            schema = 1,
            generatorVersion = typeof(Compiler).Assembly.GetName().Version?.ToString(),
            generatorPackageVersion = typeof(Compiler).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0],
            assembly = Module.Assembly.Name.Name,
            inputModule = Module.Mvid,
            entry = main?.Display,
            exports = exports.Select(e => new { method = e.Method.Display, symbol = e.Symbol }),
            target = new { name = Target.Name, pointerSize = Target.PointerSize, endian = Target.Endian, wideAlignment = Target.WideAlignment },
            platform = Windows ? "windows" : "portable",
            standard = "c++11",
            subsystem = main == null ? "library" : gui ? "windows" : "console",
            translationUnits = 1 + parts.Count,
            interpreter = false,
            liveProfile = Windows && main != null,
            imports = imports.Keys.Concat(windowsImports),
            methods = methods.Values.Select(m => new { method = m.Display, symbol = m.Name }),
            types = layouts.Values.Select(l => new
            {
                id = l.Id,
                type = l.Type.Key(),
                size = l.Size,
                alignment = l.Alignment,
                fields = l.Fields.Select(f => new { name = f.Key, offset = f.Value.Offset, type = f.Value.Type.Key() }),
                references = l.References
            }),
            intrinsics
        }, new JsonSerializerOptions { WriteIndented = true });
        var files = new Dictionary<string, string>()
        {
            ["program.cpp"] = program,
            ["wind_rt.hpp"] = Header(),
            ["CMakeLists.txt"] = $$"""
                cmake_minimum_required(VERSION 3.15)
                project(windaot_program LANGUAGES CXX)
                {{(main == null ? "add_library(program STATIC program.cpp)" : "add_executable(program program.cpp" + string.Concat(parts.Keys.Select(k => "\n    " + k)) + ")")}}
                {{(split ? """
                if(CMAKE_VERSION VERSION_GREATER_EQUAL 3.16)
                    target_include_directories(program PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}")
                    target_precompile_headers(program PRIVATE "<program.hpp>")
                    set_source_files_properties(program.cpp PROPERTIES SKIP_PRECOMPILE_HEADERS ON)
                endif()
                """ : "")}}
                set_target_properties(program PROPERTIES CXX_STANDARD 11 CXX_STANDARD_REQUIRED YES CXX_EXTENSIONS NO)
                option(WINDAOT_INTERIOR_RANGE "Skip interior root batches outside the managed heap" OFF)
                if(WINDAOT_INTERIOR_RANGE)
                    target_compile_definitions(program PRIVATE WINDAOT_INTERIOR_RANGE=1)
                endif()
                option(WINDAOT_SMALL_POOL "Reuse up to 512 KiB of small managed objects (disabled with ASan)" {{(Windows ? "ON" : "OFF")}})
                if(WINDAOT_SMALL_POOL)
                    target_compile_definitions(program PRIVATE WINDAOT_SMALL_POOL=1)
                else()
                    target_compile_definitions(program PRIVATE WINDAOT_SMALL_POOL=0)
                endif()
                {{(main != null ? """
                option(WINDAOT_GC_STATS "Report managed heap and GC statistics on stderr" OFF)
                if(WINDAOT_GC_STATS)
                    target_compile_definitions(program PRIVATE WINDAOT_GC_STATS=1)
                endif()
                """ : "")}}
                {{(Windows ? "target_link_libraries(program PRIVATE ole32 oleaut32 user32 advapi32 shell32 shlwapi xmllite bcrypt uuid urlmon winhttp)" : "")}}
                {{(Windows ? """
                option(WINDAOT_DIAGNOSTICS "Enable native crash reporting and optional call counts" OFF)
                if(WINDAOT_DIAGNOSTICS)
                    target_compile_definitions(program PRIVATE WINDAOT_DIAGNOSTICS)
                endif()
                """ : "")}}
                {{(Windows && main != null ? "option(WINDAOT_GUI \"Use the Windows GUI subsystem\" " + (gui ? "ON" : "OFF") + ")\n" + """
                if(WINDAOT_GUI)
                    set_property(TARGET program PROPERTY WIN32_EXECUTABLE TRUE)
                    target_compile_definitions(program PRIVATE WINDAOT_GUI)
                endif()
                if(MINGW)
                    target_link_options(program PRIVATE -municode -Wl,--stack,33554432 -static)
                    if(CMAKE_CXX_COMPILER_ID STREQUAL "GNU")
                        target_compile_options(program PRIVATE -Wa,-mbig-obj)
                    endif()
                endif()
                """ : "")}}
                if(MSVC)
                    target_compile_options(program PRIVATE /fp:precise /GR- /bigobj /utf-8{{(split ? " /MP3" : "")}})
                    {{(Windows ? "set_property(TARGET program PROPERTY MSVC_RUNTIME_LIBRARY \"MultiThreaded$<$<CONFIG:Debug>:Debug>\")" : "")}}
                    {{(Windows && main != null ? "target_link_options(program PRIVATE /STACK:33554432 /INCREMENTAL:NO)" : "")}}
                elseif(CMAKE_CXX_COMPILER_ID MATCHES "GNU|Clang")
                    target_compile_options(program PRIVATE {{(Windows ? "" : "-fno-exceptions ")}}-fno-rtti -ffp-contract=off)
                endif()
                """ + "\n",
            ["windaot.json"] = manifest + "\n"
        };
        if (split)
        {
            files.Add("program.hpp", SharedDeclarations());
            foreach (var part in parts) files.Add(part.Key, part.Value);
        }
        if (Windows || methods.Values.Any(m => m.Definition.DeclaringType.Framework()))
        {
            using var stream = typeof(Compiler).Assembly.GetManifestResourceStream("WindAOT.DotNetLicense")!;
            using var reader = new StreamReader(stream);
            files.Add("DOTNET-LICENSE.txt", reader.ReadToEnd());
        }
        if (main == null) files.Add("windaot.h", ExportsHeader());
        if (imports.Count != 0) files.Add("windaot_imports.h", ImportHeader());
        if (resources != null) files["CMakeLists.txt"] += resources.CMake;
        return new(files, resources, Module.Mvid);
    }

    private string Header()
    {
        var sb = new StringBuilder();
        if (Windows) sb.AppendLine(RuntimeText.WindowsHeaders);
        sb.AppendLine("""
            // Generated by WindAOT. Requires C++11. No managed runtime or input assemblies needed.
            #pragma once
            #if !defined(_MSC_VER) && __cplusplus < 201103L
            #error "WindAOT requires a C++11 compiler"
            #endif
            #include <initializer_list>
            #include <algorithm>
            #include <atomic>
            #include <cstdint>
            #include <cstddef>
            #include <cstdio>
            #include <cstdlib>
            #include <cstring>
            #include <cmath>
            #include <climits>
            #include <new>
            #include <type_traits>
            #include <limits>
            #if defined(_MSC_VER)
            #define WA_NOINLINE __declspec(noinline)
            #elif defined(__GNUC__) || defined(__clang__)
            #define WA_NOINLINE __attribute__((__noinline__))
            #else
            #define WA_NOINLINE
            #endif
            #if defined(_MSC_VER) && defined(_M_X64) && !defined(_M_ARM64EC) && !defined(WINDAOT_PORTABLE_MATH)
            #include <intrin.h>
            #if _MSC_VER >= 1920 && !defined(__clang__)
            #include <immintrin.h>
            #endif
            #define WA_X64_MATH 1
            #elif defined(__SIZEOF_INT128__) && !defined(WINDAOT_PORTABLE_MATH)
            #define WA_INT128_MATH 1
            #endif
            #if defined(WINDAOT_GC_STATS) && WINDAOT_GC_STATS
            #define WA_GC_STATS 1
            #include <chrono>
            #endif
            namespace wa {
            using std::size_t;
            static_assert(CHAR_BIT == 8 && sizeof(float) == 4 && sizeof(double) == 8, "Unsupported representation");
            static_assert(std::numeric_limits<float>::is_iec559 && std::numeric_limits<double>::is_iec559, "IEEE 754 required");
            """);
        sb.AppendLine($"static_assert(sizeof(void*) == {Target.PointerSize}, \"Wrong pointer width for {Target.Name}\");");
        sb.AppendLine($"static constexpr bool target_little_endian = {(Target.BigEndian ? "false" : "true")};");
        sb.AppendLine($"static constexpr uint32_t string_type = {Describe(Core.String).Id};");
        foreach (string e in RuntimeErrors)
            sb.AppendLine($"static constexpr uint32_t E_{e.Split('.').Last()} = {Describe(SystemType("System." + e)).Id};");
        sb.AppendLine(split ? SharedLinkage : LocalLinkage);
        if (CountThreadAllocations) sb.AppendLine("#define WA_COUNT_THREAD_ALLOCATIONS 1");
        if (CountTotalAllocations) sb.AppendLine("#define WA_COUNT_TOTAL_ALLOCATIONS 1");
        sb.AppendLine(RuntimeText.Heap);
        sb.AppendLine(RuntimeText.Numeric);
        if (layouts.ContainsKey("System.Int128") || layouts.ContainsKey("System.UInt128"))
            sb.AppendLine(RuntimeText.WideMath);
        sb.AppendLine(RuntimeText.Strings);
        sb.AppendLine(RuntimeText.Buffers);
        sb.AppendLine(RuntimeText.Collections);
        sb.AppendLine(RuntimeText.Formatting);
        sb.AppendLine(RuntimeText.CoreOps);
        if (Windows)
        {
            sb.AppendLine(RuntimeText.Windows);
            sb.AppendLine(RuntimeText.DesktopTrace);
            sb.AppendLine(RuntimeText.WindowsThreads);
            sb.AppendLine(RuntimeText.DesktopText);
            sb.AppendLine(RuntimeText.DesktopNumbers);
            sb.AppendLine(RuntimeText.DesktopPaths);
            sb.AppendLine(RuntimeText.DesktopNative);
            sb.AppendLine(RuntimeText.DesktopHandles);
            sb.AppendLine(RuntimeText.DesktopFiles);
            sb.AppendLine(RuntimeText.DesktopXml);
            sb.AppendLine(RuntimeText.DesktopPlatform);
            sb.AppendLine(RuntimeText.DesktopUri);
            sb.AppendLine(RuntimeText.DesktopSockets);
            sb.AppendLine(RuntimeText.DesktopPatterns);
            sb.AppendLine(RuntimeText.DesktopCom);
            sb.AppendLine(RuntimeText.DesktopHash);
        }
        sb.AppendLine("} // namespace wa");
        return sb.ToString();
    }
}
