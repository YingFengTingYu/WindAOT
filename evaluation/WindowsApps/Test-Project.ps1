#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Out,
    [ValidateSet('x86','x64','arm64')][string]$Arch = 'x64',
    [ValidateRange(1,32)][int]$Jobs = 2
)
$ErrorActionPreference = 'Stop'
$Tool = (Resolve-Path -LiteralPath $Tool).Path
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Choose a new directory. Already exists: $Out" }
$source = Join-Path $Out 'input'
$export = Join-Path $Out 'project'
$result = Join-Path $Out 'activation'
$null = New-Item -ItemType Directory -Path $source
foreach ($name in 'Contracts.csproj','Package.appxmanifest','View.cs','rd.xml','roots.xml') {
    Copy-Item -LiteralPath "$PSScriptRoot\Contracts\$name" -Destination $source
}
$templates = (Resolve-Path "$PSScriptRoot\..\..\src\WindAOT\templates\windows").Path
python -B -c "import sys, pathlib; sys.path.insert(0, sys.argv[1]); import build; build.icons(pathlib.Path(sys.argv[2]), 'uwp')" $templates "$source\Assets"
if ($LASTEXITCODE) { throw 'Test asset preparation failed' }

# Exercise SDK selection and the project minimum without tool-specific
# project flags. MSBuild can add a second, Universal, device family.
dotnet $Tool "$source\Contracts.csproj" --windows-model uap --target $Arch --jobs $Jobs -o $export
if ($LASTEXITCODE) { throw 'UWP project export failed' }
$info = Get-Content -LiteralPath "$export\windaot.json" -Raw | ConvertFrom-Json
$project = $info.windowsPackage.project
if ($info.targetProfile.appModel -ne 'uwp' -or $info.targetProfile.deviceFamily -ne 'Windows.Desktop' -or
    $info.targetProfile.minOS -ne '10.0.19041.0' -or $project.rid -ne "win-$Arch" -or
    $info.runtimePack.rid -ne $project.rid -or !$project.publishAot -or !$project.useUwp -or
    $info.runtimeDirectives.Count -ne 1 -or $info.runtimeDirectives[0].methods -ne 1 -or
    $project.rootAssemblies.Count -ne 0 -or $project.descriptorSha256.Count -ne 1 -or
    $project.descriptorSha256[0] -ne (Get-FileHash -LiteralPath "$source\roots.xml").Hash -or
    $info.runtimeDirectives[0].sha256 -ne (Get-FileHash -LiteralPath "$source\rd.xml").Hash) {
    throw 'Wrong UWP build settings or reflection inputs'
}
python -B "$export\windows\build.py" --diagnostics --jobs $Jobs
if ($LASTEXITCODE) { throw 'UWP project build failed' }
if ($Arch -eq 'arm64') { Write-Output "CROSS-LINK Contracts $Arch"; return }
& "$PSScriptRoot\Activate.ps1" -Appx "$export\build-$Arch\Contracts-$Arch.appx" -Out $result
$lines = Get-Content -LiteralPath "$result\windaot-stdout.txt"
foreach ($expected in 'PASS AppContext runtime configuration',
    'PASS RdXmlFile TrimmerRootDescriptor DynamicDependency DynamicallyAccessedMembers','PASS projected view') {
    if ($lines -cnotcontains $expected) { throw "Missing project completion record $expected" }
}
Write-Output "PASS Contracts $Arch"
