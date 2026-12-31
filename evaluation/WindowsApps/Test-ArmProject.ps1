#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Template,
    [Parameter(Mandatory)][string]$Out,
    [Parameter(Mandatory)][string]$VcTools,
    [Parameter(Mandatory)][string]$SdkRoot,
    [Parameter(Mandatory)][string]$SdkLibRoot,
    [Parameter(Mandatory)][string]$Vclibs,
    [string]$ExternalRuntimePack,
    [string]$Sdk = '10.0.22621.0',
    [ValidateSet('net10.0','net11.0')][string]$Framework = 'net10.0',
    [ValidateRange(1,32)][int]$Jobs = 2
)
$ErrorActionPreference = 'Stop'
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Choose a new directory. Already exists: $Out" }
$source = Join-Path $Out 'input'
$export = Join-Path $Out 'project'
$override = if ($Framework -eq 'net11.0') { @('--framework', $Framework) }
python -B "$PSScriptRoot\modern.py" --template $Template --output $source --name ArmCore --sdk $Sdk @override
if ($LASTEXITCODE) { throw 'Template expansion failed' }
$original = Get-Content -LiteralPath "$source.template.json" -Raw | ConvertFrom-Json -AsHashtable
$flags = @('--windows-model','uwp','--target','arm32','--windows-toolset','v143','--windows-sdk',$Sdk,
    '--winmd',"$SdkRoot\UnionMetadata\$Sdk\Windows.winmd",'--jobs',$Jobs,'-o',$export)
if ($ExternalRuntimePack) { $flags += @('--external-runtime-pack', $ExternalRuntimePack) }
dotnet $Tool "$source\ArmCore.csproj" @flags
if ($LASTEXITCODE) { throw 'ARM32 project export failed' }
foreach ($item in $original.files.GetEnumerator()) {
    if ((Get-FileHash -LiteralPath (Join-Path $source $item.Key)).Hash -ne $item.Value.output) {
        throw "Changed project input: $($item.Key)"
    }
}
$info = Get-Content -LiteralPath "$export\windaot.json" -Raw | ConvertFrom-Json
$project = $info.windowsPackage.project
if ($info.target -ne 'arm32' -or $info.targetProfile.appModel -ne 'uwp' -or
    $info.targetProfile.deviceFamily -ne 'Windows.Universal' -or $info.targetProfile.windowsSdk -ne $Sdk -or
    $info.targetProfile.minOS -ne '10.0.19041.0' -or $project.rid -ne 'win-arm' -or
    $project.ilLinkRuntimePack -ne 'WindAOT.Runtime.win-arm' -or !$project.useUwp -or !$project.publishAot -or
    $project.targetFramework -ne "$Framework-windows$Sdk" -or $info.runtimePack.rid -ne $project.rid -or
    ($info.runtimePack.origin -eq 'external') -ne [bool]$ExternalRuntimePack) {
    throw 'Wrong SDK, project or BCL selection'
}
python -B "$export\windows\build.py" --diagnostics --jobs $Jobs --vc-tools $VcTools --sdk-root $SdkRoot --sdk-lib-root $SdkLibRoot --vclibs $Vclibs
if ($LASTEXITCODE) { throw 'ARM32 native build failed' }
python -B "$PSScriptRoot\evidence.py" --export $export --output "$Out\evidence.json"
if ($LASTEXITCODE) { throw 'Unexpected ARM32 package' }
Write-Output "CROSS-LINK ArmCore $Framework ARM32"
