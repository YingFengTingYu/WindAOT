#requires -Version 7.2
# Optional host-side diagnostic build. The target runtime never links this tool.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $RuntimeSource,
    [Parameter(Mandatory)][string] $Out,
    [string] $Packages = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" })
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Use Windows x64 to build this ILC comparison tool.'
}
$source = (Resolve-Path -LiteralPath $RuntimeSource).ProviderPath
$cache = (Resolve-Path -LiteralPath $Packages).ProviderPath
$dest = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Out))
if ($dest.StartsWith($source.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
    (Test-Path -LiteralPath $dest)) { throw 'Use a new output directory outside the runtime checkout.' }
$base = 'ee358105ac01d75539f3b08a5afd8230664af4ff'
$rev = git -C $source rev-parse HEAD
if ($LASTEXITCODE -or $rev -ne $base) { throw 'Expected the dotnet/runtime v11.0.1 commit.' }
git -C $source diff --quiet HEAD -- src/coreclr/tools src/tools/illink src/libraries/Common
if ($LASTEXITCODE) { throw 'Expected unmodified compiler sources.' }
$aot = "$source/src/coreclr/tools/aot"
$tools = "$cache/runtime.win-x64.microsoft.dotnet.ilcompiler/11.0.1/tools"
foreach ($file in "$tools/ilc.exe","$tools/jitinterface_x64.dll","$tools/clrjit_win_x64_x64.dll",
        "$cache/system.commandline/2.0.12/system.commandline.2.0.12.nupkg",
        "$aot/ILCompiler/ILCompiler.csproj","$source/src/tools/illink/src/ILLink.Shared/SharedStrings.resx") {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
}
foreach ($path in $source,$dest,$cache) {
    if ($path.IndexOfAny([char[]]'$;,%') -ge 0) { throw "Unsupported MSBuild path $path" }
}
$null = New-Item -ItemType Directory -Path $dest
$src = [Security.SecurityElement]::Escape($source)
$bin = [Security.SecurityElement]::Escape($dest)
$jit = [Security.SecurityElement]::Escape($tools)

# Preserve the original log writer and add a second, read-only visit after
# serialization. The checkout, the protocol and the official node IDs stay intact.
$inputFile = "$aot/ILCompiler.Compiler/Compiler/Compilation.cs"
$original = [IO.File]::ReadAllText($inputFile)
$needle = 'dgmlOutput.Flush();'
if ([regex]::Matches($original, [regex]::Escape($needle)).Count -ne 1) { throw 'Unexpected ILC log writer.' }
$observer = 'NodeIdentities.Write(fileName, _graph, _factory, this is not ILScanResults);'
$copy = $original.Replace($needle, "$needle`n                $observer")
[IO.File]::WriteAllText("$dest/Compilation.cs", $copy)
Copy-Item -LiteralPath "$PSScriptRoot/NodeIdentities.cs","$PSScriptRoot/SharedStrings.cs" -Destination $dest
@"
<Project>
  <PropertyGroup>
    <NetCoreAppToolCurrent>net11.0</NetCoreAppToolCurrent>
    <BundledNETCoreAppTargetFramework>net11.0</BundledNETCoreAppTargetFramework>
    <LangVersion>preview</LangVersion>
    <DotNetBuildSourceOnly>true</DotNetBuildSourceOnly>
    <LibrariesProjectRoot>$src/src/libraries</LibrariesProjectRoot>
    <RuntimeBinDir>$bin/out/</RuntimeBinDir>
    <BaseOutputPath>$bin/bin/`$(MSBuildProjectName)/</BaseOutputPath>
    <BaseIntermediateOutputPath>$bin/obj/`$(MSBuildProjectName)/</BaseIntermediateOutputPath>
    <DefaultItemExcludes>`$(DefaultItemExcludes);obj/**;bin/**</DefaultItemExcludes>
    <CoreCLRArtifactsPath>$jit</CoreCLRArtifactsPath>
    <HostLibSuffix>.dll</HostLibSuffix>
    <TargetArchitecture>x64</TargetArchitecture>
    <TargetOS>windows</TargetOS>
    <SystemCommandLineVersion>2.0.12</SystemCommandLineVersion>
    <UseAppHost>false</UseAppHost>
    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
  </PropertyGroup>
</Project>
"@ | Set-Content "$dest/probe.props" -Encoding utf8NoBOM
@'
<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'ILCompiler.Compiler'">
    <Compile Remove="Compiler/Compilation.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Compilation.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)NodeIdentities.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)SharedStrings.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content "$dest/probe.targets" -Encoding utf8NoBOM
'<configuration><packageSources><clear/></packageSources></configuration>' |
    Set-Content "$dest/NuGet.Config" -Encoding utf8NoBOM

# Use the SDK project item lists from the pinned checkout, without bootstrapping
# the whole runtime build or resolving packages from the network.
& dotnet build "$aot/ILCompiler/ILCompiler.csproj" -c Release -m:1 --disable-build-servers `
    "-p:DirectoryBuildPropsPath=$dest/probe.props" "-p:DirectoryBuildTargetsPath=$dest/probe.targets" `
    -p:ImportDirectoryPackagesProps=false -p:NuGetAudit=false -p:UseSharedCompilation=false `
    -p:RunAnalyzers=false -p:EnableNETAnalyzers=false "-p:RestoreConfigFile=$dest/NuGet.Config" `
    "-p:RestoreSources=$cache" "-p:RestorePackagesPath=$cache"
if ($LASTEXITCODE) { throw "ILC observer build failed ($LASTEXITCODE)." }
$cli = "$dest/out/ilc/ilc.dll"
$hash = [ordered]@{ runtime = $rev; sdk = (& dotnet --version)
    compiler = (Get-FileHash "$tools/ilc.exe").Hash; observer = (Get-FileHash $cli).Hash
    buildScript = (Get-FileHash $PSCommandPath).Hash
    resourceAccessor = (Get-FileHash "$dest/SharedStrings.cs").Hash
    jitInterface = (Get-FileHash "$dest/out/ilc/jitinterface_x64.dll").Hash
    jitCompiler = (Get-FileHash "$dest/out/ilc/clrjit_win_x64_x64.dll").Hash
    analysis = (Get-FileHash "$dest/out/ilc/ILCompiler.Compiler.dll").Hash
    overlay = (Get-FileHash "$dest/NodeIdentities.cs").Hash }
$hash | ConvertTo-Json | Set-Content -LiteralPath "$dest/build.json" -Encoding utf8NoBOM
Write-Host "Observer at $cli"
