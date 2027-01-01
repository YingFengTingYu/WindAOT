using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace WindAOT;

internal sealed class ProjectFiles
{
    private readonly record struct Source(string? FileName, ZipArchiveEntry? Entry, string? Expected = null)
    {
        internal Stream Open() => Entry?.Open() ?? File.OpenRead(FileName!);
    }

    private readonly Dictionary<string, Source> files = new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<string> Runfiles => files.Keys.Where(path => path.StartsWith("runfiles/", StringComparison.Ordinal))
        .Select(path => path["runfiles/".Length..]);

    internal void AddPackNotices(IEnumerable<RuntimePack> packs, string runfiles)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pack in packs)
        foreach (string path in pack.NativeNotices())
        {
            using var stream = File.OpenRead(path);
            string digest = Convert.ToHexString(SHA256.HashData(stream));
            if (pack.Bundled && pack.AssetHash(path) != digest)
                throw new IOException($"Runtime notice changed during conversion: {path}");
            if (seen.Add(digest))
                Add(path, $"{runfiles}/licenses/dotnet/{pack.Version}/{pack.Rid}/{Path.GetFileName(path)}", digest);
        }
    }

    internal void AddRuntime(ZipArchive? runtime, bool invariantGlobalization, string runfiles = "runfiles")
    {
        if (runtime == null)
            Add(Path.Combine(AppContext.BaseDirectory, "windaot-runtime"), "native");
        else
        {
            foreach (var entry in runtime.Entries)
            {
                if (entry.Name.Length == 0) continue;
                string path = entry.FullName.Replace('\\', '/');
                if (path.IndexOfAny([':', '\r', '\n', '\0']) >= 0 || path.Split('/').Any(part => part is "" or "." or ".."))
                    throw new InvalidDataException($"Invalid runtime entry: {path}");
                files.Add("native/" + path, new Source(null, entry));
            }
        }
        if (!files.ContainsKey("native/runtime/CMakeLists.txt") ||
            !files.ContainsKey("native/runtime/core/dn2cpp_core.h") ||
            !files.ContainsKey("native/runtime/core/dn2cpp_thread_local.h") ||
            !files.ContainsKey("native/runtime/core/dn2cpp_atomic_word.h") ||
            !files.ContainsKey("native/runtime/core/platform/android/dn2cpp_android_jni.h") ||
            !files.ContainsKey("native/runtime/core/platform/android/dn2cpp_android_surface.h") ||
            !files.ContainsKey("native/runtime/core/platform/posix/dn2cpp_posix_signals.h") ||
            !files.ContainsKey("native/runtime/core/platform/posix/dn2cpp_android_aligned.h") ||
            !files.ContainsKey("native/LICENSE") ||
            files.Keys.Any(p => Path.GetFileName(p).StartsWith("dn2cpp_interp", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The AOT runtime package is incomplete or contains interpreter sources.");

        if (invariantGlobalization)
        {
            // Filter both the unpacked development runtime and the release ZIP.
            // Unicode property/casing data is still required in invariant mode.
            files.Remove("native/runtime/core/intrinsics/dn2cpp_icu_locale.cpp");
            files.Remove("native/runtime/core/intrinsics/dn2cpp_android_globalization.h");
            files.Remove("native/runtime/core/intrinsics/dn2cpp_convert_dates.inc");
            files.Remove("native/runtime/core/platform/dn2cpp_icu_locale.h");
            foreach (string name in new[] { "table", "identifiers", "language_codes", "fallback",
                "numbering", "numbering_windows", "numbering_linux" })
                files.Remove($"native/runtime/core/intrinsics/dn2cpp_culture_{name}.inc");
        }

        string folder = runfiles + "/licenses/";
        foreach (var (path, source) in files.ToArray())
        {
            string name = Path.GetFileName(path);
            if (path == "native/LICENSE")
                files.Add(folder + "dn2cpp.txt", source);
            else if (path.StartsWith("native/notices/", StringComparison.Ordinal))
                files.Add(folder + name, source);
            else if (path.StartsWith("native/third_party/", StringComparison.Ordinal) &&
                (name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) ||
                 name.StartsWith("COPYING", StringComparison.OrdinalIgnoreCase) ||
                 name.Contains("NOTICE", StringComparison.OrdinalIgnoreCase)))
                files.Add(folder + path["native/third_party/".Length..], source);
        }
    }

    internal void Add(string source, string relative, string? expected = null)
    {
        string name = relative.Replace(Path.DirectorySeparatorChar, '/');
        if (name.IndexOfAny(['\n', '\r', '\\']) >= 0)
            throw new InvalidDataException($"Cannot encode filename: {name}");
        var flags = File.GetAttributes(source);
        if ((flags & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Cannot package a link or reparse point: {source}");
        if ((flags & FileAttributes.Directory) == 0)
        {
            if (!files.TryAdd(name, new Source(source, null, expected))) throw new IOException($"Duplicate project file: {name}");
            return;
        }
        if (expected != null) throw new IOException($"Expected a runtime asset, got a directory: {source}");
        foreach (string child in Directory.EnumerateFileSystemEntries(source))
            Add(child, Path.Combine(name, Path.GetFileName(child)));
    }

    internal void Write(string folder, string? archive, int jobs = 1)
    {
        using var zip = archive == null ? null : ZipFile.Open(archive, ZipArchiveMode.Create);
        Stream Create(string name, string? original)
        {
            if (zip != null)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                return entry.Open();
            }
            string path = Path.GetFullPath(name, folder);
            // The generator already wrote these files into the staging tree.
            if (path == original) return Stream.Null;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }

        var names = files.Keys.Order(StringComparer.Ordinal).ToArray();
        var checksums = new string[names.Length];
        // A ZipArchive shares its stream across entries on both input and
        // output. Only independent files in the staging tree can run in parallel.
        int workers = zip == null && files.Values.All(s => s.Entry == null)
            ? Math.Min(jobs, Math.Min(names.Length, Environment.ProcessorCount)) : 1;
        void Copy(int worker)
        {
            byte[] buffer = new byte[128 * 1024];
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int i = worker; i < names.Length; i += workers)
            {
                var source = files[names[i]];
                using var input = source.Open();
                using var output = Create(names[i], source.FileName);
                int n;
                while ((n = input.Read(buffer)) > 0)
                {
                    hash.AppendData(buffer, 0, n);
                    output.Write(buffer, 0, n);
                }
                string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (source.Expected != null && !actual.Equals(source.Expected, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"Runtime asset changed while exporting: {source.FileName}");
                checksums[i] = actual;
            }
        }
        if (workers <= 1)
            Copy(0);
        else
        {
            try { Parallel.For(0, workers, Copy); }
            catch (AggregateException errors)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors.Flatten().InnerExceptions[0]).Throw();
            }
        }
        var sums = new StringBuilder();
        for (int i = 0; i < names.Length; i++)
            sums.Append(checksums[i]).Append("  ").Append(names[i]).Append('\n');
        using var manifest = Create("SHA256SUMS", null);
        manifest.Write(Encoding.UTF8.GetBytes(sums.ToString()));
    }
}
