using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace WindAOT;

/// <summary>A reproducible CMake project for the two Windows ABIs.</summary>
internal static class WindowsProject
{
    // Pin timestamps and sort entries. Neither the machine's time zone nor a
    // checkout's file timestamps should change a project archive.
    private static readonly DateTimeOffset Stamp = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    internal static void Write(string destination, string name, IEnumerable<string> content,
        bool force, Func<string, GeneratedFiles> compile)
    {
        if (!destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new Diagnostic("--windows-project expects the path of a .zip archive.");
        if (!force && File.Exists(destination))
            throw new Diagnostic($"Refusing to replace '{destination}'. Choose another archive or pass --force.");
        if (Directory.Exists(destination)) throw new Diagnostic($"'{destination}' is a directory.");
        var assets = Assets(content, destination);
        string folder = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, $".windaot-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var checksums = new StringBuilder();
                byte[] buffer = new byte[65536];
                void Add(string path, Stream source)
                {
                    var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
                    entry.LastWriteTime = Stamp;
                    using var sink = entry.Open();
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    int read;
                    while ((read = source.Read(buffer)) != 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        sink.Write(buffer, 0, read);
                    }
                    checksums.Append(Convert.ToHexStringLower(hash.GetHashAndReset())).Append("  ").Append(path).Append('\n');
                }
                void AddBytes(string path, byte[] bytes)
                {
                    using var reader = new MemoryStream(bytes, writable: false);
                    Add(path, reader);
                }
                Guid? inputModule = null;
                void Generate(string target)
                {
                    var result = compile(target);
                    inputModule ??= result.InputModule;
                    if (inputModule.Value != result.InputModule)
                        throw new Diagnostic("The input module changed while generating the two architectures.");
                    var files = Output.Encode(result, out _);
                    foreach (var file in files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                        AddBytes(target + "/" + file.Key, file.Value);
                }

                // Only conventional filenames are embedded into CMake syntax.
                // A user-supplied path never becomes an executable statement.
                string exe = SafeName(name) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
                    ? name : "program";
                if (assets.ContainsKey(exe + ".exe")) throw new Diagnostic("Content folder collides with the executable.");
                AddBytes("CMakeLists.txt", Text(CMake.Replace("@PROGRAM@", exe, StringComparison.Ordinal)));
                AddBytes("BUILD.md", Text(Build.Replace("@PROGRAM@", exe, StringComparison.Ordinal)));
                Generate("x64");
                Generate("x86");
                foreach (var asset in assets)
                {
                    if (asset.Value == null)
                    {
                        zip.CreateEntry("content/" + asset.Key + "/").LastWriteTime = Stamp;
                        continue;
                    }
                    using var reader = File.OpenRead(asset.Value);
                    Add("content/" + asset.Key, reader);
                }
                var sums = zip.CreateEntry("SHA256SUMS");
                sums.LastWriteTime = Stamp;
                using var writer = sums.Open();
                writer.Write(Encoding.UTF8.GetBytes(checksums.ToString()));
            }
            File.Move(temp, destination, force);
        }
        finally { File.Delete(temp); }
    }

    private static byte[] Text(string value) => Encoding.UTF8.GetBytes(value.ReplaceLineEndings("\n") + "\n");

    private static bool SafeName(string name)
    {
        if (name.Length == 0 || name[^1] is ' ' or '.' || name.Any(c => c < 32 || "<>:\"/\\|?*".Contains(c)))
            return false;
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL") &&
               !(stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "123456789¹²³".Contains(stem[3]));
    }

    private static SortedDictionary<string, string?> Assets(IEnumerable<string> folders, string output)
    {
        // Content is explicit. Don't follow junctions, and reject names that
        // would collide when extracting an archive built on a case-sensitive OS.
        var tree = new SortedDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Add(FileSystemInfo node, string path)
        {
            if (!SafeName(node.Name)) throw new Diagnostic($"Not a Windows filename: '{node.Name}'.");
            if ((node.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new Diagnostic($"--content does not follow links: '{node.FullName}'.");
            if (!tree.TryAdd(path, node is FileInfo ? node.FullName : null))
                throw new Diagnostic($"Duplicate content name: '{path}'.");
            if (node is DirectoryInfo dir)
                foreach (var child in dir.EnumerateFileSystemInfos()) Add(child, path + "/" + child.Name);
        }
        foreach (string folder in folders)
        {
            var dir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(folder));
            if (!dir.Exists || dir.Parent == null) throw new Diagnostic($"Expected a content directory: '{folder}'.");
            if (output.StartsWith(dir.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new Diagnostic("The project archive must be outside its content folders.");
            if (dir.Name.Equals("DOTNET-LICENSE.txt", StringComparison.OrdinalIgnoreCase))
                throw new Diagnostic("Reserved content name: DOTNET-LICENSE.txt.");
            Add(dir, dir.Name);
        }
        return tree;
    }

    private const string CMake = """
        cmake_minimum_required(VERSION 3.15)
        project(WindAOT_App LANGUAGES CXX)
        if(NOT WIN32 OR MSVC_CXX_ARCHITECTURE_ID MATCHES "ARM" OR CMAKE_CXX_COMPILER_TARGET MATCHES "^(arm|aarch)")
            message(FATAL_ERROR "Select a Windows x86 or x64 C++ toolchain.")
        endif()
        if(CMAKE_SIZEOF_VOID_P EQUAL 8)
            set(abi x64)
        elseif(CMAKE_SIZEOF_VOID_P EQUAL 4)
            set(abi x86)
        else()
            message(FATAL_ERROR "Unsupported Windows pointer size.")
        endif()
        set(CMAKE_RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin")
        add_subdirectory(${abi})
        set_target_properties(program PROPERTIES OUTPUT_NAME "@PROGRAM@")
        set(deploy)
        if(IS_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}/content")
            list(APPEND deploy COMMAND "${CMAKE_COMMAND}" -E copy_directory
                 "${CMAKE_CURRENT_SOURCE_DIR}/content" "$<TARGET_FILE_DIR:program>")
        endif()
        set(license "${CMAKE_CURRENT_SOURCE_DIR}/${abi}/DOTNET-LICENSE.txt")
        if(EXISTS "${license}")
            list(APPEND deploy COMMAND "${CMAKE_COMMAND}" -E copy_if_different
                 "${license}" "$<TARGET_FILE_DIR:program>")
        endif()
        add_custom_target(app ALL ${deploy} DEPENDS program VERBATIM)
        if(MSVC)
            set_property(DIRECTORY PROPERTY VS_STARTUP_PROJECT program)
            set_property(TARGET program PROPERTY VS_DEBUGGER_WORKING_DIRECTORY "$<TARGET_FILE_DIR:program>")
        endif()
        """;

    private const string Build = """
        # @PROGRAM@ for Windows

        From the extracted project folder, use Visual Studio with C++ desktop tools and CMake.

        ```powershell
        cmake -S . -B build-x64 -A x64
        cmake --build build-x64 --config Release --target app
        cmake -S . -B build-x86 -A Win32
        cmake --build build-x86 --config Release --target app
        ```

        The `app` target places `@PROGRAM@.exe`, any supplied content and the applicable
        framework license in the selected build folder under `bin/Release`. Keep that
        directory together. With a single-configuration generator, use `bin` instead.

        Each architecture has its own C++11 sources and `windaot.json`. When present,
        `application.res` contains the original icons, version or manifest. The build does
        not need WindAOT, the original IL assemblies or a .NET runtime. Any native
        dependencies of the application must still be available on the target machine.
        `SHA256SUMS` records the source and content files in the archive.
        """;
}
