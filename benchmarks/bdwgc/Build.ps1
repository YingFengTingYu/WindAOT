#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()][string]$Micro,
    [string]$Tool,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_-]{0,40}$')][string]$Tag = 'trial',
    [string]$CMake,
    [ValidateRange(1,2)][int]$Jobs = 1
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'This experiment requires Windows x64.'
}
function Get-Sha([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    Write-Host "$Program $Arguments"
    & $Program @Arguments
    if ($LASTEXITCODE) { throw "$Program failed with exit code $LASTEXITCODE" }
}
function Edit-Once([string]$Text, [string]$Pattern, [string]$Value) {
    $regex = [regex]::new($Pattern, 'Multiline')
    if ($regex.Matches($Text).Count -ne 1) { throw "Unsupported runtime layout at $Pattern" }
    $regex.Replace($Text, $Value)
}

function Get-MicroModule([string]$Path) {
    # Read metadata without loading the benchmark assembly into the PowerShell process.
    $stream = [IO.File]::OpenRead($Path)
    $pe = $null
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        $reader = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $entry = $pe.PEHeaders.CorHeader.EntryPointTokenOrRelativeVirtualAddress
        if (($entry -shr 24) -ne 6) { throw 'Micro requires a managed method entry point.' }
        $main = $reader.GetMethodDefinition([Reflection.Metadata.Ecma335.MetadataTokens]::MethodDefinitionHandle($entry -band 0xffffff))
        $type = $reader.GetTypeDefinition($main.GetDeclaringType())
        if ($reader.GetString($reader.GetAssemblyDefinition().Name) -cne 'Micro' -or
            $reader.GetString($type.Name) -cne 'Program' -or $reader.GetString($main.Name) -cne 'Main' -or
            $reader.TypeDefinitions.Count -ne 8 -or $reader.MethodDefinitions.Count -ne 20) {
            throw 'Unexpected Micro assembly, entry or definitions.'
        }
        $reader.GetGuid($reader.GetModuleDefinition().Mvid).ToString()
    } finally {
        if ($pe) { $pe.Dispose() }
        $stream.Dispose()
    }
}

$frozen = $PSBoundParameters.ContainsKey('Micro')
if ($frozen) {
    $Micro = (Resolve-Path -LiteralPath $Micro).Path
    $inputSha = 'F1EC4AAAC94A8C93D1C061C2C308C911932C6AE1245E71C4992CE95F1ADD37C0'
    if ((Get-Sha $Micro) -ne $inputSha) { throw 'Only the frozen single-threaded Micro.dll is supported.' }
    $inputModule = Get-MicroModule $Micro
    if ($inputModule -ne 'a66bebcd-b5b9-4914-afc1-0d094b4c6b92') { throw 'Unexpected frozen module ID.' }
    $origin = @{ mode = 'frozen' }
} else {
    $sourceFile = "$PSScriptRoot/../Micro/Program.cs"
    $sourceSha = '7AA52507B8639A13256FC9A051C1FE2BF456153207BE5940BAD1159D587F1620'
    if ((Get-Sha $sourceFile) -ne $sourceSha) { throw 'Expected the pinned Micro/Program.cs.' }
}
$cache = [IO.Path]::GetFullPath("$PSScriptRoot/../../artifacts/bdwgc")
$root = Join-Path $cache $Tag
if (Test-Path -LiteralPath $root) { throw "Use a new -Tag to preserve $root" }
[void][IO.Directory]::CreateDirectory($root)
if (!$frozen) {
    $inputDir = [IO.Directory]::CreateDirectory("$root/input").FullName
    Copy-Item -LiteralPath $sourceFile -Destination $inputDir
    $project = "$inputDir/Micro.csproj"
    # No repository-wide imports, source globs or checkout-dependent PDB paths.
    Set-Content -LiteralPath $project -Encoding utf8NoBOM -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>14</LangVersion>
    <Nullable>enable</Nullable>
    <EnableDefaultItems>false</EnableDefaultItems>
    <ImplicitUsings>disable</ImplicitUsings>
    <Optimize>true</Optimize>
    <Deterministic>true</Deterministic>
    <DebugType>none</DebugType>
    <UseAppHost>false</UseAppHost>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Program.cs" />
  </ItemGroup>
</Project>
'@
    $projectSha = Get-Sha $project
    if ((Get-Sha "$inputDir/Program.cs") -ne $sourceSha) { throw 'Copied Micro source changed.' }
    Invoke-Checked dotnet @('build',$project,'-c','Release',"-m:$Jobs",'-p:UseSharedCompilation=false',
        '-p:ImportDirectoryBuildProps=false','-p:ImportDirectoryBuildTargets=false','-o',"$inputDir/out")
    if ((Get-Sha "$inputDir/Program.cs") -ne $sourceSha -or (Get-Sha $project) -ne $projectSha -or
        (Test-Path -LiteralPath "$inputDir/out/Micro.pdb")) {
        throw 'Micro source or project changed during compilation.'
    }
    $Micro = "$inputDir/out/Micro.dll"
    $inputSha = Get-Sha $Micro
    $inputModule = Get-MicroModule $Micro
    $origin = @{ mode = 'source'; sourceSha256 = $sourceSha; projectSha256 = $projectSha; sdk = (& dotnet --version) }
}
$origin.module = $inputModule
if (!$CMake) {
    $vswhere = [IO.Path]::Combine([Environment]::GetFolderPath('ProgramFilesX86'),'Microsoft Visual Studio/Installer/vswhere.exe')
    $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.CMake.Project -property installationPath
    $CMake = "$vs/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe"
}
$CMake = (Resolve-Path -LiteralPath $CMake).Path
if (!$Tool) {
    Invoke-Checked dotnet @('build',"$PSScriptRoot/../../src/WindAOT",'-c','Release',"-m:$Jobs",
        '-p:UseSharedCompilation=false','--artifacts-path',"$root/obj",'-o',"$root/tool")
    $Tool = "$root/tool/WindAOT.dll"
}
$Tool = (Resolve-Path -LiteralPath $Tool).Path
$toolSha = Get-Sha $Tool
$base = "$root/original"
$copy = "$root/experiment"
Invoke-Checked dotnet @($Tool,$Micro,'--platform','windows','--target','x64','-o',$base)
$meta = Get-Content -LiteralPath "$base/windaot.json" -Raw | ConvertFrom-Json -AsHashtable
# Check the complete set of 19 translated signatures and 16 intrinsics, independent of ordering.
$shape = [string[]](@($meta.methods.method) + @($meta.intrinsics))
[Array]::Sort($shape,[StringComparer]::Ordinal)
$shapeSha = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($shape -join [char]10))))
if ($shapeSha -ne '061498A31A9564A5CCB9D2A05B3D26A1CFABAAE6AB179049DFB0E3AC774D5208' -or
    $meta.assembly -cne 'Micro' -or $meta.inputModule -ne $inputModule -or
    $meta.entry -cne 'Program::Main(System.String[])' -or $meta.platform -cne 'windows' -or
    $meta.target.name -cne 'x64' -or $meta.target.pointerSize -ne 8 -or $meta.subsystem -cne 'console' -or
    $meta.translationUnits -ne 1 -or $meta.imports.Count -or $meta.exports.Count -or $meta.methods.Count -ne 19 -or
    'System.Void System.GC::Collect()' -cnotin $meta.intrinsics -or (Get-Sha $Micro) -ne $inputSha -or
    (Get-Sha $Tool) -ne $toolSha) { throw 'Unexpected Micro translation or changed input.' }

[void][IO.Directory]::CreateDirectory($copy)
foreach ($file in 'wind_rt.hpp','program.cpp','CMakeLists.txt','application.res') {
    if ((Get-Sha "$base/$file") -ne $meta.files[$file]) { throw "Generated file changed: $file" }
    Copy-Item -LiteralPath "$base/$file" -Destination $copy
}
$program = [IO.File]::ReadAllText("$copy/program.cpp")
if ([regex]::Matches($program,'(?m)^    collect\(\);').Count -ne 2 -or
    $program -cnotmatch '(?s)Program::Live\(System\.Int32\).*?_Program_Interior\([^\r\n]*\);.*?\n    collect\(\);.*?_Program_Allocate\(' -or
    $program -cnotmatch 'report_gc_stats\(\);[\s\S]*\n    collect\(\);') { throw 'Unexpected Micro collection sites.' }
$header = [IO.File]::ReadAllText("$base/wind_rt.hpp").ReplaceLineEndings([char]10)
$header = Edit-Once $header '^namespace wa \{' ('#include <gc.h>' + [char]10 + 'namespace wa {')
$header = Edit-Once $header '^static void report_gc_stats\(\) \{[\s\S]*?^\}\n' ''
$header = Edit-Once $header '^static void collect\(\) \{[\s\S]*?^static Ref allocate\(uint32_t type, size_t bytes, uint32_t length = 0\) \{[\s\S]*?^\}(?=\nstatic void raise\(uint32_t type\))' '#include "micro_gc.hpp"'
$header = Edit-Once $header '^(    ManagedExecution\(\) : entered\(!owns_heap\) \{)' ('$1' + [char]10 + '        micro_init();')
if ($header -cmatch '\bheap\s*=(?!=)|\bObject\{heap,') { throw 'Unexpected link to the builtin heap.' }
[IO.File]::WriteAllText("$copy/wind_rt.hpp",$header)
Copy-Item -LiteralPath "$PSScriptRoot/micro_gc.hpp" -Destination $copy
Add-Content -LiteralPath "$copy/CMakeLists.txt" -Encoding utf8NoBOM -Value @'

target_compile_definitions(program PRIVATE GC_NOT_DLL)
target_include_directories(program PRIVATE "../bdwgc-8.2.8/include")
target_link_libraries(program PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/../lib/Release/gc.lib")
'@

$url = 'https://codeload.github.com/bdwgc/bdwgc/zip/refs/tags/v8.2.8'
$archive = "$cache/bdwgc-8.2.8.zip"
$zipSha = '24F7EA7AAC3E52C1BB6BEB643BC2E34F1BD9FAA1EAF2C317FDC649FEF0C3B4A9'
if (!(Test-Path -LiteralPath $archive)) { Invoke-WebRequest -Uri $url -OutFile $archive -TimeoutSec 120 }
if ((Get-Sha $archive) -ne $zipSha) { throw 'Unsupported BDWGC source archive.' }
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$root)
$gcOptions = @('-DBUILD_SHARED_LIBS=OFF','-Dbuild_cord=OFF','-Denable_docs=OFF','-Denable_threads=OFF',
    '-Denable_parallel_mark=OFF','-Denable_thread_local_alloc=OFF','-Denable_single_obj_compilation=ON',
    '-DCMAKE_POLICY_DEFAULT_CMP0091=NEW','-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded','-DCFLAGS_EXTRA=-DNO_GETENV')
Invoke-Checked $CMake (@('-S',"$root/bdwgc-8.2.8",'-B',"$root/lib",'-A','x64') + $gcOptions)
Invoke-Checked $CMake @('--build',"$root/lib",'--config','Release','--target','gc','--parallel',"$Jobs")
$common = [ordered]@{
    inputOrigin = $origin; shapeSha256 = $shapeSha
    schema = 1; architecture = 'x64'; configuration = 'Release'; tool = $Tool; toolSha256 = $toolSha
    cmake = (& $CMake --version | Select-Object -First 1); programSha256 = Get-Sha "$base/program.cpp"
    generatedSha256 = Get-Sha "$base/windaot.json"; adapterSha256 = Get-Sha "$copy/micro_gc.hpp"
    bdwgc = @{ source = $url; sha256 = $zipSha; options = $gcOptions; librarySha256 = Get-Sha "$root/lib/Release/gc.lib" }
}
foreach ($stats in 'OFF','ON') {
    $manifest = [ordered]@{} + $common
    $manifest.runtimes = @()
    foreach ($name in 'WindBase','WindPoolRange','WindBDWGC') {
        $source = if ($name -eq 'WindBDWGC') { $copy } else { $base }
        $opts = if ($name -eq 'WindPoolRange') { 'ON' } else { 'OFF' }
        $build = "$root/$name-$stats"
        $flags = @('-DWINDAOT_GUI=OFF','-DWINDAOT_DIAGNOSTICS=OFF',"-DWINDAOT_GC_STATS=$stats",
            "-DWINDAOT_SMALL_POOL=$opts","-DWINDAOT_INTERIOR_RANGE=$opts")
        Invoke-Checked $CMake (@('-S',$source,'-B',$build,'-A','x64') + $flags)
        Invoke-Checked $CMake @('--build',$build,'--config','Release','--target','program','--parallel',"$Jobs")
        $exe = (Resolve-Path -LiteralPath "$build/Release/program.exe").Path
        $options = @(Get-Content -LiteralPath "$build/CMakeCache.txt" |
            Where-Object { $_ -cmatch '^(CMAKE_GENERATOR|CMAKE_CXX_FLAGS(_RELEASE)?|WINDAOT_\w+):' })
        $compiler = Get-ChildItem "$build/CMakeFiles" -Filter CMakeCXXCompiler.cmake -Recurse | Select-Object -First 1
        $version = @(Get-Content -LiteralPath $compiler.FullName | Where-Object { $_ -cmatch '^set\(CMAKE_CXX_COMPILER(_ID|_VERSION)? "' })
        if ($version -cnotcontains 'set(CMAKE_CXX_COMPILER_ID "MSVC")' -or
            $options -cnotcontains "WINDAOT_SMALL_POOL:BOOL=$opts" -or
            $options -cnotcontains "WINDAOT_INTERIOR_RANGE:BOOL=$opts" -or
            $options -cnotcontains "WINDAOT_GC_STATS:BOOL=$stats" -or
            (Get-Sha "$source/program.cpp") -ne $common.programSha256) { throw 'Unexpected compiler, settings or Micro source.' }
        $manifest.runtimes += @{ name = $name; micro = @{
            exe = $exe; args = @(); exeSha256 = Get-Sha $exe; inputSha256 = $inputSha
            diagnostics = $false; gcStats = $stats -eq 'ON'; cases = @('alloc','live')
            headerSha256 = Get-Sha "$source/wind_rt.hpp"; compiler = $version; options = $options
        }}
    }
    $path = if ($stats -eq 'ON') { "$root/stats.json" } else { "$root/manifest.json" }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding utf8NoBOM
}
& "$PSScriptRoot/Verify.ps1" -Root $root
Write-Host "Manifest $root/manifest.json"
