#requires -Version 7.2
# Compare an SDK-style publish with a standalone executable, using the same managed IL.
# Both tools receive the same IL. Native compilation of the exports is a separate step.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Managed,
    [Parameter(Mandatory)][string] $Candidate,
    [Parameter(Mandatory)][string] $Out,
    [string] $InputAssembly,
    [string] $CoreLib,
    [switch] $IncludeNoILDiet,
    [switch] $AllowManagedAppHost
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version Latest
. "$PSScriptRoot/BootstrapHost.ps1"
$platform = Get-BootstrapPlatform
$Managed = (Resolve-Path -LiteralPath $Managed).ProviderPath
$Candidate = (Resolve-Path -LiteralPath $Candidate).ProviderPath
$dll = (Resolve-Path -LiteralPath "$Managed/windaot.dll").ProviderPath
$launcher = if ($IsWindows) { 'windaot.exe' } else { 'windaot' }
$exe = (Resolve-Path -LiteralPath "$Candidate/$launcher").ProviderPath
$hasManagedDll = [IO.File]::Exists("$Candidate/windaot.dll")
if (!$AllowManagedAppHost -and $hasManagedDll) {
    throw 'Use a standalone native compiler directory. For managed apphost comparisons pass -AllowManagedAppHost.'
}
Assert-BootstrapLauncher $exe
$Out = Get-BootstrapOutput $Out @($Managed, $Candidate)
$expectedVersion = Get-BootstrapVersion $dll
# The default run must exercise the candidate's own framework discovery.
# Only an explicit -CoreLib may override it on both sides.
$reference = $null
if ($CoreLib) {
    $CoreLib = (Resolve-Path -LiteralPath $CoreLib).ProviderPath
    $reference = $CoreLib
} elseif (!$hasManagedDll) {
    $reference = "$Candidate/framework/System.Private.CoreLib.dll"
}
$coreHash = $null
if ($reference) {
    Assert-BootstrapCoreLib $reference
    $coreHash = Get-Digest $reference
}
$null = [IO.Directory]::CreateDirectory($Out)

if ($InputAssembly) {
    $InputAssembly = (Resolve-Path -LiteralPath $InputAssembly).ProviderPath
} else {
    $probe = [IO.Directory]::CreateDirectory("$Out/probe").FullName
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <UseAppHost>false</UseAppHost>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath "$probe/Probe.csproj" -Encoding utf8NoBOM
    @'
static class Program
{
    static T Last<T>(T[] array) => array[array.Length - 1];
    public static int Main() => Last(new[] { 11, 42 }) - 42;
    static int Unused() => -1;
}
'@ | Set-Content -LiteralPath "$probe/Program.cs" -Encoding utf8NoBOM
    & dotnet build "$probe/Probe.csproj" -c Release -m:1 -nr:false --disable-build-servers `
        -p:UseSharedCompilation=false -p:NuGetAudit=false -o "$probe/bin" *> "$Out/build.log"
    if ($LASTEXITCODE) { throw "Probe build failed. See $Out/build.log" }
    $InputAssembly = (Resolve-Path -LiteralPath "$probe/bin/Probe.dll").ProviderPath
}

$common = @($InputAssembly, '--platform', $platform, '--target', 'x64', '--jobs', '1', '--closure')
$inputHash = Get-Digest $InputAssembly
if ($CoreLib) { $common += '-r', $CoreLib }

$runs = [Collections.Generic.List[object]]::new()
$errors = [Collections.Generic.List[string]]::new()
$diff = [Collections.Generic.List[object]]::new()
$checks = [Collections.Generic.List[object]]::new()

function Invoke-HostCheck([string] $Side, [string] $Step, [string[]] $Options, [int] $Expected = 0) {
    $name = "$Side-$Step"
    $log = "$Out/$name"
    if ($Side -eq 'managed') { & dotnet $dll @Options 1> "$log.out" 2> "$log.err" }
    else { & $exe @Options 1> "$log.out" 2> "$log.err" }
    $exitCode = $LASTEXITCODE
    $runs.Add([ordered]@{ name = $name; options = $Options; expected = $Expected; exitCode = $exitCode })
    if ($exitCode -ne $Expected) {
        $errors.Add("$name exited $exitCode (expected $Expected). See $log.err")
        return $false
    }
    return $true
}

function Get-TreeHashes([string] $Root, [switch] $Payload) {
    $hashes = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    $folder = if ($Payload) { "$Root/templates" } else { $Root }
    if (![IO.Directory]::Exists($folder)) { $errors.Add("Missing folder $folder"); return ,$hashes }
    foreach ($file in [IO.Directory]::EnumerateFiles($folder, '*', [IO.SearchOption]::AllDirectories)) {
        $hashes.Add([IO.Path]::GetRelativePath($Root, $file).Replace('\', '/'), (Get-Digest $file))
    }
    if ($Payload) {
        foreach ($file in 'windaot-runtime.zip','Dn2Cpp.Runtime.dll','DnBrotli.dll','DnHttp.dll','DnZlib.dll','DnZstd.dll',
            'DnZlib.NOTICES.txt','DnZstd.NOTICES.txt','Mono.Cecil.LICENSE.txt','WindAOT.targets') {
            if (![IO.File]::Exists("$Root/$file")) { $errors.Add("Missing payload $Root/$file"); continue }
            $hashes.Add($file, (Get-Digest "$Root/$file"))
        }
    }
    return ,$hashes
}

function Compare-Trees([string] $Step, $Left, $Right) {
    $keys = [Collections.Generic.SortedSet[string]]::new($Left.Keys, [StringComparer]::Ordinal)
    $keys.UnionWith($Right.Keys)
    $before = $diff.Count
    foreach ($key in $keys) {
        $a = if ($Left.ContainsKey($key)) { $Left[$key] }
        $b = if ($Right.ContainsKey($key)) { $Right[$key] }
        if ($a -cne $b) { $diff.Add([ordered]@{ step = $Step; path = $key; managed = $a; candidate = $b }) }
    }
    Write-Host "$Step compared $($keys.Count) files, $($diff.Count - $before) differences"
}

function Test-Output([string] $Name, [bool] $Check, [bool] $Trim, $Hashes) {
    $folder = "$Out/$Name"
    if ($Check) {
        $info = Get-Content -LiteralPath "$folder/summary.json" -Raw | ConvertFrom-Json
        $closure = 'closure'
        $stage = 'check'
        $version = $info.tool
        $first = $info.inputs[0]
        if (!$info.passedStaticAnalysis -or $info.measurement.runStatus -cne 'completed' -or
            $info.measurement.recordedGapCount -ne '0' -or $info.measurement.failedBodyCount -ne '0' -or
            $info.measurement.symbolAuditStatus -cne 'executed' -or !$Hashes.ContainsKey('s0-bodies.tsv')) {
            throw 'Incomplete static analysis.'
        }
    } else {
        $info = Get-Content -LiteralPath "$folder/windaot.json" -Raw | ConvertFrom-Json
        $closure = 'generated/closure'
        $stage = 'emit'
        $version = $info.version
        $first = $info.assemblies[0]
        if ($info.standard -cne 'c++11' -or $info.interpreter -ne $false -or $info.translationUnits -lt 1 -or
            $info.translationUnits -ne @(Get-ChildItem -LiteralPath "$folder/generated" -File -Filter 'generated*.cpp').Count) {
            throw 'Invalid C++11 project metadata.'
        }
        foreach ($key in 'generated/generated.cpp','generated/generated.h','native/runtime/CMakeLists.txt','CMakeLists.txt','BUILD.md') {
            if (!$Hashes.ContainsKey($key) -or !(Get-Item -LiteralPath "$folder/$key").Length) { throw "Missing or empty $key" }
        }
        if ($Hashes.ContainsKey('Build.ps1') -ne $IsWindows -or ($IsLinux -and $info.win32Resources -ne 0)) {
            throw "Project files do not match the $platform target."
        }
        # Verify the files on disk, including entries omitted from a faulty SHA256SUMS.
        $manifest = [Text.StringBuilder]::new()
        foreach ($key in $Hashes.Keys) {
            if ($key -cne 'SHA256SUMS') { $null = $manifest.Append($Hashes[$key]).Append('  ').Append($key).Append([char]10) }
        }
        if ([IO.File]::ReadAllText("$folder/SHA256SUMS") -cne $manifest.ToString()) { throw 'Invalid SHA256SUMS.' }
    }

    if ($info.platform -cne $platform -or $info.target -cne 'x64' -or $info.framework -notmatch '^11[.]' -or
        $version -cne $expectedVersion) { throw "Unexpected compiler or target in $Name." }
    foreach ($table in 'types','methods','definitions','modules') {
        if (!(Get-Item -LiteralPath "$folder/$closure/$table.tsv").Length) { throw "Empty closure table $table" }
    }
    $summary = Get-Content -LiteralPath "$folder/$closure/summary.json" -Raw | ConvertFrom-Json
    $modules = @(Import-Csv -LiteralPath "$folder/$closure/modules.tsv" -Delimiter ([char]9))
    $core = @($modules | Where-Object assembly -ceq 'System.Private.CoreLib')
    if ($first.sha256 -ne $inputHash -or $info.ilDiet -ne $Trim -or $summary.stage -cne $stage -or
        $summary.schema -ne 1 -or $summary.bodies -lt 1 -or $modules[0].assembly -cne $first.name -or $core.Count -ne 1 -or
        ($coreHash -and $core[0].sha256 -ne $coreHash) -or (!$Trim -and $modules[0].sha256 -ne $inputHash) -or
        $Hashes.ContainsKey("$closure/tokens.tsv") -ne $Trim) { throw 'Unexpected input, target CoreLib, trimming or closure.' }

    $checks.Add([ordered]@{
        name = $Name; tool = $version; framework = $info.framework; coreLibSha256 = $core[0].sha256
        inputModuleSha256 = $modules[0].sha256; bodies = $summary.bodies; files = $Hashes.Count
    })
}

$other = if ($IsWindows) { 'linux' } else { 'windows' }
foreach ($side in 'managed','candidate') {
    if ((Invoke-HostCheck $side 'version' @('--version')) -and
        [IO.File]::ReadAllText("$Out/$side-version.out").Trim() -cne $expectedVersion) {
        $errors.Add("Unexpected $side version. Expected $expectedVersion.")
    }
    if ((Invoke-HostCheck $side 'help' @('--help')) -and
        !(Select-String -LiteralPath "$Out/$side-help.out" -SimpleMatch -Quiet '--closure')) {
        $errors.Add("Incomplete $side help.")
    }
    if ((Invoke-HostCheck $side 'invalid' @('--jobs','0') 2) -and
        !(Select-String -LiteralPath "$Out/$side-invalid.err" -SimpleMatch -Quiet 'positive job count')) {
        $errors.Add("Incorrect $side argument diagnostic.")
    }
    if ((Invoke-HostCheck $side 'wrong-platform' @($InputAssembly,'--platform',$other,'--check') 2) -and
        !(Select-String -LiteralPath "$Out/$side-wrong-platform.err" -SimpleMatch -Quiet 'target OS must match')) {
        $errors.Add("Incorrect $side platform diagnostic.")
    }
}
foreach ($file in 'version.out','version.err','help.out','help.err','invalid.out','invalid.err','wrong-platform.out','wrong-platform.err') {
    if ((Get-Digest "$Out/managed-$file") -cne (Get-Digest "$Out/candidate-$file")) {
        $errors.Add("CLI responses differ for $file.")
    }
}

$payload = Get-TreeHashes $Managed -Payload
Compare-Trees 'payload' $payload (Get-TreeHashes $Candidate -Payload)
$modes = @('diet')
if ($IncludeNoILDiet) { $modes += 'raw' }
foreach ($mode in $modes) {
    foreach ($phase in 'check','project') {
        $check = $phase -eq 'check'
        $trees = @{}
        foreach ($side in 'managed','candidate') {
            $step = "$mode-$phase"
            $name = "$side-$step"
            $options = $common
            if ($mode -eq 'raw') { $options += '--no-ildiet' }
            if ($check) { $options += '--check','--report',"$Out/$name" }
            else { $options += '-o',"$Out/$name" }
            if (!(Invoke-HostCheck $side $step $options)) { continue }
            try {
                $trees[$side] = Get-TreeHashes "$Out/$name"
                Test-Output $name $check ($mode -eq 'diet') $trees[$side]
            } catch { $errors.Add("$name failed validation. $_") }
        }
        if ($trees.Count -eq 2) { Compare-Trees $step $trees.managed $trees.candidate }
    }
}

if ((Get-Digest $InputAssembly) -ne $inputHash -or ($reference -and (Get-Digest $reference) -ne $coreHash)) {
    $errors.Add('A compiler input changed during comparison.')
}
# Record host versions and every differing byte hash, including framework-only JSON changes.
[ordered]@{
    managed = $dll; managedSha256 = Get-Digest $dll
    candidate = $exe; candidateSha256 = Get-Digest $exe
    candidateHasManagedDll = $hasManagedDll; platform = $platform; target = 'x64'; frameworkReference = $reference
    input = $InputAssembly; inputSha256 = $inputHash; coreLib = $CoreLib; coreLibSha256 = $coreHash
    payload = $payload; runs = $runs; checks = $checks; differences = $diff; errors = $errors
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$Out/comparison.json" -Encoding utf8NoBOM
foreach ($record in $checks) { Write-Host "$($record.name) $($record.tool) framework $($record.framework) bodies $($record.bodies)" }
if ($errors.Count -or $diff.Count) {
    $errors | ForEach-Object { Write-Warning $_ }
    $diff | Select-Object -First 20 | ForEach-Object { Write-Warning "$($_.step) differs at $($_.path)" }
    throw "Bootstrap comparison failed. See $Out/comparison.json"
}
if ($hasManagedDll) { Write-Output "PASS managed apphost comparison only. See $Out/comparison.json" }
else { Write-Output "PASS bootstrap comparison. See $Out/comparison.json" }
