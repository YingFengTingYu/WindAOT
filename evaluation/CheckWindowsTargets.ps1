#requires -Version 7.2
# Convert the same managed input with the exact BCL for each Windows toolchain.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][string] $Out,
    [ValidateSet('x64','x86','arm64')][string[]] $Targets = @('x64','x86','arm64'),
    [ValidateRange(1,64)][int] $Jobs = 2,
    [string] $InputAssembly,
    [string] $RuntimePack,
    [hashtable] $RuntimeExports = @{},
    [switch] $NoILDiet
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows) { throw 'Run this check on Windows.' }
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Choose a new output directory." }
$null = [IO.Directory]::CreateDirectory($Out)
function Invoke-Step([string]$Name, [string]$Command, [string[]]$Options) {
    & $Command @Options *> "$Out/$Name.log"
    if ($LASTEXITCODE) { throw "$Name returned $LASTEXITCODE. See $Out/$Name.log" }
}

if (!$InputAssembly) {
    Invoke-Step 'managed' dotnet @('build', "$PSScriptRoot/RuntimePlatform", '-c', 'Release',
        '-m:1', '--disable-build-servers', '-p:NuGetAudit=false', '--artifacts-path', "$Out/artifacts", '-o', "$Out/input")
    $InputAssembly = "$Out/input/RuntimePlatform.dll"
}
$dll = (Resolve-Path -LiteralPath $InputAssembly).ProviderPath
$hash = (Get-FileHash -LiteralPath $dll).Hash
if ($RuntimePack) { $RuntimePack = (Resolve-Path -LiteralPath $RuntimePack).ProviderPath }
$cores = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$os = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
$results = foreach ($target in $Targets) {
    $cpu = $target.ToLowerInvariant()
    $project = "$Out/project-$cpu"
    $options = @($dll, '--platform', 'windows', '--target', $cpu, '-o', $project, '--jobs', "$Jobs")
    if ($RuntimePack) { $options += @('--runtime-pack', $RuntimePack) }
    if ($NoILDiet) { $options += '--no-ildiet' }
    if ([IO.Path]::GetExtension($Tool) -eq '.dll') {
        Invoke-Step "export-$cpu" dotnet (@($Tool) + $options)
    } else {
        Invoke-Step "export-$cpu" $Tool $options
    }
    $manifest = Get-Content -LiteralPath "$project/windaot.json" -Raw | ConvertFrom-Json
    $pack = $manifest.runtimePack
    $minimum = if ($cpu -eq 'arm64') { '10.0' } else { '6.1' }
    if ($manifest.targetProfile.appModel -ne 'desktop' -or $manifest.targetProfile.minOS -ne $minimum) {
        throw "Expected a Windows $minimum desktop export for $cpu."
    }
    if ($manifest.assemblies[0].Sha256 -ne $hash -or $manifest.app -cne 'RuntimePlatform' -or
        $manifest.ilDiet -eq [bool]$NoILDiet -or $manifest.target -cne $cpu -or $manifest.platform -cne 'windows' -or
        $pack.rid -cne "win-$cpu" -or $pack.flavor -cne 'CoreCLR' -or $pack.coreLibSha256 -notmatch '^[a-f0-9]{64}$' -or
        !$cores.Add($pack.coreLibSha256)) {
        throw "Expected an independent RuntimePlatform export and matching CoreLib for win-$cpu."
    }
    $build = "$Out/build-$cpu"
    $flags = @('-NoProfile','-NonInteractive','-File',"$project/Build.ps1",
        '-Arch',$cpu,'-Jobs',"$Jobs",'-BuildDirectory',$build)
    if ($RuntimeExports[$cpu]) { $flags += '-RuntimeExport', $RuntimeExports[$cpu] }
    Invoke-Step "build-$cpu" "$PSHOME/pwsh.exe" $flags
    $image = "$build/bin/RuntimePlatform.exe"
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($image))
    try {
        $machine = [int]$pe.PEHeaders.CoffHeader.Machine
        $header = $pe.PEHeaders.PEHeader
        $osVersion = "$($header.MajorOperatingSystemVersion).$($header.MinorOperatingSystemVersion)"
        $subsystem = "$($header.MajorSubsystemVersion).$($header.MinorSubsystemVersion)"
        if ($osVersion -ne $minimum -or $subsystem -ne $minimum) {
            throw "Expected Windows $minimum for $cpu, got OS $osVersion and subsystem $subsystem."
        }
    }
    finally { $pe.Dispose() }
    if ($machine -ne @{ x86=0x14c; x64=0x8664; arm64=0xaa64 }[$cpu]) { throw "Wrong PE machine for $cpu." }

    $run = $os -eq $cpu -or ($os -eq 'X64' -and $cpu -eq 'x86')
    if ($run) {
        Invoke-Step "run-$cpu" $image @()
        $width = if ($cpu -eq 'x86') { 4 } else { 8 }
        $arch = @{ x86='X86'; x64='X64'; arm64='Arm64' }[$cpu]
        $expected = @("process=$arch", "os=$os", "process64=$($width -eq 8)",
            "system64=$([Environment]::Is64BitOperatingSystem)", "ridData=win-$cpu", "rid=win-$cpu",
            "width=$width", 'target=win')
        $actual = Get-Content -LiteralPath "$Out/run-$cpu.log"
        if (($actual -join '|') -cne ($expected -join '|')) { throw "Runtime facts differ for $cpu. See $Out/run-$cpu.log" }
        Write-Host "PASS $cpu execution, reflection and delegates on $os"
    } else {
        Write-Host "PASS $cpu PE and link. Execution skipped on $os."
    }
    [ordered]@{ cpu=$cpu; machine=$machine; image=(Get-FileHash -LiteralPath $image).Hash; executed=$run
                minOS=$minimum; osVersion=$osVersion; subsystemVersion=$subsystem
                rid=$pack.rid; coreLib=$pack.coreLibSha256; framework=$pack.baseVersion; origin=$pack.origin }
}
if ((Get-FileHash -LiteralPath $dll).Hash -ne $hash) { throw 'Input changed during the test.' }
[ordered]@{ input=$hash; tool=(Get-FileHash -LiteralPath $Tool).Hash; host=$os; targets=@($results) } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$Out/targets.json" -Encoding utf8NoBOM
