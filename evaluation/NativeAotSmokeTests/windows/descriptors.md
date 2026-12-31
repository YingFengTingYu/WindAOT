# ILLink root descriptors on Windows x64

## Original controls

The [pinned TrimmingBehaviors project](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/TrimmingBehaviors.csproj)
ran through its original Main. Microsoft SDK 11.0.101 NativeAOT 11.0.1
passed all six groups and exited 100. The CoreCLR apphost exited 1.
Only DependencyInjectionPattern passed on CoreCLR. In particular, its
ILLinkDescriptor group found `methodNotKept` by reflection.

[The control record](trimming-controls.json) covers all 32 project and
source files, including six XML inputs. Their hashes were checked after
both runs. The original Library, ShimLibrary and CoreCLRTestLibrary
projects supplied Library.dll, ShimLibrary.dll and TestLibrary.dll.
The isolated build supplied xUnit 2.9.3 for the Arcade version property.
The parent repository sets the preview C# language version, required
by sizeof in Vectors.cs. The SDK compiler response listed all three
references, one external descriptor and both external substitutions.

To repeat in an x64 Visual Studio shell, point `$src` at the extracted
runtime root, `$out` at a fresh directory and `$cache` at the Windows SDK
NativeAOT package feed. Restore xUnit 2.9.3 to the isolated package cache
from NuGet or a local mirror. Project-specific artifacts keep the three
projects in the same directory from sharing intermediates.

```powershell
$project = "$src/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/TrimmingBehaviors.csproj"
$testLib = "$src/src/tests/Common/CoreCLRTestLibrary/CoreCLRTestLibrary.csproj"
$env:TargetFramework = 'net11.0'
$env:DOTNET_PROCESSOR_COUNT = '1'
$env:NUGET_PACKAGES = "$out/packages"
$env:IlcUseEnvironmentalTools = 'true'
$common = @('-p:Configuration=Release','-p:NetCoreAppToolCurrent=net11.0',
    '-p:ImportDirectoryBuildProps=false','-p:ImportDirectoryBuildTargets=false',
    '-p:EnableDefaultCompileItems=false','-p:EmbedUntrackedSources=false',
    '-p:EnableAggressiveTrimming=true','-p:TargetArchitecture=x64',
    '-p:TargetOS=windows','-p:TargetsWindows=true','-p:NuGetAudit=false',
    '-p:XUnitVersion=2.9.3',"-p:TestLibraryProjectPath=$testLib",
    "-p:PathMap=$src/src/tests=/_/tests","-p:ArtifactsPath=$out/out",
    '-p:LangVersion=preview','-p:AllowUnsafeBlocks=true','-m:1','-nr:false')
dotnet restore $project @common --disable-parallel
dotnet msbuild $project @common -t:Build -p:PublishAot=false
& "$out/out/bin/TrimmingBehaviors/release/TrimmingBehaviors.exe"
dotnet publish $project @common -p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1 `
    -r win-x64 --source $cache --source $env:NUGET_PACKAGES -o "$out/sdk-control"
& "$out/sdk-control/TrimmingBehaviors.exe"
```

## WindAOT checks

The [NativeAOT XML reader](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/Compiler/ProcessLinkerXmlBase.cs)
processes assembly selectors in both document forms. Only embedded
resources have an implicit owning assembly. The [descriptor marker](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DescriptorMarker.cs)
marks selected members, follows exported types and roots their metadata.
[FeatureSettings](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/Compiler/FeatureSettings.cs)
uses per-selector defaults when a switch is unspecified.

WindAOT accepts repeated `--descriptor <file>` arguments. Each snapshot's
name and SHA-256 appear in `trimmerRootDescriptors` in windaot.json.
This path uses ILLink selectors, including event and property signatures,
and leaves the UWP project input route in place.

[DescriptorRoots](../../DescriptorRoots/Program.cs) passed eight checks
with SDK NativeAOT and WindAOT. Use the locked win-x64 runtime pack,
`--reflection-discovery retained --reflection-members roots` and
`--descriptor evaluation/DescriptorRoots/roots.xml --descriptor evaluation/DescriptorRoots/forwarder.xml`.
The adjacent .deps.json selects Facade and Target. The test distinguishes
one overload, excludes an unlisted method and nested class, and resolves
a type forwarded through Facade. The CoreCLR apphost saw both overloads.
Both WindAOT GC modes returned 100. The manifest hashes matched the
input bytes. Malformed XML and a missing descriptor each returned 2.
The same application also returned 100 with `--no-ildiet`, and with
`--feature Catalog.Optional false` and the runtime argument `off`.
The latter checks that only the optional method disappears.

The original WindAOT project export with the descriptor alone stopped
at a runtime Type argument to Marshal.OffsetOf in TestMarshalIntrinsics.
This was before integrating external substitution handling. The focused
results above do not establish a full WindAOT TrimmingBehaviors pass.
