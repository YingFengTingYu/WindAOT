#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('Micro','Race','Both')] [string]$Suite = 'Micro',
    [ValidateSet('Jit','JitOptimized','NativeAot','WindAot')] [string[]]$Runtime = @('Jit','JitOptimized','NativeAot','WindAot'),
    [ValidateSet('x64','x86')] [string]$Arch = 'x64',
    [string]$OutputRoot = "$PSScriptRoot/artifacts/$Arch",
    [string]$FrozenRoot,
    [string]$InputRoot = "$PSScriptRoot/../artifacts/v102/reference/bin/Flipside.Windows/release",
    [string]$FlipsideRoot = "$PSScriptRoot/../.work/Flipside-b59fde9",
    [switch]$AllowRebuiltGame,
    [string]$Tool,
    [string]$CMake,
    [string]$WindName = 'WindAOT',
    [ValidateSet('Default','System','Pool','Range','PoolAndRange')] [string]$Heap = 'Default',
    [switch]$GcStats,
    [ValidateRange(1,64)] [int]$Jobs = 2
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows) { throw 'Windows and the Visual Studio C++ desktop workload are required.' }
if ($GcStats -and ($Runtime.Count -ne 1 -or $Runtime[0] -ne 'WindAot')) {
    throw 'Use -Runtime WindAot for a separate -GcStats build.'
}
if ($Heap -ne 'Default' -and 'WindAot' -notin $Runtime) { throw '-Heap requires WindAot.' }

function Invoke-BuildCommand([string]$Program, [string[]]$Params) {
    Write-Host "$Program $Params"
    & $Program @Params
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE" }
}
function Get-Sha([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Get-IlcSettings([string]$Obj, [string]$ResponseFile) {
    $assets = Get-Content -LiteralPath "$Obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    return @{
        packages = @($assets.libraries.Keys -like '*Microsoft.DotNet.ILCompiler/*')
        options = @(Get-Content -LiteralPath $ResponseFile | Where-Object { $_ -cmatch '^(-O$|--O[ts]$|--target|--parallelism:)' })
    }
}
function Get-CppSettings([string]$Build, [string]$Source) {
    $compiler = Get-ChildItem -LiteralPath "$Build/CMakeFiles" -Recurse -Filter CMakeCXXCompiler.cmake |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $options = @(Get-Content -LiteralPath "$Build/CMakeCache.txt" |
        Where-Object { $_ -cmatch '^(CMAKE_GENERATOR|CMAKE_CXX_FLAGS(_RELEASE)?|WINDAOT_\w+):' })
    $options += @(Get-Content -LiteralPath "$Source/CMakeLists.txt" |
        Where-Object { $_ -match 'target_compile_options\(program PRIVATE /' } | ForEach-Object { $_.Trim() })
    return @{
        compiler = @(Get-Content -LiteralPath $compiler.FullName |
            Where-Object { $_ -match '^set\(CMAKE_CXX_COMPILER(_ID|_VERSION)? "' })
        options = $options
    }
}
function Get-GameInput([string]$Path) {
    $expected = @{
        'Flipside.Game.dll' = '5ABC8E2CDEC80DE24D717D0D434E71A2E132A302AD9B7D4B4E98C77B09177D02'
        'WindEngine.dll' = '19E3BB5B4DE288F5965A782463BE82E75731F95FCF1EFB8B3CED5BDAE024928E'
    }
    $actual = @{}
    foreach ($file in $expected.Keys) {
        $actual[$file] = Get-Sha "$Path/$file"
        if ($actual[$file] -ne $expected[$file] -and !$AllowRebuiltGame) {
            throw "Expected Flipside 1.0.2 snapshot in $Path ($file differs). Use -AllowRebuiltGame for a local rebuild."
        }
    }
    return $actual
}

$dotnet = (Get-Command dotnet.exe).Source
$OutputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
[void][IO.Directory]::CreateDirectory($OutputRoot)
$suites = if ($Suite -eq 'Both') { 'Micro','Race' } else { $Suite }
$common = @('-c','Release',"-m:$Jobs",'-p:UseSharedCompilation=false','--artifacts-path',"$OutputRoot/obj")
$metadata = [ordered]@{
    schema = 1
    architecture = $Arch
    configuration = 'Release'
    sdk = (& $dotnet --version)
    runtimes = @()
}
$inputs = @{}
$props = @{}
$assemblies = @{ Micro = 'Micro'; Race = 'Flipside.Checks' }
foreach ($item in $suites) {
    $props[$item] = @()
    if ($item -eq 'Race') {
        $reference = $null
        $FlipsideRoot = (Resolve-Path -LiteralPath $FlipsideRoot).Path
        $metadata.fixtures = (Resolve-Path -LiteralPath "$FlipsideRoot/tests/Flipside.Checks/Fixtures").Path
        if (!$FrozenRoot -or 'NativeAot' -in $Runtime) {
            $InputRoot = (Resolve-Path -LiteralPath $InputRoot).Path
            $reference = Get-GameInput $InputRoot
            $props[$item] = @("-p:InputRoot=$InputRoot","-p:FlipsideRoot=$FlipsideRoot")
        }
    }
    if (!$FrozenRoot) {
        $dir = "$OutputRoot/il/$item"
        Invoke-BuildCommand $dotnet (@('build',"$PSScriptRoot/$item",'-o',$dir) + $common + $props[$item])
    } else {
        $dir = "$FrozenRoot/$item"
    }
    if ($item -eq 'Race') {
        $metadata.game = Get-GameInput $dir
        if ($reference) {
            foreach ($file in $reference.Keys) {
                if ($reference[$file] -ne $metadata.game[$file]) {
                    throw "$file differs between InputRoot and the benchmark IL directory"
                }
            }
        }
    }
    $inputs[$item] = (Resolve-Path -LiteralPath "$dir/$($assemblies[$item]).dll").Path
}

if ('WindAot' -in $Runtime) {
    if (!$Tool) {
        Invoke-BuildCommand $dotnet (@('build',"$PSScriptRoot/../src/WindAOT",'-o',"$OutputRoot/tool") + $common)
        $Tool = "$OutputRoot/tool/WindAOT.dll"
    }
    $Tool = (Resolve-Path -LiteralPath $Tool).Path
    if (!$CMake) {
        $vswhere = [IO.Path]::Combine([Environment]::GetFolderPath('ProgramFilesX86'),'Microsoft Visual Studio/Installer/vswhere.exe')
        if (Test-Path -LiteralPath $vswhere) {
            $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.CMake.Project -property installationPath
            if ($vs) { $CMake = "$vs/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe" }
        }
        if (!$CMake) { $CMake = (Get-Command cmake.exe).Source }
    }
    $metadata.cmake = (& $CMake --version | Select-Object -First 1)
    $metadata.toolSha256 = Get-Sha $Tool
}
foreach ($kind in $Runtime) {
    $entry = [ordered]@{ name = $kind }
    if ($kind -eq 'WindAot') { $entry.name = $WindName }
    foreach ($item in $suites) {
        $dll = $inputs[$item]
        $name = $assemblies[$item]
        $command = [ordered]@{ inputSha256 = Get-Sha $dll; args = @() }
        switch ($kind) {
            { $_ -in 'Jit','JitOptimized' } {
                $exe = $dotnet
                if ($Arch -eq 'x86') { $exe = [IO.Path]::Combine([Environment]::GetFolderPath('ProgramFilesX86'),'dotnet/dotnet.exe') }
                $command.args = @($dll)
                $command.cwd = Split-Path -Parent $dll
                $tier = if ($kind -eq 'JitOptimized') { '0' } else { '1' }
                $command.env = @{ DOTNET_TieredCompilation = $tier }
                $command.framework = @(& $exe --list-runtimes | Where-Object { $_ -like 'Microsoft.NETCore.App 10.*' })
                if (!$command.framework.Count) { throw "Missing .NET 10 runtime for $Arch" }
            }
            NativeAot {
                $out = "$OutputRoot/aot/$item"
                $options = @('publish',"$PSScriptRoot/$item",'-r',"win-$Arch",'-o',$out,'--self-contained',
                    '-p:PublishAot=true','-p:OptimizationPreference=Speed','-p:IlcSingleThreaded=true',"-p:BenchmarkInput=$dll")
                # cmd.exe drops PATH variables longer than 8191 characters. vcvarsall.bat also extends PATH.
                $oldPath = $env:Path
                try {
                    if ($oldPath.Length -gt 7000) { $env:Path = "$env:SystemRoot\System32;$env:SystemRoot;$(Split-Path $dotnet)" }
                    Invoke-BuildCommand $dotnet ($options + $common + $props[$item])
                } finally { $env:Path = $oldPath }
                $rsp = "$OutputRoot/obj/obj/$item/release_win-$Arch/native/$name.ilc.rsp"
                if ((Get-Content -LiteralPath $rsp -TotalCount 1) -ne $dll) { throw "ILC did not compile $dll" }
                $command.ilcResponseSha256 = Get-Sha $rsp
                $command.ilc = Get-IlcSettings "$OutputRoot/obj/obj/$item" $rsp
                $exe = "$out/$name.exe"
            }
            WindAot {
                $source = "$OutputRoot/generated/$item"
                $build = "$OutputRoot/build/$item"
                $platform = if ($Arch -eq 'x86') { 'Win32' } else { 'x64' }
                Invoke-BuildCommand $dotnet @($Tool,$dll,'--platform','windows','--target',$Arch,'-o',$source)
                $config = @('-S',$source,'-B',$build,'-A',$platform,'-DWINDAOT_DIAGNOSTICS=OFF','-DWINDAOT_GUI=OFF')
                $project = Get-Content -LiteralPath "$source/CMakeLists.txt" -Raw
                $options = @{
                    WINDAOT_GC_STATS = $GcStats.IsPresent
                    WINDAOT_SMALL_POOL = $Heap -in 'Pool','PoolAndRange'
                    WINDAOT_INTERIOR_RANGE = $Heap -in 'Range','PoolAndRange'
                }
                foreach ($key in $options.Keys) {
                    # A reused build directory must not inherit the last experiment.
                    if ($Heap -eq 'Default' -and $key -ne 'WINDAOT_GC_STATS') {
                        $config += "-U$key"
                    } elseif ($project.Contains("option($key ")) {
                        $value = if ($options[$key]) { 'ON' } else { 'OFF' }
                        $config += "-D$key=$value"
                    } elseif ($options[$key]) {
                        throw "Compiler does not support $key"
                    }
                }
                Invoke-BuildCommand $CMake $config
                Invoke-BuildCommand $CMake @('--build',$build,'--config','Release','--parallel',"$Jobs")
                $exe = "$build/Release/program.exe"
                if ($item -eq 'Race') {
                    $assets = "$(Split-Path $dll)/wind-assets"
                    Copy-Item -LiteralPath $assets -Destination "$build/Release" -Recurse -Force
                }
                $command.generatedSha256 = Get-Sha "$source/windaot.json"
                $command.cpp = Get-CppSettings $build $source
                $command.diagnostics = $false
                $command.gcStats = $GcStats.IsPresent
                $command.heap = $Heap
            }
        }
        $command.exe = (Resolve-Path -LiteralPath $exe).Path
        $command.exeSha256 = Get-Sha $command.exe
        $entry[$item.ToLowerInvariant()] = $command
    }
    $metadata.runtimes += $entry
}
$manifest = Join-Path $OutputRoot 'manifest.json'
$metadata | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
Write-Host "Manifest $manifest"
