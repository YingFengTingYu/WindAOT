#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [string]$Source = (Split-Path $PSScriptRoot)
)
$ErrorActionPreference = 'Stop'
$folder = Split-Path (Resolve-Path -LiteralPath $Tool).ProviderPath
$Source = (Resolve-Path -LiteralPath $Source).ProviderPath
$expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($name in 'runtime/CMakeLists.txt','runtime/core','runtime/cmake','third_party','LICENSE','src/WindAOT/notices') {
    $item = Get-Item -LiteralPath (Join-Path $Source $name)
    $files = if ($item.PSIsContainer) { Get-ChildItem -LiteralPath $item.FullName -File -Recurse -Force } else { $item }
    foreach ($file in $files) {
        $key = [IO.Path]::GetRelativePath($Source,$file.FullName).Replace('\','/')
        if ($key.StartsWith('runtime/core/dn2cpp_interp',[StringComparison]::Ordinal)) { continue }
        $key = $key.Replace('src/WindAOT/notices/', 'notices/')
        $expected.Add($key, $file.FullName)
    }
}
$payload = Join-Path $folder 'windaot-runtime.zip'
$archive = [IO.Compression.ZipFile]::OpenRead($payload)
try {
    $checked = 0
    foreach ($entry in $archive.Entries) {
        if (!$entry.Name) { continue }
        $path = $entry.FullName.Replace('\','/')
        if (!$expected.ContainsKey($path)) { throw "Extra or duplicate native file $path" }
        $sourceFile = $expected[$path]
        $fileStream = [IO.File]::OpenRead($sourceFile)
        try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($fileStream)) }
        finally { $fileStream.Dispose() }
        $packed = $entry.Open()
        try { $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($packed)) }
        finally { $packed.Dispose() }
        if ($actual -ne $digest) { throw "Native source mismatch at $path" }
        $null = $expected.Remove($path)
        ++$checked
    }
} finally { $archive.Dispose() }
if ($expected.Count -gt 0) { throw "Missing native sources including $($expected.Keys | Select-Object -First 1)" }
foreach ($file in Get-ChildItem -LiteralPath "$Source/src/WindAOT/templates" -File) {
    $target = Join-Path $folder "templates/$($file.Name)"
    if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
        throw "Template mismatch at $($file.Name)"
    }
}
if ((Get-FileHash -LiteralPath "$Source/src/WindAOT/WindAOT.targets").Hash -ne
    (Get-FileHash -LiteralPath "$folder/WindAOT.targets").Hash) { throw 'WindAOT.targets missing or stale.' }
foreach ($dependency in 'ILDiet.Core.dll','WindAOT.IL.dll','Mono.Cecil.dll','Mono.Cecil.LICENSE.txt') {
    if (!(Test-Path -LiteralPath "$folder/$dependency" -PathType Leaf)) {
        throw "Missing managed compiler dependency $dependency."
    }
}
if ((Get-FileHash -LiteralPath "$Source/src/ILDiet.Core/Mono.Cecil.LICENSE.txt").Hash -ne
    (Get-FileHash -LiteralPath "$folder/Mono.Cecil.LICENSE.txt").Hash) { throw 'Mono.Cecil license mismatch.' }
Write-Host "PASS $checked native files, project templates, in-process trimmer and MSBuild target"
