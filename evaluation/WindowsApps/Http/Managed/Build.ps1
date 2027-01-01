#requires -Version 7.2
param(
    [ValidateSet('8.0','8.1')][string]$Sdk = '8.0',
    [ValidateSet('x64','x86','arm32')][string]$Arch = 'x64',
    [string]$Tool = $env:WINDAOT_TOOL,
    [string]$Kits = $env:WINDAOT_WINDOWS_KITS,
    [string]$Clang = $env:WINDAOT_CLANG_CL,
    [string]$ArmCompiler = $env:WINDAOT_ARM_COMPILER,
    [string]$ArmPack = $env:WINDAOT_ARM_PACK,
    [string]$Root = "$PSScriptRoot/../../../../artifacts/store-http/managed",
    [ValidateRange(1,64)][int]$Jobs = 2,
    [switch]$ReuseExport,
    [switch]$ExportOnly
)
$ErrorActionPreference = 'Stop'
$Root = [IO.Path]::GetFullPath($Root, $PWD.ProviderPath)
$id = $Sdk.Replace('.', '')
$dir = "$Root/Store$id-$Arch"
if (!$ReuseExport) {
    if (!$Tool) { throw 'Supply -Tool or set WINDAOT_TOOL to a WindAOT CLI DLL.' }
    dotnet publish "$PSScriptRoot/HttpProbe.csproj" -c Release --artifacts-path "$Root/obj" -o "$Root/probe" -p:UseAppHost=false
    if ($LASTEXITCODE) { throw 'Managed build failed.' }
    $extra = @()
    if ($Arch -eq 'arm32') {
        if (!$ArmPack) { throw 'Supply a trusted win-arm runtime with -ArmPack.' }
        $extra += '--external-runtime-pack', $ArmPack
    }
    dotnet $Tool "$Root/probe/HttpProbe.dll" --platform windows --windows-model store --target $Arch --windows-sdk $Sdk --windows-package "WindAOT.Http$id.$Arch" --windows-publisher "CN=WindAOT Development" --windows-internet-client @extra -o $dir
    if ($LASTEXITCODE) { throw 'WindAOT export failed. Use a new directory for a fresh export.' }
}

[xml]$manifest = Get-Content -LiteralPath "$dir/AppxManifest.xml" -Raw
$caps = $manifest.DocumentElement.SelectNodes("*[local-name()='Capabilities']/*")
if ($caps.Count -ne 1 -or $caps[0].LocalName -ne 'Capability' -or $caps[0].GetAttribute('Name') -ne 'internetClient') {
    throw 'Expected only the internetClient capability in the generated AppX manifest.'
}
if ($ExportOnly) { return }

$api = if ($Sdk -eq '8.0') { '6.2.0' } else { '6.3.0' }
$list = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) "Windows Kits/10/App Certification Kit/SupportedAPIsXML-$api.xml"
$compiler = if ($Arch -eq 'arm32') { '--arm-compiler', $ArmCompiler } else { '--clang', $Clang }
py -3 -B "$dir/windows/build.py" --kits $Kits @compiler --api-list $list --diagnostics --jobs $Jobs
if ($LASTEXITCODE) { throw 'Windows Store cross-build failed.' }
