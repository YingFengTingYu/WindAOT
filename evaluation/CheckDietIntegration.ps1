#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $OldCli,
    [Parameter(Mandatory)][string] $NewCli,
    [Parameter(Mandatory)][string] $Out
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$OldCli = (Resolve-Path -LiteralPath $OldCli).ProviderPath
$NewCli = (Resolve-Path -LiteralPath $NewCli).ProviderPath
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Choose an unused verification directory.' }
$null = [IO.Directory]::CreateDirectory($Out)

function Build-DietTest([string] $Project, [string] $Name) {
    & dotnet build "$PSScriptRoot/DietIntegration/$Project" -c Release -m:1 -nr:false --disable-build-servers `
        -p:NuGetAudit=false -p:UseSharedCompilation=false --artifacts-path "$Out/build/$Name" `
        -o "$Out/$Name" *> "$Out/$Name.log"
    if ($LASTEXITCODE) {
        Get-Content -LiteralPath "$Out/$Name.log" -Tail 20
        throw "Could not build $Project."
    }
}

# Compile each fixture once, sharing the original IL across all three entry points.
Build-DietTest 'Probe/Probe.csproj' 'managed 样例'
Build-DietTest 'DietIntegration.csproj' 'runner'
& dotnet "$Out/runner/DietIntegration.dll" $OldCli $NewCli "$Out/managed 样例" "$Out/比较 & results"
if ($LASTEXITCODE) { throw 'ILDiet integration comparison failed.' }
