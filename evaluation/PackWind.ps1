#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Out,
    [switch]$IncludeSource
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Choose a new output path: $Out" }
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$homeDir = Split-Path $Tool
if (!$IsWindows -or ![Environment]::Is64BitProcess -or !(Test-Path "$homeDir/windaot.exe")) {
    throw 'Package the win-x64 launcher on x64 Windows.'
}
& "$PSScriptRoot/VerifyPackage.ps1" -Tool $Tool -Source $root
$version = & dotnet $Tool --version
if ($LASTEXITCODE -ne 0 -or $version -notmatch '^([0-9a-zA-Z.-]+)\+([a-f0-9]{40})$') {
    throw 'Publish a versioned tool from a Git checkout first.'
}
$prefix = "WindAOT-$($Matches[1])"
$revision = $Matches[2]
if ($IncludeSource) {
    $head = & git -C $root rev-parse HEAD
    if ($head -ne $revision -or (& git -C $root --no-optional-locks status --porcelain)) {
        throw 'A source bundle must come from the same clean revision as the published tool.'
    }
}
$bundle = (New-Item -ItemType Directory -Path "$Out/bundle").FullName
foreach ($item in Get-ChildItem -LiteralPath $homeDir) {
    # A publish folder reused from an older release can still contain the CLI.
    if ($item.Name -in 'ildiet','ILDiet.exe','ILDiet.dll','ILDiet.runtimeconfig.json','ILDiet.deps.json') { continue }
    if ($item.Extension -ne '.pdb') { Copy-Item -LiteralPath $item.FullName -Destination $bundle -Recurse }
}
Copy-Item -LiteralPath "$root/LICENSE","$PSScriptRoot/TOOL.md" -Destination $bundle
Copy-Item -LiteralPath "$root/src/WindAOT/notices" -Destination $bundle -Recurse
[IO.File]::WriteAllText("$bundle/version.txt", "$version`n")
& dotnet build "$PSScriptRoot/Portability" -c Release -m:1 -o "$Out/example" -p:NuGetAudit=false *> "$Out/example-build.log"
if ($LASTEXITCODE) { throw 'The example failed to compile.' }
$example = (New-Item -ItemType Directory -Path "$bundle/example").FullName
Copy-Item -LiteralPath "$PSScriptRoot/Portability/Program.cs","$PSScriptRoot/Portability/Portability.csproj" -Destination $example
foreach ($part in 'dll','deps.json','runtimeconfig.json') {
    Copy-Item -LiteralPath "$Out/example/Portability.$part" -Destination $example
}
$files = @(Get-ChildItem -LiteralPath $bundle -Recurse -File | Sort-Object FullName)
foreach ($file in $files) {
    $rel = [IO.Path]::GetRelativePath($bundle,$file.FullName).Replace('\','/')
    $hash = (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()
    [IO.File]::AppendAllText("$bundle/SHA256SUMS", "$hash  $rel`n")
}
$archive = "$Out/$prefix-win-x64.zip"
$zip = [IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $files + (Get-Item "$bundle/SHA256SUMS")) {
        $name = [IO.Path]::GetRelativePath($bundle,$file.FullName).Replace('\','/')
        $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
        $output = $entry.Open()
        try {
            $inputStream = $file.OpenRead()
            try { $inputStream.CopyTo($output) } finally { $inputStream.Dispose() }
        } finally { $output.Dispose() }
    }
} finally { $zip.Dispose() }
if ($IncludeSource) {
    & git -C $root archive --format=zip "--prefix=$prefix/" "--output=$Out/$prefix-source.zip" $revision
    if ($LASTEXITCODE) { throw 'Source export failed.' }
}
$test = "$Out/解压验证 tool"
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$test)
foreach ($line in Get-Content -LiteralPath "$test/SHA256SUMS") {
    if ($line -notmatch '^([0-9a-f]{64})  (.+)$') { throw 'Invalid checksum manifest.' }
    $expected = $Matches[1]
    if ((Get-FileHash -LiteralPath "$test/$($Matches[2])").Hash -ne $expected) { throw "Bad file $line" }
}
& "$test/windaot.exe" "$test/example/Portability.dll" --check --report "$Out/check" *> "$Out/package-check.log"
if ($LASTEXITCODE) { throw 'Packaged executable could not verify the included example.' }
& dotnet "$test/windaot.dll" "$test/example/Portability.dll" --target x64 --windows-project "$Out/example.zip" *> "$Out/package-export.log"
if ($LASTEXITCODE) { throw 'Packaged tool could not generate a Windows project.' }
Get-ChildItem -LiteralPath $Out -Filter "$prefix-*.zip" | Get-FileHash | Select-Object Hash,Path
