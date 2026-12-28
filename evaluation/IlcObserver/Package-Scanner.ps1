#requires -Version 7.2
using namespace System.Reflection.PortableExecutable

# Check a trusted Build-Observer.ps1 -StageScanner output before copying
# anything. Never load or run the assemblies during packaging.
[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName='Publish')][switch] $Publish,
    [Parameter(Mandatory, ParameterSetName='Verify')][string] $Verify
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$files = @('ilc.dll','ilc.deps.json','ilc.runtimeconfig.json','System.CommandLine.dll',
    'ILCompiler.Compiler.dll','ILCompiler.DependencyAnalysisFramework.dll','ILCompiler.Diagnostics.dll',
    'ILCompiler.MetadataTransform.dll','ILCompiler.RyuJit.dll','ILCompiler.TypeSystem.dll')
$notices = @('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT','SOURCES.txt')
$inputDirectory = if ($Publish) { $env:WindAOTScanSource } else { $Verify }
if (Test-Path -LiteralPath "$inputDirectory/WindAOT.IlcContracts.dll" -PathType Leaf) {
    $files += 'WindAOT.IlcContracts.dll'
}

function Assert-Contents([string] $Path, [string[]] $Names) {
    $dir = Get-Item -LiteralPath $Path -Force
    if (!$dir.PSIsContainer -or $dir.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Expected a scanner directory: $Path"
    }
    $items = @(Get-ChildItem -LiteralPath $Path -Force)
    if ($items.Count -ne $Names.Count -or
        @($items | Where-Object { $_.Name -cnotin $Names -or $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
        throw "Unexpected scanner contents in $Path. Use the scan directory from Build-Observer.ps1 -StageScanner."
    }
}

function Get-NoticeHash([string] $Path) {
    $text = [IO.File]::ReadAllText($Path).ReplaceLineEndings([char]10)
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text)))
}

function Test-Scanner([string] $Path, [bool] $Installed) {
    $names = $files + 'build.json'
    if ($Installed) { $names += 'notices' }
    Assert-Contents $Path $names
    $manifest = Get-Content -LiteralPath "$Path/build.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($manifest.Contains('liveSchema') -and ($manifest.liveSchema -ne 1 -or 'WindAOT.IlcContracts.dll' -notin $files)) {
        throw 'The in-process scanner is missing its contract library.'
    }
    if ($manifest.runtime -cne 'ee358105ac01d75539f3b08a5afd8230664af4ff' -or
        $manifest.scanSchema -ne 1 -or $manifest.backendRootSchema -ne 2 -or $manifest.satelliteInputs -ne $true -or
        $manifest.files.Count -ne $files.Count -or $manifest.observer -cne $manifest.files['ilc.dll'] -or
        $manifest.analysis -cne $manifest.files['ILCompiler.Compiler.dll'] -or
        $manifest.files['System.CommandLine.dll'] -cne '2B5EE7C20FDBD08AF6C5DD7271C4E6B53FEDAB72864EE85ABEE94A647ABA704E') {
        throw 'Expected the .NET 11.0.1 managed scanner and System.CommandLine 2.0.12.'
    }
    foreach ($name in $files) {
        $pathName = Join-Path $Path $name
        if ((Get-FileHash -LiteralPath $pathName).Hash -cne $manifest.files[$name]) { throw "Scanner hash mismatch: $name" }
        if ($name.EndsWith('.dll')) {
            $pe = [PEReader]::new([IO.File]::OpenRead($pathName))
            try {
                if (!$pe.HasMetadata -or !($pe.PEHeaders.CorHeader.Flags -band [CorFlags]::ILOnly)) {
                    throw "Expected managed IL: $name"
                }
            } finally { $pe.Dispose() }
        }
    }
    if ($Installed) {
        Assert-Contents "$Path/notices" $notices
        if ((Get-NoticeHash "$Path/notices/LICENSE.TXT") -cne 'CFC21F5E8BD655AE997EEC916138B707B1D290B83272C02A95C9F821B8C87310' -or
            (Get-NoticeHash "$Path/notices/THIRD-PARTY-NOTICES.TXT") -cne '63602F4E12A4521C80C921FAF58BD2ABAABB376A5895DFE87857D4547C1C1179' -or
            (Get-NoticeHash "$Path/notices/SOURCES.txt") -cne (Get-NoticeHash "$PSScriptRoot/SOURCES.txt")) {
            throw 'Scanner notices do not match the pinned sources.'
        }
    }
}

if ($Publish) {
    $source = $env:WindAOTScanSource
    if (![IO.Path]::IsPathFullyQualified($source)) { throw 'WindAOTIlcScannerDir must be an absolute path.' }
    Test-Scanner $source $false
    $destination = Join-Path (Resolve-Path -LiteralPath $env:WindAOTToolDir).ProviderPath 'ilc'
    if (Test-Path -LiteralPath $destination) {
        Test-Scanner $destination $true
        if ((Get-FileHash -LiteralPath "$source/build.json").Hash -cne
            (Get-FileHash -LiteralPath "$destination/build.json").Hash) { throw 'Use a fresh publish directory for a different scanner.' }
        return
    }
    # The pinned source tree and the v11.0.1 compiler package ship the
    # same third-party notices. Older stages may only have the latter.
    $thirdParty = Join-Path ([IO.Directory]::GetParent([IO.Path]::TrimEndingDirectorySeparator($source)).FullName) 'THIRD-PARTY-NOTICES.TXT'
    if (!(Test-Path -LiteralPath $thirdParty -PathType Leaf)) {
        $thirdParty = $null
        foreach ($cache in $env:WindAOTPackageCache,$env:NUGET_PACKAGES,"$HOME/.nuget/packages") {
            if (!$cache) { continue }
            $file = Join-Path $cache 'microsoft.dotnet.ilcompiler/11.0.1/THIRD-PARTY-NOTICES.TXT'
            if (Test-Path -LiteralPath $file -PathType Leaf) { $thirdParty = (Resolve-Path -LiteralPath $file).ProviderPath; break }
        }
    }
    if (!$thirdParty -or (Get-NoticeHash $thirdParty) -cne '63602F4E12A4521C80C921FAF58BD2ABAABB376A5895DFE87857D4547C1C1179') {
        throw 'Missing or mismatched .NET 11.0.1 third-party notices in the scanner build or package cache.'
    }
    $null = New-Item -ItemType Directory -Path "$destination/notices"
    Copy-Item -LiteralPath "$PSScriptRoot/../../src/WindAOT/notices/DOTNET-FOUNDATION-LICENSE.txt" -Destination "$destination/notices/LICENSE.TXT"
    Copy-Item -LiteralPath $thirdParty,"$PSScriptRoot/SOURCES.txt" -Destination "$destination/notices"
    foreach ($name in ($files + 'build.json')) {
        Copy-Item -LiteralPath "$source/$name" -Destination $destination
    }
    $Verify = $destination
}
Test-Scanner (Resolve-Path -LiteralPath $Verify).ProviderPath $true
Write-Host "PASS managed ILC scanner, manifest and notices at $Verify"
