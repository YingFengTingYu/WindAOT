using System.IO.Compression;
using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

internal static class Project
{
    internal static string ApplicationName(string input)
    {
        string app = Path.GetFileNameWithoutExtension(input);
        return app.Length == 0 || app.All(c => c == '.') ||
            !app.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') ? "program" : app;
    }

    internal static void Write(string folder, Inputs inputs, Arguments options, string? runtimePackVersion, string? archive)
    {
        string local = AppContext.BaseDirectory;
        string generated = Path.Combine(folder, "generated");
        var files = new ProjectFiles();
        if (!File.Exists(Path.Combine(generated, "generated.cpp")) || !File.Exists(Path.Combine(generated, "generated.h")))
            throw new InvalidDataException("Missing generated C++ source.");
        if (Directory.EnumerateFiles(generated, "*", SearchOption.AllDirectories).Any(f =>
            Path.GetExtension(f).Equals(".dll", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Unexpected managed intermediate in the native output.");
        string payload = Path.Combine(local, "windaot-runtime.zip");
        bool shared = options.Android != null && options.Sdk == null;
        using var runtime = !shared && File.Exists(payload) ? ZipFile.OpenRead(payload) : null;
        if (!shared) files.AddRuntime(runtime, options.InvariantGlobalization);
        var globalization = options.InvariantGlobalization || options.Profile.System != Dn2Cpp.TargetSystem.Android
            ? null : inputs.Framework;
        if (globalization != null)
        {
            files.Add(globalization.GlobalizationLibrary, "pal/libSystem.Globalization.Native.so", globalization.GlobalizationHash);
        }
        string cryptoHash = "", javaHash = "";
        string imports = Path.Combine(generated, "android-crypto-imports.txt");
        if (options.Sdk == null && options.Profile.System == TargetSystem.Android &&
            File.Exists(imports) && File.ReadLines(imports).Any())
        {
            string so = inputs.Framework.AndroidCryptoAsset(AndroidPackPal.CryptoLibrary);
            string jar = inputs.Framework.AndroidCryptoAsset(AndroidPackPal.CryptoJar);
            cryptoHash = inputs.Framework.AssetHash(so).ToLowerInvariant();
            javaHash = inputs.Framework.AssetHash(jar).ToLowerInvariant();
            files.Add(so, "pal/" + AndroidPackPal.CryptoLibrary, cryptoHash);
            files.Add(jar, "pal/" + AndroidPackPal.CryptoJar, javaHash);
        }
        if (options.Profile.System == TargetSystem.Linux || options.Profile.IsApple)
            foreach (string file in inputs.Framework.NativeLibraries)
                files.Add(file, "pal/" + Path.GetFileName(file), inputs.Framework.AssetHash(file));
        if (!shared && (options.Profile.IsApple || globalization != null || options.LegacyAndroid || options.Profile.UsesPrivateAndroidPack ||
            inputs.Framework.Bundled))
            files.AddPackNotices([inputs.Framework], "runfiles");

        var content = new List<string>();
        foreach (var entry in options.Content)
        {
            string item = Path.TrimEndingDirectorySeparator(entry);
            string name = Path.GetFileName(item);
            if (name.Length == 0 || name.Equals("licenses", StringComparison.OrdinalIgnoreCase) ||
                content.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new IOException($"Content requires a distinct top-level name: {item}");
            if (!shared) files.Add(item, "runfiles/" + name);
            content.Add(name);
        }
        var resources = options.Platform == "windows" && options.WindowsApp == null ? WindowsResources.Read(inputs.Main.File) : null;
        if (resources != null)
            File.WriteAllBytes(Path.Combine(folder, WindowsResources.FileName), resources.Data);

        string app = ApplicationName(inputs.Main.File);
        if (options.WindowsApp is { } windows)
        {
            windows.Write(folder, app, options.Target);
            windows.Source?.AddFiles(files);
            files.Add(Path.Combine(local, "templates", "windows"), "windows");
        }
        options.Apple?.Write(folder, files, options, app);
        string binary = options.Apple is { Library: true } library ? "lib" + app + (library.Product == "static" ? ".a" : ".dylib")
            : app + (options.WindowsDll ? ".dll" : options.Platform == "windows" ? ".exe" : "");
        if (content.Any(s => string.Equals(s, binary, StringComparison.OrdinalIgnoreCase)))
            throw new IOException(options.WindowsDll ? "Content basename conflicts with the native DLL."
                : "Content basename conflicts with the native executable.");
        string template = File.ReadAllText(Path.Combine(local, "templates", "CMakeLists.txt"));
        string project = template.Replace("@APP_NAME@", app).Replace("@PLATFORM@", options.Platform)
            .Replace("@RUNTIME_ROOT@", shared ? ".." : "native")
            .Replace("@ABI@", options.Profile.Abi).Replace("@LIBC@", options.Profile.Libc).Replace("@MIN_OS@", options.Profile.MinOS ?? "")
            .Replace("@PHONE_STREAM_SOCKET@", options.PhoneStreamSocket ? "ON" : "OFF")
            .Replace("@WINDOWS_MODEL@", options.WindowsApp == null ? "" : options.Profile.Windows!.Model)
            .Replace("@CUSTOM_NATIVE_MAIN@", options.WindowsLibrary ? "shared" : options.CustomNativeMain ?? "")
            .Replace("@WINDOWS_SDK@", options.Profile.Windows?.Sdk ?? "")
            .Replace("@WINDOWS_TOOLSET@", options.Profile.Windows?.Toolset ?? "")
            .Replace("@WINDOWS_PE@", options.Profile.Windows?.Subsystem ?? "")
            .Replace("@CPU@", options.Target).Replace("@GUI@", inputs.Main.Gui ? "ON" : "OFF")
            .Replace("@C_LONG_BITS@", options.Profile.CLongBits!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("@INVARIANT_GLOBALIZATION@", options.InvariantGlobalization ? "ON" : "OFF")
            .Replace("@PORTABLE_HTTP@", options.FrameworkHttp ? "OFF" : "ON")
            .Replace("@CRYPTO_BACKEND@", options.CryptoBackend)
            .Replace("@TLS_PROVIDER@", options.Tls.NativeTls())
            .Replace("@CHAIN_PROVIDER@", options.Chain.NativeTls())
            .Replace("@OPENSSL_PAL_SHA256@", options.Crypto == Dn2Cpp.CryptoProvider.OpenSsl
                ? inputs.Framework.OpenSslLibrarySha256! : "")
            .Replace("@ANDROID_GLOBALIZATION_SHA256@", globalization?.GlobalizationHash.ToLowerInvariant() ?? "")
            .Replace("@ANDROID_CRYPTO_SHA256@", cryptoHash)
            .Replace("@ANDROID_CRYPTO_JAR_SHA256@", javaHash)
            .Replace("@ANDROID_LIBRARY@", options.AndroidLibrary ?? "")
            .Replace("@ANDROID_LEGACY@", options.LegacyAndroid ? "ON" : "OFF")
            .Replace("@ANDROID_WINDOW@", options.AndroidWindow ? "ON" : "OFF")
            .Replace("@PREDEFINED_CULTURES_ONLY@", options.PredefinedCulturesOnly ? "ON" : "OFF")
            .Replace("@WIN_RESOURCES@", resources?.CMake ?? "");
        options.Sdk?.WriteNativeLink(folder);
        File.WriteAllText(Path.Combine(folder, "CMakeLists.txt"), project);
        void Template(string name) => files.Add(Path.Combine(local, "templates", name), name);
        Template("Deployment.cmake");
        if (options.Profile.Libc == "musl") Template("LinuxMuslToolchain.cmake");
        if (options.Profile.System == TargetSystem.Linux && options.Profile.Libc == "bionic") Template("LinuxBionicToolchain.cmake");
        if (options.LegacyAndroid) Template("AndroidLegacy.cmake");
        if (!options.Profile.IsApple)
            Template(options.Profile.System == TargetSystem.Windows ? "CheckWindows.cmake" : "CheckElf.cmake");
        if (options.Activity != null)
        {
            string activity = Path.Combine(local, "templates", "activity");
            files.Add(Path.Combine(activity, "AndroidHost.cpp"), "AndroidHost.cpp");
            files.Add(Path.Combine(activity, "windaot_activity.h"), "generated/windaot_activity.h");
        }
        else if (options.Profile.System == Dn2Cpp.TargetSystem.Android && options.AndroidLibrary == null)
        {
            Template("AndroidHost.h");
            string host = File.ReadAllText(Path.Combine(local, "templates", "AndroidHost.cpp"));
            File.WriteAllText(Path.Combine(folder, "AndroidHost.cpp"), host.Replace("@APP_NAME@", app));
            if (options.AndroidWindow)
                files.Add(Path.Combine(local, "templates", "window", "AndroidWindow.cpp"), "AndroidWindow.cpp");
        }
        string instructions = File.ReadAllText(Path.Combine(local, "templates", "BUILD.md"));
        string help = options.Apple != null ? "apple" : options.WindowsApp != null ? "windows-app" :
            options.Profile.Libc == "musl" ? "linux-musl" :
            options.Profile.System == TargetSystem.Linux && options.Profile.Libc == "bionic" ? "linux-bionic" :
            options.AndroidLibrary == null ? options.Platform : "android-library";
        string nativeHelp = File.ReadAllText(Path.Combine(local, "templates", $"build-{help}.md"));
        instructions = instructions.Replace("@NATIVE_BUILD@", nativeHelp.TrimEnd(), StringComparison.Ordinal)
            .Replace("@ANDROID_LIBRARY@", options.AndroidLibrary ?? "")
            .Replace("@ANDROID_TOOLCHAIN@", options.LegacyAndroid ? "NDK r16b (16.1.4479499)" : "NDK r27 or later")
            .Replace("@ABI@", options.Profile.Abi).Replace("@CPU@", options.Target).Replace("@MIN_OS@", options.Profile.MinOS ?? "");
        if (!shared && options.Sdk == null) File.WriteAllText(Path.Combine(folder, "BUILD.md"), instructions);
        if (options.Platform == "windows" && options.WindowsApp == null)
            File.Copy(Path.Combine(local, "templates", "Build.ps1"), Path.Combine(folder, "Build.ps1"));
        using (var stream = File.Create(Path.Combine(folder, "windaot.json")))
        {
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteString("generator", "WindAOT with dn2cpp");
                json.WriteString("version", Program.Version);
                json.WriteString("framework", runtimePackVersion ?? "unknown");
                ReportJson.Target(json, options.Profile);
                if (options.LegacyAndroid) json.WriteString("ndkVersion", AndroidProject.LegacyRevision);
                json.WriteString("standard", "c++11");
                json.WriteBoolean("interpreter", false);
                json.WriteString("app", app);
                if (options.AndroidLibrary != null)
                    json.WriteString("library", options.AndroidLibrary);
                json.WriteBoolean("gui", options.Apple?.Bundle ?? (inputs.Main.Gui || options.WindowsApp != null));
                json.WriteNumber("win32Resources", resources?.Count ?? 0);
                json.WriteBoolean("ilDiet", options.Trim);
                if (options.WindowsSocketProvider is { } provider)
                    json.WriteString("windowsSocketProvider", provider);
                json.WriteString("httpTransport", options.FrameworkHttp ? "framework" : "portable");
                ReportJson.TargetOptions(json, options);
                if (globalization != null)
                    json.WriteString("globalizationPalSha256", globalization.GlobalizationHash);
                ReportJson.Reflection(json, options);
                ReportJson.Strings(json, "content", content);
                json.WriteNumber("cppUnitKiB", options.CppUnitKiB);
                json.WriteNumber("translationUnits", Directory.GetFiles(generated, "generated*.cpp").Length);
                ReportJson.Assemblies(json, inputs, inspection: false);
                json.WriteEndObject();
            }
            stream.WriteByte((byte)'\n');
        }
        files.Add(folder, "");
        if (options.Apple is { Bundle: true })
            AppleExport.ValidateResources(files.Runfiles, options.Profile, app);
        files.Write(folder, archive, options.Jobs);
    }
}
