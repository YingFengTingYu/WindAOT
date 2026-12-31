using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;

namespace WindAOT;

// Supply a verified WindAOT runtime as an SDK KnownRuntimePack. The SDK still
// resolves the project's reference assemblies, Windows projection, packages,
// generators and ILLink version. No package is installed into the SDK or NuGet.
internal static class UwpRuntimePack
{
    internal static string Id(string rid) => "WindAOT.Runtime." + rid;

    internal static string Prepare(RuntimePack pack, string scratch, XElement props, ProcessStartInfo start)
    {
        string id = Id(pack.Rid);
        string root = Path.Combine(scratch, "packs", id, pack.BaseVersion);
        string managed = Directory.CreateDirectory(Path.Combine(root, "managed")).FullName;
        string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        var files = new XElement("FileList", new XAttribute("TargetFrameworkIdentifier", ".NETCoreApp"),
            new XAttribute("TargetFrameworkVersion", Version.Parse(pack.BaseVersion).ToString(2)),
            new XAttribute("FrameworkName", "Microsoft.NETCore.App"), new XAttribute("Name", "WindAOT locked runtime"));
        foreach (var (name, source) in pack.Assemblies.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            string file = Path.GetFileName(source);
            string path = Path.Combine(managed, file);
            File.Copy(source, path);
            pack.CheckLocal(path, source);
            var assembly = AssemblyName.GetAssemblyName(path);
            if (!string.Equals(assembly.Name, name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Incorrect runtime assembly identity for {file}.");
            var version = FileVersionInfo.GetVersionInfo(path);
            files.Add(new XElement("File", new XAttribute("Type", "Managed"), new XAttribute("Path", "managed/" + file),
                new XAttribute("AssemblyName", name), new XAttribute("AssemblyVersion", assembly.Version!),
                new XAttribute("PublicKeyToken", Convert.ToHexStringLower(assembly.GetPublicKeyToken() ?? [])),
                new XAttribute("FileVersion", new Version(version.FileMajorPart, version.FileMinorPart,
                    version.FileBuildPart, version.FilePrivatePart))));
        }
        files.Save(Path.Combine(data, "RuntimeList.xml"));

        const string roots = "DOTNETSDK_WORKLOAD_PACK_ROOTS";
        start.Environment.TryGetValue(roots, out string? inherited);
        start.Environment[roots] = string.IsNullOrEmpty(inherited) ? scratch : scratch + Path.PathSeparator + inherited;
        // Use the SDK's full RID graph and its NativeAOT publish semantics.
        // Only the selected RID participates in this self-contained publish.
        start.ArgumentList.Add("-p:UseRidGraph=true");
        start.ArgumentList.Add("-p:PublishAotUsingRuntimePack=true");
        start.ArgumentList.Add("-p:RuntimeIdentifiers=" + pack.Rid);
        start.ArgumentList.Add("-p:_IsPublishing=true");
        // The native Windows entry point replaces the SDK apphost even
        // when a project has not opted into Microsoft's PublishAot.
        start.ArgumentList.Add("-p:_RuntimeIdentifierUsesAppHost=false");
        start.ArgumentList.Add("-p:UseAppHost=false");
        props.Add(XElement.Parse($"""
            <Target Name="WindAOTSelectRuntimePack" BeforeTargets="ProcessFrameworkReferences"
                    Condition="'$(RuntimeIdentifier)' == '{pack.Rid}' and '$(TargetFrameworkIdentifier)' == '.NETCoreApp'">
              <ItemGroup>
                <KnownRuntimePack Include="Microsoft.NETCore.App" TargetFramework="$(TargetFramework)"
                     LatestRuntimeFrameworkVersion="{pack.BaseVersion}" RuntimePackNamePatterns="{id}"
                     RuntimePackRuntimeIdentifiers="{pack.Rid}" RuntimePackLabels="WindAOT"
                     IsTrimmable="true" IsWindowsOnly="true" />
                <FrameworkReference Condition="'%(FrameworkReference.Identity)' == 'Microsoft.NETCore.App'"
                     RuntimePackLabels="WindAOT" />
              </ItemGroup>
            </Target>
            """));
        props.Add(XElement.Parse($"""
            <Target Name="WindAOTVerifyRuntimePack" AfterTargets="ProcessFrameworkReferences">
              <Error Condition="'%(RuntimePack.Identity)' == '{id}' and '%(RuntimePack.PackageDirectory)' == ''"
                     Text="The SDK could not locate the staged {id} runtime pack." />
            </Target>
            """));
        return Path.Combine(managed, Path.GetFileName(pack.CoreLibPath));
    }
}
