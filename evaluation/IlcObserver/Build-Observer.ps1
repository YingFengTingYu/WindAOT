#requires -Version 7.2
# Build a managed scanner, or the Windows observer for final-code comparison.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $RuntimeSource,
    [Parameter(Mandatory)][string] $Out,
    [string] $Packages = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }),
    [switch] $StageScanner,
    [switch] $ManagedScannerOnly
)
$ErrorActionPreference = 'Stop'
if (!$ManagedScannerOnly -and (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64')) {
    throw 'Use Windows x64 to build this ILC comparison tool.'
}
$source = (Resolve-Path -LiteralPath $RuntimeSource).ProviderPath
$cache = (Resolve-Path -LiteralPath $Packages).ProviderPath
$dest = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Out))
$prefix = [IO.Path]::TrimEndingDirectorySeparator($source) + [IO.Path]::DirectorySeparatorChar
if ($dest.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
    (Test-Path -LiteralPath $dest)) { throw 'Use a new output directory outside the runtime checkout.' }
$base = 'ee358105ac01d75539f3b08a5afd8230664af4ff'
$rev = git -C $source rev-parse HEAD
if ($LASTEXITCODE -or $rev -ne $base) { throw 'Expected the dotnet/runtime v11.0.1 commit.' }
git -C $source diff --quiet HEAD -- src/coreclr/tools src/tools/illink src/libraries/Common THIRD-PARTY-NOTICES.TXT
if ($LASTEXITCODE) { throw 'Expected unmodified compiler sources.' }
$aot = "$source/src/coreclr/tools/aot"
$required = @("$cache/system.commandline/2.0.12/system.commandline.2.0.12.nupkg",
    "$aot/ILCompiler/ILCompiler.csproj","$source/src/tools/illink/src/ILLink.Shared/SharedStrings.resx")
if (!$ManagedScannerOnly) {
    $tools = "$cache/runtime.win-x64.microsoft.dotnet.ilcompiler/11.0.1/tools"
    $required += "$tools/ilc.exe","$tools/jitinterface_x64.dll","$tools/clrjit_win_x64_x64.dll"
}
foreach ($file in $required) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
}
foreach ($path in $source,$dest,$cache) {
    if ($path.IndexOfAny([char[]]'$;,%') -ge 0) { throw "Unsupported MSBuild path $path" }
}
$null = New-Item -ItemType Directory -Path $dest
$src = [Security.SecurityElement]::Escape($source)
$bin = [Security.SecurityElement]::Escape($dest)
$hostProps = if ($ManagedScannerOnly) {
    # AotCompilerCommon.props uses this directory for native JIT Content
    # items. Keep a local path even when the checkout has no native output.
    @"
    <WindAOTManagedScanner>true</WindAOTManagedScanner>
    <CoreCLRArtifactsPath>$bin/no-native-inputs</CoreCLRArtifactsPath>
    <CopyAllJitLibrariesToAotCompilerOutput>false</CopyAllJitLibrariesToAotCompilerOutput>
"@
} else {
    $jit = [Security.SecurityElement]::Escape($tools)
    @"
    <CoreCLRArtifactsPath>$jit</CoreCLRArtifactsPath>
    <HostLibSuffix>.dll</HostLibSuffix>
    <TargetArchitecture>x64</TargetArchitecture>
    <TargetOS>windows</TargetOS>
"@
}

# Only observer copies are edited. Check every insertion point against the
# pinned checkout so an SDK drift cannot accidentally run native codegen.
function Write-ObserverSource([string]$path, [hashtable]$changes) {
    $text = [IO.File]::ReadAllText("$aot/$path")
    foreach ($needle in $changes.Keys) {
        if ([regex]::Matches($text, [regex]::Escape($needle)).Count -ne 1) {
            throw "Unexpected ILC source in $path at $needle"
        }
        $text = $text.Replace($needle, $changes[$needle])
    }
    [IO.File]::WriteAllText((Join-Path $dest ([IO.Path]::GetFileName($path))), $text)
}
Write-ObserverSource 'ILCompiler.Compiler/Compiler/Compilation.cs' @{
    'dgmlOutput.Flush();' = @'
dgmlOutput.Flush();
                NodeIdentities.Write(fileName, _graph, _factory, this is not ILScanResults);
'@
    'public void WriteDependencyLog(string fileName)' = @'
public void WriteWindScan(WindScan export, WindAOT.ILC.IScanReceiver receiver, bool saveGraph)
        {
            if (receiver != null)
                export.WriteLive(MarkedNodes, _factory, receiver);
            if (receiver == null || saveGraph)
                export.Write(_graph, _factory);
        }

        public void WriteDependencyLog(string fileName)
'@
}
Write-ObserverSource 'ILCompiler/ILCompilerRootCommand.cs' @{
    'public Option<string> ScanDgmlLogFileName' = @'
public Option<string> WindScanRoots { get; } =
            new("--wind-scan-roots") { Description = "Optional TSV of validated WindAOT backend roots" };
        public Option<string> WindScanDirectory { get; } =
            new("--wind-scan-only") { Description = "Write WindAOT scanner inputs and dependency TSVs to a new directory and stop before code generation" };
        public Option<string> ScanDgmlLogFileName
'@
    'Options.Add(ScanDgmlLogFileName);' = @'
Options.Add(ScanDgmlLogFileName);
            Options.Add(WindScanDirectory);
            Options.Add(WindScanRoots);
'@
    'if (makeReproPath != null)' = @'
#if WINDAOT_MANAGED_SCANNER
                    if (result.GetValue(WindScanDirectory) == null)
                        throw new CommandLineException("The managed scanner requires --wind-scan-only.");
#endif
                    if (makeReproPath != null && result.GetValue(WindScanDirectory) != null)
                        throw new CommandLineException("Cannot combine repro creation with --wind-scan-only.");
                    if (makeReproPath != null)
'@
}
Write-ObserverSource 'ILCompiler/Program.cs' @{
    'internal sealed class Program' = 'internal sealed partial class Program'
    'string outputFilePath = Get(_command.OutputFilePath);' = @'
string scanOnly = Get(_command.WindScanDirectory);
            string backendRoots = Get(_command.WindScanRoots);
            if (backendRoots != null && scanOnly == null)
                throw new CommandLineException("--wind-scan-roots requires --wind-scan-only.");
            if (scanOnly != null && (Get(_command.MultiFile) || Get(_command.NoScanner)
                || Get(_command.ScanDgmlLogFileName) != null || Get(_command.DgmlLogFileName) != null))
                throw new CommandLineException("--wind-scan-only requires single-file scanning without DGML.");
            string outputFilePath = Get(_command.OutputFilePath) ?? scanOnly;
'@
    'bool useScanner = Get(_command.UseScanner) ||' = 'bool useScanner = scanOnly != null || Get(_command.UseScanner) ||'
    'Get(_command.MetadataLogFileName),' = 'scanOnly != null ? null : Get(_command.MetadataLogFileName),'
    'RunScanner();' = @'
RunScanner();
                if (scanOnly != null)
                    return logger.HasLoggedErrors ? 1 : 0;
'@
    'string scanDgmlLogFileName = Get(_command.ScanDgmlLogFileName);' = @'
string scanDgmlLogFileName = Get(_command.ScanDgmlLogFileName);
                WindScan export = null;
                if (scanOnly != null)
                {
                    bool all = Get(_command.GenerateFullScanDgmlLog);
                    export = new WindScan(scanOnly, targetOS.ToString(), targetArchitecture.ToString(), all,
                        featureSwitches, typeSystemContext.InputFilePaths, typeSystemContext.ReferenceFilePaths,
                        Get(_command.SatelliteFilePaths));
                    if (backendRoots != null)
                        compilationRoots.Add(export.AdditionalRoots(typeSystemContext, backendRoots, supportsReflection));
                    scannerBuilder.UseDependencyTracking(LiveReceiver != null && !SaveScanGraph
                        ? DependencyTrackingLevel.None
                        : all ? DependencyTrackingLevel.All : DependencyTrackingLevel.First);
                }
'@
    'ILScanResults scanResults = scanner.Scan();' = @'
ILScanResults scanResults = scanner.Scan();
                if (export != null)
                {
                    if (!logger.HasLoggedErrors)
                        scanResults.WriteWindScan(export, LiveReceiver, SaveScanGraph);
                    return;
                }
'@
}
Copy-Item -LiteralPath "$PSScriptRoot/NodeIdentities.cs","$PSScriptRoot/SharedStrings.cs","$PSScriptRoot/WindScan.cs","$PSScriptRoot/WindScan.Roots.cs",
    "$PSScriptRoot/WindScan.Live.cs","$PSScriptRoot/WindScan.Frontend.cs" -Destination $dest
$contract = (Resolve-Path -LiteralPath "$PSScriptRoot/../../src/WindAOT.IlcContracts").ProviderPath
$null = New-Item -ItemType Directory -Path "$dest/contract"
Copy-Item -LiteralPath "$contract/ScanFrontend.cs","$contract/WindAOT.IlcContracts.csproj" -Destination "$dest/contract"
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
$hostProps
    <SystemCommandLineVersion>2.0.12</SystemCommandLineVersion>
    <UseAppHost>false</UseAppHost>
    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
  </PropertyGroup>
</Project>
"@ | Set-Content "$dest/probe.props" -Encoding utf8NoBOM
@'
<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'ILCompiler.Compiler' or '$(MSBuildProjectName)' == 'ILCompiler'">
    <Reference Include="WindAOT.IlcContracts">
      <HintPath>$(MSBuildThisFileDirectory)contract/out/WindAOT.IlcContracts.dll</HintPath>
      <Private>true</Private>
    </Reference>
  </ItemGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'ILCompiler.Compiler'">
    <Compile Remove="Compiler/Compilation.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Compilation.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)NodeIdentities.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)SharedStrings.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)WindScan.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)WindScan.Roots.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)WindScan.Live.cs" />
  </ItemGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'ILCompiler'">
    <Compile Remove="Program.cs;ILCompilerRootCommand.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)Program.cs;$(MSBuildThisFileDirectory)ILCompilerRootCommand.cs" />
    <Compile Include="$(MSBuildThisFileDirectory)WindScan.Frontend.cs" />
  </ItemGroup>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'ILCompiler' and '$(WindAOTManagedScanner)' == 'true'">
    <DefineConstants>$(DefineConstants);WINDAOT_MANAGED_SCANNER</DefineConstants>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'ILCompiler' and '$(WindAOTManagedScanner)' == 'true'">
    <Content Remove="$(CoreCLRArtifactsPath)/$(CrossHostArch)/$(JitInterfaceLibraryName)" />
  </ItemGroup>
</Project>
'@ | Set-Content "$dest/probe.targets" -Encoding utf8NoBOM
'<configuration><packageSources><clear/></packageSources></configuration>' |
    Set-Content "$dest/NuGet.Config" -Encoding utf8NoBOM

# Use the SDK project item lists from the pinned checkout, without bootstrapping
# the whole runtime build or resolving packages from the network.
& dotnet build "$dest/contract/WindAOT.IlcContracts.csproj" -c Release -m:1 --disable-build-servers `
    -o "$dest/contract/out" -p:NuGetAudit=false -p:UseSharedCompilation=false "-p:RestoreConfigFile=$dest/NuGet.Config"
if ($LASTEXITCODE) { throw "ILC contract build failed ($LASTEXITCODE)." }
& dotnet build "$aot/ILCompiler/ILCompiler.csproj" -c Release -m:1 --disable-build-servers `
    "-p:DirectoryBuildPropsPath=$dest/probe.props" "-p:DirectoryBuildTargetsPath=$dest/probe.targets" `
    -p:ImportDirectoryPackagesProps=false -p:NuGetAudit=false -p:UseSharedCompilation=false `
    -p:RunAnalyzers=false -p:EnableNETAnalyzers=false "-p:RestoreConfigFile=$dest/NuGet.Config" `
    "-p:RestoreSources=$cache" "-p:RestorePackagesPath=$cache"
if ($LASTEXITCODE) { throw "ILC observer build failed ($LASTEXITCODE)." }
$cli = "$dest/out/ilc/ilc.dll"
$hash = [ordered]@{ runtime = $rev; sdk = (& dotnet --version)
    observer = (Get-FileHash $cli).Hash
    buildScript = (Get-FileHash $PSCommandPath).Hash
    resourceAccessor = (Get-FileHash "$dest/SharedStrings.cs").Hash
    analysis = (Get-FileHash "$dest/out/ilc/ILCompiler.Compiler.dll").Hash
    scan = (Get-FileHash "$dest/WindScan.cs").Hash
    roots = (Get-FileHash "$dest/WindScan.Roots.cs").Hash
    frontend = (Get-FileHash "$dest/WindScan.Frontend.cs").Hash
    live = (Get-FileHash "$dest/WindScan.Live.cs").Hash
    liveSchema = 1
    overlay = (Get-FileHash "$dest/NodeIdentities.cs").Hash }
if ($ManagedScannerOnly) {
    $hash.managedScannerOnly = $true
} else {
    $hash.compiler = (Get-FileHash "$tools/ilc.exe").Hash
    $hash.jitInterface = (Get-FileHash "$dest/out/ilc/jitinterface_x64.dll").Hash
    $hash.jitCompiler = (Get-FileHash "$dest/out/ilc/clrjit_win_x64_x64.dll").Hash
}

# A local manifest identifies the scanner as well as its companion assemblies.
# Keep a copy by ilc.dll so a scan host can be staged outside the build tree.
function Write-ObserverManifest([string] $Directory) {
    $files = [ordered]@{}
    foreach ($item in Get-ChildItem -LiteralPath $Directory -File | Sort-Object Name) {
        if ($item.Name -match '\.dll$|\.(?:runtimeconfig|deps)\.json$') {
            $files[$item.Name] = (Get-FileHash -LiteralPath $item.FullName).Hash
        }
    }
    $hash.scanSchema = 1
    $hash.backendRootSchema = 2
    $hash.satelliteInputs = $true
    $hash.files = $files
    $hash | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$Directory/build.json" -Encoding utf8NoBOM
}
Write-ObserverManifest "$dest/out/ilc"
Copy-Item -LiteralPath "$dest/out/ilc/build.json" -Destination "$dest/build.json"

Write-Host "Observer at $cli"
if ($StageScanner -or $ManagedScannerOnly) {
    # The managed CLI references ILCompiler.RyuJit.dll for its builder. The
    # scanner never loads a native JIT or emits an object. Stage only the
    # managed dependencies and CLI configuration for a scan-only consumer.
    $scanner = New-Item -ItemType Directory -Path "$dest/scan"
    foreach ($file in Get-ChildItem -LiteralPath "$dest/out/ilc" -File) {
        if ($file.Name -match '^(ilc|ILCompiler[.a-zA-Z]+|System.CommandLine|WindAOT\.IlcContracts)\.(dll|deps.json|runtimeconfig.json)$') {
            Copy-Item -LiteralPath $file.FullName -Destination $scanner.FullName
        }
    }
    Write-ObserverManifest $scanner.FullName
    # Keep the notice next to the stage for packaging on hosts without a
    # NativeAOT compiler pack. The scan directory itself stays manifest-only.
    Copy-Item -LiteralPath "$source/THIRD-PARTY-NOTICES.TXT" -Destination $dest
    Write-Host "Scan host at $($scanner.FullName)/ilc.dll"
}
