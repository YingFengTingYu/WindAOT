using System.Diagnostics;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace WindAOT;

// Run the project's own SDK, source generators, ILLink, XAML and PRI tools.
// The temporary self-contained publish supplies trimmed IL references. It is
// never an implementation pack, a native host or a ready-to-ship payload.
internal sealed record UwpProject(string FileName, string Configuration, string? MSBuild, string? Manifest,
    string? Assets, string? Resources, string? Sdk, string? Minimum, string? Family, string? Package, string? Publisher,
    string? Version, string? ProductId, string? Winmd, bool? Invariant, bool? Predefined, IReadOnlyList<string> Directives)
{
    private static string FindMSBuild()
    {
        string installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (File.Exists(installer))
        {
            var start = new ProcessStartInfo(installer)
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                ArgumentList = { "-latest", "-products", "*", "-requires", "Microsoft.Component.MSBuild",
                    "-find", @"MSBuild\Current\Bin\amd64\MSBuild.exe", "-utf8" },
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            using var search = Process.Start(start)!;
            string result = search.StandardOutput.ReadToEnd().Trim();
            search.WaitForExit();
            if (search.ExitCode == 0 && File.Exists(result)) return result;
        }
        throw new FileNotFoundException("Install Visual Studio MSBuild for UWP, or supply --uwp-msbuild <path|dotnet>.");
    }

    private static string? PathProperty(string? value)
    {
        if (value == null || !value.StartsWith('@')) return null;
        string name = value[1..];
        if (name.Length == 0 || char.IsAsciiDigit(name[0]) || name.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c)))
            throw new ArgumentException("Use @ followed by the name of an MSBuild path property.");
        return name;
    }

    internal UwpInput Publish(string scratch, string arch, bool verbose, RuntimePack? selected)
    {
        if (Configuration.Length == 0 || Configuration.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or ' ')))
            throw new ArgumentException("Use a simple MSBuild configuration name.");
        if (FileName.IndexOfAny([';', ',', '%']) >= 0 || scratch.IndexOfAny([';', ',', '%']) >= 0)
            throw new ArgumentException("Use project and temporary paths without MSBuild list or escape characters.");
        string project = Path.GetDirectoryName(FileName)!;
        string tool = MSBuild switch { null => FindMSBuild(), "dotnet" => "dotnet", _ => Path.GetFullPath(MSBuild) };
        string cpu = arch == "arm32" ? "arm" : arch;
        string rid = "win-" + cpu;
        string result = Path.Combine(scratch, "msbuild.json");
        string published = Path.Combine(scratch, "il");
        string settings = Path.Combine(scratch, "Uwp.props");
        string backend = Path.Combine(scratch, "WindAOT.targets");
        // Preserve PublishAot and the associated project validation, feature
        // switches, and source generators. The SDK imports ILCompilerTargetsPath
        // before ILLinkTargetsPath. Hand off the trimmed IL at NativeCompile;
        // the driver runs the C++ backend only after the managed publish.
        File.WriteAllText(backend, """
            <Project>
              <Target Name="NativeCompile" Condition="'$(MSBuildProjectFullPath)' == '$(WindAOTUwpMain)'">
                <PropertyGroup>
                  <WindAOTNative>true</WindAOTNative>
                </PropertyGroup>
              </Target>
            </Project>
            """);
        // PublishTrimmed on the command line would propagate to every
        // reference, including netstandard inner builds in a multi-TFM graph.
        var props = XElement.Parse("""
            <Project>
              <PropertyGroup Condition="'$(MSBuildProjectFullPath)' == '$(WindAOTUwpMain)'">
                <PublishTrimmed>true</PublishTrimmed>
                <SelfContained>true</SelfContained>
                <DynamicCodeSupport>false</DynamicCodeSupport>
                <UseWindowsThreadPool>false</UseWindowsThreadPool>
                <PublishSingleFile>false</PublishSingleFile>
                <PublishReadyToRun>false</PublishReadyToRun>
              </PropertyGroup>
              <!-- ILLink normally consumes DynamicDependency. The native
                   reachability pass must see the same dependency edges. -->
              <Target Name="WindAOTPreserveContracts" BeforeTargets="_RunILLink"
                      Condition="'$(MSBuildProjectFullPath)' == '$(WindAOTUwpMain)'">
                <PropertyGroup>
                  <_ExtraTrimmerArgs>$(_ExtraTrimmerArgs) --keep-dep-attributes</_ExtraTrimmerArgs>
                </PropertyGroup>
                <!-- ILLink does not consume NativeAOT rd.xml. Retain the named
                     owners during this pass only. ILDiet and native codegen
                     apply the actual member and generic instantiation rules. -->
                <ItemGroup>
                  <_WindDirective Include="@(RdXmlFile)" />
                  <_WindCoreInput Include="@(ManagedAssemblyToLink)"
                                  Condition="'%(ManagedAssemblyToLink.Filename)' == 'System.Private.CoreLib'" />
                </ItemGroup>
                <PropertyGroup>
                  <WindAOTLinkCore>@(_WindCoreInput->'%(FullPath)')</WindAOTLinkCore>
                </PropertyGroup>
                <XmlPeek Condition="'@(_WindDirective)' != ''" XmlInputPath="%(_WindDirective.FullPath)"
                         Query="/*[local-name()='Directives']/*/*[local-name()='Assembly']/@Name">
                  <Output TaskParameter="Result" ItemName="_WindOwner" />
                </XmlPeek>
                <ItemGroup>
                  <TrimmerRootAssembly Include="@(_WindOwner->Distinct())" WindAOTIntermediate="true" />
                </ItemGroup>
              </Target>
            </Project>
            """);
        if (Directives.Count != 0)
        {
            var paths = new XElement("ItemGroup");
            foreach (string path in Directives)
            {
                if (path.IndexOfAny([';', '%', '$', '@']) >= 0)
                    throw new ArgumentException("Use --rdxml paths without MSBuild expression or list characters.");
                paths.Add(new XElement("_WindDirective", new XAttribute("Include", path)));
            }
            props.Add(paths);
        }
        var start = new ProcessStartInfo(tool) { WorkingDirectory = project, UseShellExecute = false };
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        if (tool == "dotnet") start.ArgumentList.Add("msbuild");
        string? expectedCore = selected == null ? null : UwpRuntimePack.Prepare(selected, scratch, props, start);
        props.Save(settings);
        string properties = "AssemblyName,TargetDir,TargetFramework,TargetFrameworkVersion,TargetPlatformVersion," +
            "TargetPlatformMinVersion,SupportedOSPlatformVersion,RuntimeIdentifier,UseUwp,OutputType,DefaultLanguage," +
            "PublishDir,PublishAot,WindAOTNative,NativeCompilationDuringPublish,RunILLink,SelfContained," +
            "PublishTrimmed,DisableRuntimeMarshalling,Configuration,DynamicCodeSupport,WindAOTLinkCore," +
            "CsWinRTAotOptimizerEnabled,CsWinRTCcwLookupTableGeneratorEnabled,WindowsSdkPackageVersion";
        foreach (string? property in new[] { PathProperty(Manifest), PathProperty(Assets), PathProperty(Resources) })
            if (property != null) properties += "," + property;
        foreach (string arg in new[] { FileName, "-nologo", "-restore", "-t:Publish", "-m:1", "-nodeReuse:false",
            verbose ? "-v:normal" : "-v:minimal", "-p:BuildInParallel=false", "-p:Configuration=" + Configuration,
            "-p:Platform=" + cpu, "-p:RuntimeIdentifier=" + rid, "-p:ILCompilerTargetsPath=" + backend,
            "-p:NativeCompilationDuringPublish=false", "-p:RunILLink=true",
            "-p:AppxPackageSigningEnabled=false", "-p:GenerateAppxPackageOnBuild=false",
            "-p:CustomAfterMicrosoftCommonProps=" + settings, "-p:WindAOTUwpMain=" + FileName,
            "-p:PublishDir=" + published, "-p:ArtifactsPath=" + Path.Combine(scratch, "artifacts"),
            "-getResultOutputFile:" + result, "-getProperty:" + properties,
            "-getItem:AppxManifest,ResolvedFileToPublish,AppxPackagePayload,Page,ApplicationDefinition," +
            "RdXmlFile,TrimmerRootAssembly,TrimmerRootDescriptor" })
            start.ArgumentList.Add(arg);
        Console.WriteLine($"MSBuild | {Path.GetFileName(FileName)} | {Configuration} {rid} | {Path.GetFileName(tool)}");
        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"UWP managed publish failed with exit code {process.ExitCode}.");
            using var document = JsonDocument.Parse(File.ReadAllBytes(result));
            var propertiesJson = document.RootElement.GetProperty("Properties");
            var items = document.RootElement.GetProperty("Items");
            string? linkedCore = propertiesJson.GetProperty("WindAOTLinkCore").GetString();
            if (string.IsNullOrEmpty(linkedCore) || !File.Exists(linkedCore))
                throw new InvalidDataException("The SDK did not supply a CoreLib input to ILLink.");
            if (expectedCore != null)
            {
                if (!Path.GetFullPath(linkedCore).Equals(expectedCore, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"ILLink did not use the selected {selected!.Rid} runtime pack.");
                selected!.CheckLocal(linkedCore, selected.CoreLibPath);
            }
            string? Resolve(string? value)
            {
                if (value == null) return null;
                string path = PathProperty(value) is { } name ? propertiesJson.GetProperty(name).GetString()! : value;
                if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException($"Empty UWP path: {value}.");
                return Path.GetFullPath(path, project);
            }
            return new UwpInput(FileName, rid, propertiesJson, items, published, Resolve(Manifest), Resolve(Assets),
                Resolve(Resources), Family, selected);
        }
        catch (Exception e) when (e is JsonException or XmlException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            throw new InvalidDataException($"Invalid UWP build or MSBuild result: {e.Message}", e);
        }
    }
}
