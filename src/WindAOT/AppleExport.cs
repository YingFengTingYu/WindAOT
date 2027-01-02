using System.Diagnostics;
using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

// SDK slices know the ABI. Application models own the process, packaging
// and bundle conventions. A new Apple SDK cannot implicitly acquire UIKit,
// the iPhone plist keys or an IPA target merely by having a simulator.
internal sealed record AppleApplicationModel(string PlatformName, string MinimumKey,
    bool Standalone = false, AppleConsoleHost? ConsoleHost = null, bool DeviceIpa = false)
{
    private static readonly AppleConsoleHost UIKit = new("UIKitConsole.m", ["UIKit", "CoreGraphics"]);

    internal static AppleApplicationModel For(TargetProfile profile) => profile.System switch
    {
        TargetSystem.MacOS => new("MacOSX", "LSMinimumSystemVersion", Standalone: true),
        TargetSystem.MacCatalyst => new("MacOSX", "LSMinimumSystemVersion", ConsoleHost: UIKit),
        TargetSystem.IOS => Mobile(profile, "iPhoneOS", "iPhoneSimulator"),
        TargetSystem.TvOS => Mobile(profile, "AppleTVOS", "AppleTVSimulator"),
        TargetSystem.VisionOS => Mobile(profile, "XROS", "XRSimulator"),
        TargetSystem.WatchOS => new(profile.Apple!.Simulator ? "WatchSimulator" : "WatchOS",
            "MinimumOSVersion", ConsoleHost: AppleTarget.VersionNumber(profile.MinOS!, "--min-os").Major >= 9
                ? new("WatchConsole.swift", ["SwiftUI"]) : new("WatchExtension.m", ["WatchKit"]),
            DeviceIpa: !profile.Apple.Simulator),
        _ => throw new NotSupportedException($"No application model for {profile.Platform}.")
    };

    private static AppleApplicationModel Mobile(TargetProfile profile, string device, string simulator) =>
        new(profile.Apple!.Simulator ? simulator : device, "MinimumOSVersion", ConsoleHost: UIKit,
            DeviceIpa: !profile.Apple.Simulator);
}

internal sealed record AppleConsoleHost(string Source, string[] Frameworks);

// The application contract is deliberately separate from the CPU/RID. A
// library has no process entry, a managed Apple SDK app owns its native host,
// and a portable Main needs a platform-specific owner for the event loop.
internal sealed partial class AppleExport
{
    internal bool Xcode { get; set; }
    internal string? Sdk { get; set; }
    internal string? Product { get; set; }
    internal string? Entry { get; set; }
    internal string? Identifier { get; set; }
    private string? DeviceFamily { get; set; }
    private AppleApplicationModel Model { get; set; } = null!;
    internal string? InfoPlist { get; set; }
    internal string? Entitlements { get; set; }
    internal string? Team { get; set; }
    internal string? Signing { get; set; }
    internal string? Provisioning { get; set; }
    internal List<string> Frameworks { get; } = [];
    internal List<string> NativeFiles { get; } = [];
    private bool WatchKit => Entry == "console" && Model.ConsoleHost?.Source == "WatchExtension.m";
    internal bool Library => Product is "static" or "dylib";
    internal bool Bundle => Product == "app";
    internal bool Specified => Xcode || (Sdk ?? Product ?? Entry ?? InfoPlist ?? Entitlements ??
        Team ?? Signing ?? Provisioning) != null || Frameworks.Count != 0 || NativeFiles.Count != 0;

    internal void Resolve(TargetProfile target, bool sdkProject)
    {
        Model = AppleApplicationModel.For(target);
        if (Xcode && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Use -o to export portable sources, then run cmake -G Xcode on macOS.");
        Product ??= Model.Standalone && !sdkProject ? "executable" : "app";
        if (Product is not ("executable" or "app" or "dylib" or "static") || !Model.Standalone && Product == "executable")
            throw new ArgumentException("Use --apple-output app, dylib, static or (on macOS) executable.");
        if (sdkProject)
        {
            if (!Bundle || Entry != null || InfoPlist != null)
                throw new ArgumentException("--apple-sdk-project uses the project's app host and Info.plist.");
            Entry = "sdk";
        }
        else if (Library)
        {
            if (Entry != null) throw new ArgumentException("A native library has no --apple-entry.");
        }
        else
        {
            Entry ??= Model.ConsoleHost == null ? "managed" : "console";
            if (Entry != "managed" && !(Entry == "console" && Model.ConsoleHost != null))
                throw new ArgumentException("Use --apple-entry managed, or console on a platform with a native console host.");
        }
        if (!Bundle && (Identifier ?? InfoPlist ?? Entitlements ?? Provisioning) != null)
            throw new ArgumentException("Bundle identity, Info.plist, entitlements and provisioning require --apple-output app.");
        if (Product == "static" && (Team != null || Signing is not (null or "off")))
            throw new ArgumentException("A static library is signed by its consuming application.");
        if (Provisioning != null && target.Apple!.Simulator)
            throw new ArgumentException("A simulator app cannot use a provisioning profile.");
        if (Team != null && (Team.Length != 10 || !Team.All(char.IsAsciiLetterOrDigit)))
            throw new ArgumentException("--apple-team expects a ten-character Apple Developer Team ID.");
        Signing ??= Provisioning != null ? "Apple Development" : Team != null ? "automatic"
            : Model.DeviceIpa || Product == "static" ? "off" : "-";
        if (Signing == "off" && ((Team ?? Provisioning) != null || Entitlements != null && !target.Apple!.Simulator)
            || Signing is "-" or "automatic" && Provisioning != null
            || Signing == "automatic" && Team == null)
            throw new ArgumentException("Automatic signing needs a team. Manual provisioning needs a signing identity. Unsigned builds cannot apply signing options.");
        if (WatchKit && (Signing is not ("off" or "-") || Team != null || Provisioning != null || Entitlements != null))
            throw new ArgumentException("The legacy WatchKit app and extension need separate signing settings. " +
                "Export unsigned, then provision them in the companion project.");
        ValidateSetting(Signing, "--apple-sign");
        if (Provisioning != null) ValidateSetting(Provisioning, "--apple-provision");
        if (Identifier != null) ValidateIdentifier(Identifier);
        if (InfoPlist != null) RequireFile(InfoPlist);
        if (Entitlements != null) RequireFile(Entitlements);
        foreach (string framework in Frameworks) ValidateFramework(framework);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in NativeFiles)
        {
            RequireFile(path);
            string name = Path.GetFileName(path);
            if (Path.GetExtension(path) is not (".c" or ".cpp" or ".h" or ".hpp" or ".m" or ".mm" or ".a") ||
                !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' or '+') || !names.Add(name))
                throw new ArgumentException($"Expected --apple-native with a distinct C/C++/Objective-C source, header or static archive name: {name}");
        }
    }

    private static void RequireFile(string path)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Expected a regular Apple project input: {path}");
    }

    // These settings become Xcode build settings. Never evaluate them as a
    // CMake list, variable, generator expression or shell fragment.
    private static void ValidateSetting(string value, string flag)
    {
        if (value.Length == 0 || value != value.Trim() || value.Any(c => char.IsControl(c) || c is '$' or ';' or '"' or '\\' or '`' or '<' or '>'))
            throw new ArgumentException($"Invalid Xcode build setting for {flag}.");
    }

    internal static void ValidateIdentifier(string value)
    {
        if (value.Length > 255 || value.Split('.').Any(s => s.Length == 0 ||
            !s.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
            throw new ArgumentException($"Invalid Apple bundle identifier '{value}'.");
    }

    private static void ValidateFramework(string value)
    {
        if (value.Length == 0 || !value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new ArgumentException("Use an Apple system framework name such as Foundation, without a path or extension.");
    }

    internal void Describe(Utf8JsonWriter json)
    {
        json.WriteStartObject("apple");
        json.WriteString("product", Product);
        json.WriteString("entry", Entry ?? "");
        json.WriteString("bundleIdentifier", Identifier ?? "");
        json.WriteString("deviceFamily", DeviceFamily ?? "");
        json.WriteBoolean("ipa", Bundle && Model.DeviceIpa);
        json.WriteString("team", Team ?? "");
        json.WriteString("sign", Signing);
        json.WriteString("provision", Provisioning ?? "");
        json.WriteBoolean("entitlements", Entitlements != null);
        ReportJson.Strings(json, "frameworks", Frameworks);
        ReportJson.Strings(json, "nativeFiles", NativeFiles.Select(f => Path.GetFileName(f)));
        json.WriteEndObject();
    }

    // CMake's Xcode generator records absolute source paths. Run it after
    // staging has committed the relocatable project to its final location.
    internal static void ConfigureXcode(string directory)
    {
        string build = Path.Combine(directory, "xcode");
        try
        {
            var info = new ProcessStartInfo("cmake") { UseShellExecute = false };
            foreach (string argument in new[] { "-S", directory, "-B", build, "-G", "Xcode" })
                info.ArgumentList.Add(argument);
            using var process = Process.Start(info)!;
            process.WaitForExit();
            string path = Path.Combine(build, "WindApplication.xcodeproj");
            if (process.ExitCode == 0 && File.Exists(Path.Combine(path, "project.pbxproj")))
            {
                Console.WriteLine($"Xcode project: {path}");
                return;
            }
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new IOException($"Cannot run cmake. Sources retained at {directory}. {error.Message}", error);
        }
        throw new IOException($"Xcode configuration failed. Sources retained at {directory}. See BUILD.md to retry.");
    }
}
