# Run in an x64 Visual Studio developer shell. The inputs remain read-only.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Out,
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9_]*$')][string] $Variant,
    [switch] $Seed,
    [string] $GameDir,
    [string] $ChecksDir,
    [ValidateRange(1,64)][int] $Jobs = 3
)
$ErrorActionPreference = 'Stop'
$Out = [IO.Path]::GetFullPath($Out)
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
if ($env:VSCMD_ARG_TGT_ARCH -ne 'x64') { throw 'Open the x64 developer shell.' }
if ($Variant -in 'seed','frozen','na','native','core') { throw 'Choose another variant name.' }
foreach ($name in 'dotnet.exe','cl.exe','link.exe','cmake.exe','ninja.exe') {
    if (!(Get-Command $name -ErrorAction SilentlyContinue)) { throw "Missing $name" }
}
foreach ($key in 'CL','_CL_','LINK','_LINK_') {
    if ([Environment]::GetEnvironmentVariable($key)) { throw "Remove the $key override for this run." }
}

function Invoke-GameBuild {
    param([string] $Log, [string] $Program, [string[]] $Options)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    & $Program @Options *> $Log
    $clock.Stop()
    if ($LASTEXITCODE) {
        Get-Content -LiteralPath $Log -Tail 18 | Out-Host
        throw "$Program failed. See $Log."
    }
    return [math]::Round($clock.Elapsed.TotalMilliseconds, 3)
}

function Get-GameHash([string] $Path) {
    (Get-FileHash -LiteralPath $Path).Hash.ToLowerInvariant()
}

$stage = Join-Path $Out $Variant
if (Test-Path -LiteralPath $stage) { throw 'Use an unused variant name.' }
$app = 'Flipside.Checks'
$frozen = "$Out/frozen"
$rsp = "$Out/seed/obj/$app/release_win-x64/native/$app.ilc.rsp"
$inputDll = "$frozen/$app.dll"
if ($Seed) {
    if (Test-Path -LiteralPath $Out) { throw 'Seed into a new directory.' }
    if (!$GameDir -or !$ChecksDir) { throw '-Seed requires -GameDir and -ChecksDir.' }
    $GameDir = (Resolve-Path -LiteralPath $GameDir).ProviderPath
    $ChecksDir = (Resolve-Path -LiteralPath $ChecksDir).ProviderPath
    $null = Get-Item -LiteralPath "$GameDir/wind-assets/Flipside.catalog","$GameDir/Flipside.Game.dll",
        "$ChecksDir/ReplayChecks.cs","$ChecksDir/PerformanceChecks.cs","$ChecksDir/Fixtures/track1-dual.inputs"
    $null = New-Item -ItemType Directory $Out
    $options = @("$PSScriptRoot/$app.csproj",'-c','Release','-r','win-x64',
        "-p:ChecksDir=$ChecksDir","-p:GameDir=$GameDir",'-p:RuntimeFrameworkVersion=11.0.1')
    $core = Invoke-GameBuild "$Out/core.log" dotnet (@('build') + $options + @(
        '--artifacts-path',"$Out/core",'--self-contained','false','-p:UseAppHost=false','-o',$frozen))
    $native = Invoke-GameBuild "$Out/publish.log" dotnet (@('publish') + $options + @(
        '--artifacts-path',"$Out/seed",'--self-contained','true','-p:PublishAot=true',
        '-p:IlcInstructionSet=x86-64-v2','-p:IlcGenerateMapFile=true','-o',"$Out/na"))
    Copy-Item -LiteralPath "$GameDir/wind-assets" -Destination $frozen -Recurse
    $null = New-Item -ItemType Directory "$frozen/Fixtures"
    Copy-Item -Path "$ChecksDir/Fixtures/*-dual.inputs" -Destination "$frozen/Fixtures"
    Copy-Item -LiteralPath "$frozen/Fixtures","$frozen/wind-assets" -Destination "$Out/na" -Recurse
    $assemblies = Get-ChildItem $frozen -File -Filter '*.dll'
    $inputs = [ordered]@{}
    foreach ($file in Get-ChildItem $frozen -File -Recurse | Sort-Object FullName) {
        $inputs[[IO.Path]::GetRelativePath($frozen, $file.FullName).Replace('\','/')] = Get-GameHash $file.FullName
    }
    [ordered]@{
        core_build_ms = $core
        core_il_bytes = (Get-Item $inputDll).Length
        core_managed_bytes = ($assemblies | Measure-Object Length -Sum).Sum
        native_publish_ms = $native
        native_exe_bytes = (Get-Item "$Out/na/$app.exe").Length
        native_sha256 = Get-GameHash "$Out/na/$app.exe"
        replay_source = Get-GameHash "$ChecksDir/ReplayChecks.cs"
        performance_source = Get-GameHash "$ChecksDir/PerformanceChecks.cs"
        inputs = $inputs
    } | ConvertTo-Json -Depth 4 | Set-Content "$Out/seed.json" -Encoding utf8
}

$receipt = Get-Content "$Out/seed.json" -Raw | ConvertFrom-Json -AsHashtable
foreach ($file in $receipt.inputs.Keys) {
    if ((Get-GameHash "$frozen/$file") -ne $receipt.inputs[$file]) { throw "Input changed: $file" }
}
$digest = Get-GameHash $inputDll
$flags = Get-Content -LiteralPath $rsp
if ((Get-GameHash $flags[0].Trim('"')) -ne $digest -or !($flags -contains '-O') -or
    !($flags -contains '--instruction-set:x86-64-v2') -or !($flags -contains '--targetarch:x64') -or
    !($flags -contains '--targetos:win')) { throw 'NativeAOT input or option mismatch.' }
$export = Invoke-GameBuild "$stage-export.log" dotnet @($Tool,$inputDll,'--platform','windows',
    '--target','x64','-o',"$stage/project")
$meta = Get-Content -LiteralPath "$stage/project/windaot.json" -Raw | ConvertFrom-Json
if ($meta.assemblies[0].Sha256 -ne $digest -or $meta.runtimePack.rid -ne 'win-x64' -or
    $meta.runtimePack.origin -ne 'source' -or $meta.runtimePack.baseVersion -ne '11.0.1' -or
    !$meta.invariantGlobalization -or !$meta.ilDiet) { throw 'WindAOT input or configuration mismatch.' }
$save = $env:CFLAGS, $env:CXXFLAGS, $env:LDFLAGS
try {
    $env:CFLAGS = '/arch:SSE4.2 /fp:precise /Z7'
    $env:CXXFLAGS = $env:CFLAGS
    $env:LDFLAGS = '/DEBUG:FULL /INCREMENTAL:NO'
    $configure = Invoke-GameBuild "$stage-configure.log" cmake @('-S',"$stage/project",'-B',"$stage/build",
        '-G','Ninja','-DCMAKE_BUILD_TYPE=Release','-DWINDAOT_BUILD_ARCH=x64','-DDN2CPP_USE_CURL=OFF',
        '-DDN2CPP_GC_BACKEND=unity')
    $compile = Invoke-GameBuild "$stage-build.log" cmake @('--build',"$stage/build",'--target','app','--parallel',"$Jobs")
} finally {
    $env:CFLAGS, $env:CXXFLAGS, $env:LDFLAGS = $save
}
$bin = "$stage/build/bin"
Copy-Item -LiteralPath "$frozen/Fixtures","$frozen/wind-assets" -Destination $bin -Recurse -Force
$cpp = Get-ChildItem "$stage/project/generated" -Recurse -File -Filter '*.cpp'
$headers = Get-ChildItem "$stage/project/generated" -Recurse -File -Include '*.h','*.hpp','*.inc'
[ordered]@{
    tool = $meta.version
    jobs = $Jobs
    export_ms = $export
    configure_ms = $configure
    compile_ms = $compile
    cpp_files = $cpp.Count
    cpp_bytes = ($cpp | Measure-Object Length -Sum).Sum
    header_bytes = ($headers | Measure-Object Length -Sum).Sum
    exe_bytes = (Get-Item "$bin/$app.exe").Length
    sha256 = Get-GameHash "$bin/$app.exe"
} | ConvertTo-Json | Set-Content "$stage/build.json" -Encoding utf8
Get-Content "$stage/build.json"
