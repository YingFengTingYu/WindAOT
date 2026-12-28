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
$prefixDir = [IO.Path]::TrimEndingDirectorySeparator($homeDir) + [IO.Path]::DirectorySeparatorChar
if ($Out.StartsWith($prefixDir, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose an output path outside the tool directory.'
}
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64' -or
    !(Test-Path -LiteralPath "$homeDir/windaot.exe" -PathType Leaf)) {
    throw 'Package the win-x64 launcher on x64 Windows.'
}
& "$PSScriptRoot/VerifyPackage.ps1" -Tool $Tool -Source $root
$standalone = [IO.Path]::GetFileName($Tool) -eq 'windaot.exe'
$version = if ($standalone) { & $Tool --version } else { & dotnet $Tool --version }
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
# A reused publish directory can contain old launchers or prior exports.
$payload = @('windaot.exe','templates','WindAOT.targets','windaot-runtime.zip','Dn2Cpp.Runtime.dll',
    'DnBrotli.dll','DnHttp.dll','DnZlib.dll','DnZstd.dll','DnZstd.NOTICES.txt','Mono.Cecil.LICENSE.txt')
if ($standalone) {
    $payload += 'framework'
    if (Test-Path -LiteralPath "$homeDir/licenses" -PathType Container) { $payload += 'licenses' }
} else {
    $payload += 'windaot.dll','windaot.deps.json','windaot.runtimeconfig.json','Dn2Cpp.Transpiler.dll',
        'ILCompiler.DependencyAnalysisFramework.dll','ILDiet.Core.dll','WindAOT.IL.dll','Mono.Cecil.dll'
    $payload += @(Get-ChildItem -LiteralPath $homeDir -File -Filter 'Mono.Cecil.*.dll' | ForEach-Object Name)
}
foreach ($name in $payload) {
    Copy-Item -LiteralPath "$homeDir/$name" -Destination $bundle -Recurse
}
Copy-Item -LiteralPath "$root/LICENSE","$PSScriptRoot/TOOL.md" -Destination $bundle
Copy-Item -LiteralPath "$root/src/WindAOT/notices" -Destination $bundle -Recurse
[IO.File]::WriteAllText("$bundle/version.txt", "$version`n")
& dotnet build "$PSScriptRoot/Portability" -c Release -m:1 -o "$Out/example" --artifacts-path "$Out/example-build" `
    -p:DebugType=None -p:DebugSymbols=false -p:NuGetAudit=false -p:UseSharedCompilation=false --disable-build-servers *> "$Out/example-build.log"
if ($LASTEXITCODE) { throw 'The example failed to compile.' }
$example = (New-Item -ItemType Directory -Path "$bundle/example").FullName
Copy-Item -LiteralPath "$PSScriptRoot/Portability/Program.cs","$PSScriptRoot/Portability/Portability.csproj" -Destination $example
foreach ($part in 'dll','deps.json','runtimeconfig.json') {
    Copy-Item -LiteralPath "$Out/example/Portability.$part" -Destination $example
}
$files = [IO.Directory]::GetFiles($bundle, '*', [IO.SearchOption]::AllDirectories)
[Array]::Sort($files, [StringComparer]::Ordinal)
foreach ($file in $files) {
    $rel = [IO.Path]::GetRelativePath($bundle,$file).Replace('\','/')
    $hash = (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()
    [IO.File]::AppendAllText("$bundle/SHA256SUMS", "$hash  $rel`n")
}
$variant = if ($standalone) { '-native' } else { '' }
$archive = "$Out/$prefix-win-x64$variant.zip"
$zip = [IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $files + "$bundle/SHA256SUMS") {
        $name = [IO.Path]::GetRelativePath($bundle,$file).Replace('\','/')
        $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
        $output = $entry.Open()
        try {
            $inputStream = [IO.File]::OpenRead($file)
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
$options = @("$test/example/Portability.dll", '--target', 'x64', '--windows-project', "$Out/example.zip")
if ($standalone) {
    & "$test/windaot.exe" @options *> "$Out/package-export.log"
} else {
    & dotnet "$test/windaot.dll" @options *> "$Out/package-export.log"
}
if ($LASTEXITCODE) { throw 'Packaged tool could not generate a Windows project.' }
Get-ChildItem -LiteralPath $Out -Filter "$prefix-*.zip" | Get-FileHash | Select-Object Hash,Path
