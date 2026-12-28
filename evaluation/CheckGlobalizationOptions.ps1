#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][string] $Out
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$targets = Join-Path (Split-Path $Tool) 'WindAOT.targets'
if (!(Test-Path -LiteralPath $targets)) { throw 'Missing WindAOT.targets next to the published tool.' }
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Use a new verification directory.' }
$null = New-Item -ItemType Directory -Path $Out
$app = (New-Item -ItemType Directory -Path "$Out/managed app").FullName
$project = "$app/Probe.csproj"
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <UseAppHost>false</UseAppHost>
    <InvariantGlobalization>true</InvariantGlobalization>
    <PredefinedCulturesOnly>false</PredefinedCulturesOnly>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath $project -Encoding utf8NoBOM
'System.Console.WriteLine("probe");' | Set-Content -LiteralPath "$app/Program.cs" -Encoding utf8NoBOM

function Invoke-OptionCheck([string] $Name, [string[]] $Options, [int] $Exit = 0) {
    $executable = 'dotnet'
    if ($Options[0] -ceq $Tool -and [IO.Path]::GetExtension($Tool) -ne '.dll') {
        $executable = $Tool
        $Options = $Options[1..($Options.Length - 1)]
    }
    & $executable @Options *> "$Out/$Name.log"
    if ($LASTEXITCODE -ne $Exit) {
        Get-Content -LiteralPath "$Out/$Name.log" -Tail 8
        throw "Unexpected exit code for $Name."
    }
}
function Assert-Options([string] $Report, [bool] $Invariant, [bool] $Predefined) {
    $value = Get-Content -LiteralPath $Report -Raw | ConvertFrom-Json
    if ($value.invariantGlobalization -isnot [bool] -or $value.invariantGlobalization -ne $Invariant -or
        $value.predefinedCulturesOnly -isnot [bool] -or $value.predefinedCulturesOnly -ne $Predefined) {
        throw "Wrong globalization settings in $Report"
    }
}

$native = "$Out/native project"
$msbuild = @('msbuild', $project, '-nologo', '-m:1', '-nr:false', '-p:Configuration=Release',
    '-p:UseSharedCompilation=false', '-p:NuGetAudit=false', "-p:CustomAfterMicrosoftCommonTargets=$targets",
    "-p:WindAOTOutput=$native", '-p:WindAOTTarget=x86')
Invoke-OptionCheck 'managed' ($msbuild + @('-restore', '-t:Build'))
if (Test-Path -LiteralPath $native) { throw 'Ordinary Build triggered a native export.' }
Invoke-OptionCheck 'target' ($msbuild + '-t:WindAOT')
Assert-Options "$native/windaot.json" $true $false
if ((Get-Content -LiteralPath "$native/windaot.json" -Raw | ConvertFrom-Json).target -cne 'x86') {
    throw 'MSBuild did not pass the requested target architecture.'
}
if (!(Select-String -LiteralPath "$Out/target.log" -SimpleMatch -Quiet 'InvariantGlobalization=True (cli), PredefinedCulturesOnly=False (cli)')) {
    throw 'MSBuild did not pass the explicit properties.'
}

# Keep the SDK output untouched. Resolve switches from matching sidecars
# for a private copy of the same application.
$dll = "$Out/Probe.dll"
Copy-Item -LiteralPath "$app/bin/Release/net11.0/Probe.dll" -Destination $dll
$sidecar = [IO.Path]::ChangeExtension($dll, '.runtimeconfig.json')
$check = @($Tool, $dll, '--check', '--jobs', '1')
Invoke-OptionCheck 'default' ($check + @('--report', "$Out/default"))
Assert-Options "$Out/default/summary.json" $false $false
'{"runtimeOptions":{"configProperties":{"System.Globalization.Invariant":true}}}' |
    Set-Content -LiteralPath $sidecar -Encoding utf8NoBOM
Invoke-OptionCheck 'configured' ($check + @('--report', "$Out/configured"))
Assert-Options "$Out/configured/summary.json" $true $true
'{"runtimeOptions":{"configProperties":{"System.Globalization.Invariant":"true","System.Globalization.PredefinedCulturesOnly":"true"}}}' |
    Set-Content -LiteralPath $sidecar -Encoding utf8NoBOM
Invoke-OptionCheck 'override' ($check + @('--invariant-globalization', 'false', '--report', "$Out/override"))
Assert-Options "$Out/override/summary.json" $false $true

'{"runtimeOptions":{"configProperties":{"System.Globalization.Invariant":true,"System.Globalization.Invariant":false}}}' |
    Set-Content -LiteralPath $sidecar -Encoding utf8NoBOM
Invoke-OptionCheck 'duplicate' $check 2
if (!(Select-String -LiteralPath "$Out/duplicate.log" -SimpleMatch -Quiet "Duplicate property 'System.Globalization.Invariant'")) {
    throw 'Missing duplicate switch diagnostic.'
}
Invoke-OptionCheck 'invalid' ($check + @('--predefined-cultures-only', 'yes')) 2
if (!(Select-String -LiteralPath "$Out/invalid.log" -SimpleMatch -Quiet 'Use --predefined-cultures-only true or false.')) {
    throw 'Missing invalid switch diagnostic.'
}
Write-Output 'PASS explicit MSBuild target, runtime configuration, CLI precedence and diagnostics'
