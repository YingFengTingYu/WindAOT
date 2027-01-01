# Run in the same x64 MSVC developer shell for all variants.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Out,
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9_]*$')][string] $Variant,
    [switch] $Seed,
    [string] $PublicInputs,
    [switch] $Probes,
    [switch] $ResourceProbes,
    [string] $SimulationRoot,
    [ValidateRange(1,64)][int] $Jobs = 4
)
$ErrorActionPreference = 'Stop'
$Out = [IO.Path]::GetFullPath($Out)
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
if ($env:VSCMD_ARG_TGT_ARCH -ne 'x64') { throw 'Open the x64 developer shell.' }
if ($Variant -in 'seed','frozen','na','native','coreclr') { throw 'Choose another variant name.' }
foreach ($name in 'dotnet.exe','cl.exe','link.exe','cmake.exe','ninja.exe') {
    if (!(Get-Command $name -ErrorAction SilentlyContinue)) { throw "Missing $name" }
}
foreach ($key in 'CL','_CL_','LINK','_LINK_') {
    if ([Environment]::GetEnvironmentVariable($key)) { throw "Remove the $key override for this run." }
}

$times = [ordered]@{}
function Invoke-WindPerfStep {
    param([string] $Log, [string] $Program, [string[]] $Options)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & $Program @Options *> $Log
    $times[[IO.Path]::GetFileNameWithoutExtension($Log)] = $watch.Elapsed.TotalSeconds
    if ($LASTEXITCODE) {
        Get-Content -LiteralPath $Log -Tail 12
        throw "$Program failed. See $Log."
    }
}
$frozen = "$Out/frozen/WindPerf.dll"
$bin = "$Out/seed/bin/WindPerf/release_win-x64"
$rsp = "$Out/seed/obj/WindPerf/release_win-x64/native/WindPerf.ilc.rsp"
$stage = Join-Path $Out $Variant
if (Test-Path -LiteralPath $stage) { throw 'Use an unused variant name.' }
if ($Seed) {
    if (Test-Path -LiteralPath $Out) { throw 'Seed into a new directory.' }
    $null = New-Item -ItemType Directory "$Out/frozen" -Force
    $props = @()
    if (($Probes -and ($PublicInputs -or $SimulationRoot)) -or ($PublicInputs -and $SimulationRoot) -or
        ($ResourceProbes -and ($Probes -or $PublicInputs -or $SimulationRoot))) {
        throw 'Choose one set of inputs per seed.'
    }
    if ($Probes) { $props += '-p:PerfProbes=true' }
    if ($ResourceProbes) { $props += '-p:PerfResources=true' }
    if ($SimulationRoot) {
        $SimulationRoot = (Resolve-Path -LiteralPath $SimulationRoot).ProviderPath
        $sim = 'MoleWorld.Simulation'
        $checks = "$SimulationRoot/tests/$sim.Tests"
        Invoke-WindPerfStep "$Out/simulation.log" dotnet @('build', "$SimulationRoot/src/$sim/$sim.csproj",
            '-c','Release','--artifacts-path',"$Out/sim-obj",'-o',"$Out/sim")
        $props += "-p:SimulationLibrary=$Out/sim/$sim.dll", "-p:SimulationChecks=$checks"
    }
    if ($PublicInputs) {
        $props += "-p:PublicInputs=$((Resolve-Path -LiteralPath $PublicInputs).ProviderPath)"
    }
    Invoke-WindPerfStep "$Out/publish.log" dotnet (@('publish',"$PSScriptRoot/WindPerf.csproj",
        '--artifacts-path',"$Out/seed",'-c','Release','-r','win-x64','--self-contained','true',
        '-p:PublishAot=true','-p:RuntimeFrameworkVersion=11.0.1','-p:IlcInstructionSet=x86-64-v2',
        '-p:IlcGenerateMapFile=true','-o',"$Out/na") + $props)
    # Freeze the exact input to ILC. No adjacent framework assemblies.
    $managed = (Get-Content -LiteralPath $rsp -First 1).Trim('"')
    Copy-Item -LiteralPath $managed,"$bin/WindPerf.runtimeconfig.json" -Destination "$Out/frozen"
    if ($SimulationRoot) {
        Copy-Item -LiteralPath "$bin/$sim.dll" -Destination "$Out/frozen"
    }
} elseif ($PublicInputs -or $Probes -or $SimulationRoot) {
    throw 'Select inputs only with -Seed. Other builds reuse the frozen IL.'
}
$digest = (Get-FileHash -LiteralPath $frozen).Hash
$options = Get-Content -LiteralPath $rsp
if ((Get-FileHash -LiteralPath $options[0].Trim('"')).Hash -ne $digest -or
    (Get-FileHash -LiteralPath "$bin/WindPerf.dll").Hash -ne $digest -or
    !($options -contains '-O') -or !($options -contains '--instruction-set:x86-64-v2')) {
    throw 'Unexpected ILC inputs or flags.'
}
Invoke-WindPerfStep "$stage-export.log" dotnet @($Tool,$frozen,'--platform','windows',
    '--target','x64','-o',"$stage/project")
$meta = Get-Content -LiteralPath "$stage/project/windaot.json" -Raw | ConvertFrom-Json
if ($meta.assemblies[0].Sha256 -ne $digest -or $meta.runtimePack.rid -ne 'win-x64' -or
    $meta.runtimePack.origin -ne 'source' -or $meta.runtimePack.baseVersion -ne '11.0.1' -or
    !$meta.invariantGlobalization -or !$meta.ilDiet) {
    throw 'WindAOT input or runtime configuration mismatch.'
}
$save = $env:CFLAGS, $env:CXXFLAGS, $env:LDFLAGS
try {
    $env:CFLAGS = '/arch:SSE4.2 /fp:precise /Z7'
    $env:CXXFLAGS = $env:CFLAGS
    $env:LDFLAGS = '/DEBUG:FULL /INCREMENTAL:NO'
    Invoke-WindPerfStep "$stage-configure.log" cmake @('-S',"$stage/project",'-B',"$stage/build",
        '-G','Ninja','-DCMAKE_BUILD_TYPE=Release','-DWINDAOT_BUILD_ARCH=x64','-DDN2CPP_USE_CURL=OFF',
        '-DDN2CPP_GC_BACKEND=unity')
    Invoke-WindPerfStep "$stage-build.log" cmake @('--build',"$stage/build",'--target','app','--parallel',"$Jobs")
} finally {
    $env:CFLAGS, $env:CXXFLAGS, $env:LDFLAGS = $save
}
$generated = Get-ChildItem -LiteralPath "$stage/project/generated" -File
[ordered]@{
    seconds = $times
    jobs = $Jobs
    ilBytes = (Get-Item -LiteralPath $frozen).Length
    nativeBytes = (Get-Item -LiteralPath "$Out/na/WindPerf.exe").Length
    cppBytes = ($generated | Where-Object Extension -EQ '.cpp' | Measure-Object Length -Sum).Sum
    headerBytes = ($generated | Where-Object Extension -EQ '.h' | Measure-Object Length -Sum).Sum
    windBytes = (Get-Item -LiteralPath "$stage/build/bin/WindPerf.exe").Length
} | ConvertTo-Json | Set-Content -LiteralPath "$stage/build.json" -Encoding utf8
Write-Output "$Variant $($meta.version) IL $digest"
Get-FileHash -LiteralPath "$stage/build/bin/WindPerf.exe","$Out/na/WindPerf.exe"
