#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('Micro','Race','Both')] [string]$Suite = 'Micro',
    [string]$FrozenRoot = "$PSScriptRoot/../../artifacts/r5",
    [string]$OutputRoot = "$PSScriptRoot/../../artifacts/leanaot",
    [string]$LeanRoot,
    [string]$RuntimeDir = "$env:ProgramFiles/dotnet/shared/Microsoft.NETCore.App/10.0.16",
    [ValidateSet('MINIMAL','FULL')] [string]$ExecutionProfile = 'MINIMAL',
    [ValidateRange(0,32)] [int]$RaceGenericDepth = 2,
    [switch]$RaceAdapter,
    [switch]$Diagnostics,
    [ValidateRange(1,2)] [int]$Jobs = 2
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use x64 PowerShell on Windows.' }
if ($RaceAdapter -and $Suite -ne 'Race') { throw 'Build the adapted Race host separately with -Suite Race.' }
function Invoke-Build([string]$File, [string[]]$Params) {
    & $File @Params
    if ($LASTEXITCODE -ne 0) { throw "$File $Params exited with $LASTEXITCODE" }
}
function Get-Sha([string]$File) { (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash }

$pin = '7cc5628b546b70b304b6da4470a0f5ccabf6bb5f'
$upstream = 'https://github.com/focus-creative-games/leanclr.git'
$FrozenRoot = (Resolve-Path -LiteralPath $FrozenRoot).Path
$RuntimeDir = (Resolve-Path -LiteralPath $RuntimeDir).Path
$OutputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
$run = Join-Path $OutputRoot (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
[void][IO.Directory]::CreateDirectory($run)
if (!$LeanRoot) {
    $LeanRoot = Join-Path $OutputRoot 'leanclr'
    if (!(Test-Path -LiteralPath $LeanRoot)) {
        Invoke-Build git @('init',$LeanRoot)
        Invoke-Build git @('-C',$LeanRoot,'fetch','--depth=1',$upstream,$pin)
        Invoke-Build git @('-C',$LeanRoot,'checkout','--detach','FETCH_HEAD')
    }
}
$LeanRoot = (Resolve-Path -LiteralPath $LeanRoot).Path
if ((git -C $LeanRoot rev-parse HEAD) -ne $pin -or (git -C $LeanRoot status --porcelain --untracked-files=no)) {
    throw "Expected an unchanged LeanCLR checkout at $pin"
}
$dotnet = (Get-Command dotnet.exe).Source
$tools = Join-Path $OutputRoot 'tools'
$env:DOTNET_PROCESSOR_COUNT = "$Jobs"
Invoke-Build $dotnet @('build',"$LeanRoot/src/leanaot/LeanAOT/LeanAOT.csproj",'-c','Release',
    "-m:$Jobs",'-p:UseSharedCompilation=false',"-p:LEANCLR_OUT_ROOT=$tools")
$tool = (Resolve-Path "$tools/dotnet/LeanAOT/Release/net8.0/LeanAOT.dll").Path

if (!(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $where = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
    $vs = & $where -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.CMake.Project -property installationPath
    Import-Module "$vs/Common7/Tools/Microsoft.VisualStudio.DevShell.dll"
    Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64' | Out-Null
}
if ($env:VSCMD_ARG_TGT_ARCH -ne 'x64') { throw 'Use an x64 MSVC developer shell.' }
if (!(Get-Command rc.exe -ErrorAction SilentlyContinue)) {
    $sdk = "${env:ProgramFiles(x86)}\Windows Kits\10"
    $ver = Get-ChildItem "$sdk\Include" -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
    $env:Path = "$sdk\bin\$ver\x64;$env:Path"
    foreach ($part in 'ucrt','shared','um','winrt') { $env:INCLUDE += ";$sdk\Include\$ver\$part" }
    $env:LIB += ";$sdk\Lib\$ver\ucrt\x64;$sdk\Lib\$ver\um\x64"
}
$profile = if ($Diagnostics) { 'ON' } else { 'OFF' }
$build = "$OutputRoot/native-$ExecutionProfile-$profile"
$label = if ($ExecutionProfile -eq 'FULL') { 'leanaot-full' } else { 'leanaot' }
if ($RaceAdapter) { $label += '-race-adapted' }
$entry = [ordered]@{ name = $label; metadata = [ordered]@{
    leanclr = $pin; execution = $ExecutionProfile; profile = $profile; gcDebug = 'OFF'
    raceAdapter = $RaceAdapter.IsPresent
    runtime = $RuntimeDir; coreLibSha256 = Get-Sha "$RuntimeDir/System.Private.CoreLib.dll"
    compiler = (Get-Item (Get-Command cl.exe).Source).VersionInfo.FileVersion
} }
$suites = if ($Suite -eq 'Both') { 'Micro','Race' } else { $Suite }
foreach ($item in $suites) {
    $race = $item -eq 'Race'
    $name = if ($race) { 'Flipside.Checks' } else { 'Micro' }
    $dir = (New-Item -ItemType Directory -Path "$run/$item").FullName
    Copy-Item -Path "$FrozenRoot/$item/*.dll" -Destination $dir
    if ($race) { Copy-Item -LiteralPath "$FrozenRoot/$item/wind-assets" -Destination $dir -Recurse }
    $gen = "$dir/generated"
    if (Test-Path -LiteralPath $gen) { throw "LeanAOT requires a new output path: $gen" }
    $assemblies = @($name)
    $options = @($tool,'--leanaot-runtime-api-profile','coreclr-net10','-d',$dir,'-d',$RuntimeDir,'-o',$gen)
    if ($race) {
        $assemblies += 'Flipside.Game'
        $options += @('--leanaot-max-generic-depth',"$RaceGenericDepth")
        $entry.metadata.raceGenericDepth = $RaceGenericDepth
        $entry.metadata.gameSha256 = Get-Sha "$dir/Flipside.Game.dll"
        $entry.metadata.engineSha256 = Get-Sha "$dir/WindEngine.dll"
    }
    foreach ($assembly in $assemblies) { $options += @('-a',$assembly) }
    if ($Diagnostics) { $options += '--leanaot-enable-pgo-profile' }
    Invoke-Build $dotnet $options
    Invoke-Build cmake @('-S',"$LeanRoot/src/tests/aot-tester",'-B',$build,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release',
        '-DLEANCLR_BCL_ADAPTER=CORECLR_NET10','-DLEANCLR_HOST=NATIVE','-DLEANCLR_GC_DEBUG=OFF',
        "-DLEANCLR_EXECUTION_PROFILE=$ExecutionProfile","-DLEANCLR_ENABLE_PROFILE=$profile","-DBENCH_RACE=$($RaceAdapter.IsPresent)",
        "-DCMAKE_PROJECT_aot-tester_INCLUDE:FILEPATH=$PSScriptRoot/entry.cmake","-DAOT_GENERATED_CPP_DIR:PATH=$gen")
    Invoke-Build "$LeanRoot/tools/clang-format/clang-format.exe" @("--style=file:$LeanRoot/.clang-format",'-i',"$build/entry.cpp")
    Write-Host "Compiling $item, see $dir/build.log"
    Invoke-Build cmake @('--build',$build,'--target','aot-tester','--parallel',"$Jobs") > "$dir/build.log"
    $exe = (Copy-Item -LiteralPath "$build/bin/aot-tester.exe" -Destination $dir -PassThru).FullName
    $arguments = @('-l',$dir,'-l',$RuntimeDir)
    if (!$race) { $arguments += '--require-aot-entry' }
    $entry[$item.ToLowerInvariant()] = [ordered]@{
        exe = $exe; args = $arguments + @($name,'--'); cwd = $dir; diagnostics = $Diagnostics.IsPresent
        inputSha256 = Get-Sha "$dir/$name.dll"; exeSha256 = Get-Sha $exe
        report = "$gen/generic-aot-report.json"; assemblies = $assemblies
    }
}
$manifest = "$run/manifest.json"
@{ schema = 1; architecture = 'x64'; configuration = 'Release'; runtimes = @($entry) } |
    ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
Write-Host "Manifest $manifest"
