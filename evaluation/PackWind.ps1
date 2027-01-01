#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Out,
    [switch]$IncludeSource
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Choose a new output path: $Out" }
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$homeDir = Split-Path $Tool
$prefixDir = [IO.Path]::TrimEndingDirectorySeparator($homeDir) + [IO.Path]::DirectorySeparatorChar
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
if ($Out.StartsWith($prefixDir, $comparison)) {
    throw 'Choose an output path outside the tool directory.'
}
$cpu = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
if ($IsMacOS -and $cpu -in 'arm64','x64') {
    $platform = 'macos'
    $rid = "osx-$cpu"
} elseif (($IsWindows -or $IsLinux) -and $cpu -eq 'x64') {
    $platform = if ($IsWindows) { 'windows' } else { 'linux' }
    $rid = if ($IsWindows) { 'win-x64' } else { 'linux-x64' }
} else {
    throw 'Package the tool on Windows x64, Linux x64 or macOS arm64/x64.'
}
$exe = if ($IsWindows) { 'windaot.exe' } else { 'windaot' }
if ([IO.Path]::GetFileName($Tool) -notin $exe,'windaot.dll' -or
    !(Test-Path -LiteralPath "$homeDir/$exe" -PathType Leaf)) {
    throw "Pass windaot.dll or a standalone $exe from a publish directory containing $exe."
}
& "$PSScriptRoot/VerifyPackage.ps1" -Tool $Tool -Source $root
$standalone = [IO.Path]::GetFileName($Tool) -eq $exe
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
$payload = @($exe,'WindAOT.targets','windaot-runtime.zip','Dn2Cpp.Runtime.dll',
    'DnBrotli.dll','DnHttp.dll','DnZlib.dll','DnZstd.dll','DnZlib.NOTICES.txt','DnZstd.NOTICES.txt','Mono.Cecil.LICENSE.txt')
$templates = "$root/src/WindAOT/templates"
$payload += Get-ChildItem -LiteralPath $templates -File -Recurse | ForEach-Object {
    "templates/" + [IO.Path]::GetRelativePath($templates, $_.FullName).Replace('\', '/')
}
if ($standalone) {
    if ([IO.File]::ReadAllText("$homeDir/framework/windaot-rid.txt").Trim() -cne $rid) {
        throw "The native tool must contain the $rid framework."
    }
    $licenses = "$homeDir/licenses"
    if (Test-Path -LiteralPath $licenses -PathType Container) {
        # Match the runfile licenses emitted by ProjectFiles.AddRuntime.
        foreach ($file in Get-ChildItem -LiteralPath $licenses -File -Recurse) {
            $rel = [IO.Path]::GetRelativePath($licenses, $file.FullName)
            if ($rel -eq 'dn2cpp.txt' -or (Test-Path -LiteralPath "$root/src/WindAOT/notices/$rel" -PathType Leaf) -or
                ($file.Name -match '^(LICENSE|COPYING)|NOTICE' -and (Test-Path -LiteralPath "$root/third_party/$rel" -PathType Leaf))) {
                $payload += "licenses/$rel"
            }
        }
    }
} else {
    $payload += 'windaot.dll','windaot.deps.json','windaot.runtimeconfig.json','Dn2Cpp.Transpiler.dll',
        'ILCompiler.DependencyAnalysisFramework.dll','ILDiet.Core.dll','WindAOT.IL.dll','Mono.Cecil.dll'
    $deps = Get-Content -LiteralPath "$homeDir/windaot.deps.json" -Raw | ConvertFrom-Json -AsHashtable
    foreach ($lib in $deps.targets[$deps.runtimeTarget.name].GetEnumerator()) {
        if ($lib.Key -notlike 'Mono.Cecil/*') { continue }
        foreach ($path in $lib.Value.runtime.Keys) {
            $name = [IO.Path]::GetFileName($path)
            if ($name -like 'Mono.Cecil.*.dll') { $payload += $name }
        }
    }
}
# VerifyPackage has validated the flat host framework, any macOS archives
# and any complete locked pack. Keep all their original relative paths.
foreach ($directory in 'framework','packs') {
    if ($directory -eq 'framework' -and !$standalone) { continue }
    if (!(Test-Path -LiteralPath "$homeDir/$directory")) { continue }
    $payload += Get-ChildItem -LiteralPath "$homeDir/$directory" -File -Recurse -Force | ForEach-Object {
        [IO.Path]::GetRelativePath($homeDir, $_.FullName).Replace('\', '/')
    }
}
foreach ($name in $payload) {
    $source = Get-Item -LiteralPath "$homeDir/$name"
    if ($source.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $name" }
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$bundle/$name"))
    [IO.File]::Copy($source.FullName, "$bundle/$name")
}
$guide = if ($IsWindows) { 'TOOL.md' } else { "TOOL-$platform.md" }
Copy-Item -LiteralPath "$root/LICENSE" -Destination $bundle
Copy-Item -LiteralPath "$PSScriptRoot/$guide" -Destination "$bundle/TOOL.md"
# Export an SDK project from an installed kit without a source checkout.
# Include only the capture and validation tools, never local captures or build trees.
$captureDir = [IO.Directory]::CreateDirectory("$bundle/tools/AndroidSdk").FullName
foreach ($name in 'capture_project.py','capture.py','Capture.targets','Inspect.cs','verify_project.py','PROJECT.md','README.md') {
    $file = Get-Item -LiteralPath "$PSScriptRoot/AndroidSdk/$name"
    if (!$file.Length -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a nonempty Android SDK capture file: $name"
    }
    [IO.File]::Copy($file.FullName, "$captureDir/$name")
}
$notices = [IO.Directory]::CreateDirectory("$bundle/notices").FullName
Get-ChildItem -LiteralPath "$root/src/WindAOT/notices" -File -Filter '*.txt' | Copy-Item -Destination $notices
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
$entries = $files + "$bundle/SHA256SUMS"
if (!$IsWindows) {
    $archive = "$Out/$prefix-$rid$variant.tar.gz"
    $names = foreach ($file in $entries) { [IO.Path]::GetRelativePath($bundle, $file) }
    & chmod 644 @entries
    if ($LASTEXITCODE) { throw 'Cannot set package file permissions.' }
    & chmod 755 "$bundle/$exe"
    if ($LASTEXITCODE) { throw 'Cannot set launcher permissions.' }
    if ($IsMacOS) {
        # BSD tar has no GNU --mtime. Normalize only the staged files.
        $stamp = [DateTimeOffset]::FromUnixTimeSeconds(946684800).UtcDateTime
        foreach ($file in $entries) { [IO.File]::SetLastWriteTimeUtc($file, $stamp) }
        & /usr/bin/tar -czf $archive --no-xattrs --no-mac-metadata --uid 0 --gid 0 --uname root --gname wheel -C $bundle -- @names
    } else {
        & tar --create --gzip --file $archive --directory $bundle --owner=0 --group=0 --numeric-owner '--mtime=@946684800' -- @names
    }
    if ($LASTEXITCODE) { throw "$platform archive creation failed." }
} else {
    $archive = "$Out/$prefix-win-x64$variant.zip"
    $zip = [IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $entries) {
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
}
if ($IncludeSource) {
    & git -C $root archive --format=zip "--prefix=$prefix/" "--output=$Out/$prefix-source.zip" $revision
    if ($LASTEXITCODE) { throw 'Source export failed.' }
}
$test = "$Out/解压验证 tool"
if (!$IsWindows) {
    $null = [IO.Directory]::CreateDirectory($test)
    & tar --extract --gzip --file $archive --directory $test
    if ($LASTEXITCODE) { throw 'Linux archive extraction failed.' }
} else {
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,$test)
}
# Check the complete tree, including files absent from the manifest.
function Assert-WindManifest([string]$Directory) {
    $files = [IO.Directory]::GetFiles($Directory, '*', [IO.SearchOption]::AllDirectories)
    [Array]::Sort($files, [StringComparer]::Ordinal)
    $lines = [IO.File]::ReadAllLines("$Directory/SHA256SUMS")
    if ($lines.Length + 1 -ne $files.Length) { throw "Unexpected file count in $Directory" }
    $index = 0
    foreach ($file in $files) {
        $name = [IO.Path]::GetRelativePath($Directory,$file).Replace('\','/')
        if ($name -ceq 'SHA256SUMS') { continue }
        $hash = (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()
        if ($lines[$index++] -cne "$hash  $name") { throw "Checksum or path mismatch at $file" }
    }
}
# Verify the generated project directly in the ZIP. Never launch a script from it.
function Read-WindZipText($Archive, [string]$Name) {
    $entry = $Archive.GetEntry($Name)
    if (!$entry -or !$entry.Length) { throw "Missing or empty $Name in the example project." }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function Read-WindWindowsProject([string]$Path) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $hashes = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName
            if (!$entry.Name -or $name -match '(^/|//|[\\:\x00-\x1f]|(^|/)[.]{1,2}(/|$))' -or !$names.Add($name)) {
                throw "Invalid or duplicate Windows project entry $name"
            }
            if ($name -ceq 'SHA256SUMS') { continue }
            $stream = $entry.Open()
            try { $hashes.Add($name, [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant()) }
            finally { $stream.Dispose() }
        }
        # ProjectFiles.Write orders paths ordinally. Include every actual entry
        # so a valid subset of hashes cannot hide an extra or missing file.
        $manifest = [Text.StringBuilder]::new()
        foreach ($name in $hashes.Keys) { $null = $manifest.Append($hashes[$name]).Append('  ').Append($name).Append([char]10) }
        if ((Read-WindZipText $zip 'SHA256SUMS') -cne $manifest.ToString()) { throw 'Invalid Windows project manifest.' }
        foreach ($file in 'DnZlib.NOTICES.txt','DnZstd.NOTICES.txt') {
            if ($hashes["runfiles/licenses/$file"] -ne (Get-FileHash -LiteralPath "$test/$file").Hash) {
                throw "Missing or stale Windows project notice $file"
            }
        }
        foreach ($file in 'Build.ps1','generated/generated.cpp','generated/generated.h','native/runtime/CMakeLists.txt') {
            $entry = $zip.GetEntry($file)
            if (!$entry -or !$entry.Length) { throw "Missing or empty Windows project file $file" }
        }
        $cmake = Read-WindZipText $zip 'CMakeLists.txt'
        if ($cmake -cnotmatch '(?m)^set\(_platform "windows"\)\r?$' -or $cmake -cnotmatch '(?m)^set\(_arch "x64"\)\r?$') {
            throw 'Expected a Windows x64 CMake project.'
        }
        $info = Read-WindZipText $zip 'windaot.json' | ConvertFrom-Json
        if ($info.translationUnits -ne @($hashes.Keys -clike 'generated/generated*.cpp').Count) {
            throw 'Incorrect translation unit count in the Windows project.'
        }
        return $info
    } finally { $zip.Dispose() }
}

if ((Get-FileHash -LiteralPath "$test/SHA256SUMS").Hash -ne (Get-FileHash -LiteralPath "$bundle/SHA256SUMS").Hash) {
    throw 'Archive checksum manifest changed.'
}
Assert-WindManifest $test
$packaged = "$test/$exe"
$actual = & $packaged --version
if ($LASTEXITCODE -ne 0 -or $actual -cne $version) { throw 'Packaged launcher version mismatch.' }
$inputHash = (Get-FileHash -LiteralPath "$test/example/Portability.dll").Hash
$options = @("$test/example/Portability.dll",'--platform',$platform,'--target',$cpu)
& $packaged @options --check --report "$Out/check" *> "$Out/package-check.log"
if ($LASTEXITCODE) { throw 'Packaged executable could not verify the included example.' }
$summary = Get-Content -LiteralPath "$Out/check/summary.json" -Raw | ConvertFrom-Json
if (!$summary.passedStaticAnalysis -or $summary.tool -cne $version -or $summary.platform -cne $platform -or
    $summary.target -cne $cpu -or $summary.inputs[0].sha256 -ne $inputHash) { throw "Unexpected $platform check report." }
if (!$IsWindows) { $options += '-o',"$Out/project" }
else { $options += '--windows-project',"$Out/example.zip" }
if ($standalone) {
    & $packaged @options *> "$Out/package-export.log"
} else {
    & dotnet "$test/windaot.dll" @options *> "$Out/package-export.log"
}
if ($LASTEXITCODE) { throw 'Packaged tool could not generate the example project.' }
if (!$IsWindows) {
    Assert-WindManifest "$Out/project"
    foreach ($file in 'DnZlib.NOTICES.txt','DnZstd.NOTICES.txt') {
        if ((Get-FileHash -LiteralPath "$Out/project/runfiles/licenses/$file").Hash -ne (Get-FileHash -LiteralPath "$test/$file").Hash) {
            throw "Missing or stale $platform project notice $file"
        }
    }
    $info = Get-Content -LiteralPath "$Out/project/windaot.json" -Raw | ConvertFrom-Json
    if (!(Test-Path -LiteralPath "$Out/project/generated/generated.cpp" -PathType Leaf)) { throw "Missing $platform example source." }
} else {
    $info = Read-WindWindowsProject "$Out/example.zip"
}
if ($info.version -cne $summary.tool -or $info.platform -cne $summary.platform -or $info.target -cne $summary.target -or
    $info.framework -cne $summary.framework -or $info.app -cne 'Portability' -or $info.assemblies[0].Sha256 -ne $inputHash -or
    $info.standard -cne 'c++11' -or $info.interpreter -ne $false -or $info.ilDiet -ne $summary.ilDiet) {
    throw "The $platform example project does not match the check report."
}
Get-ChildItem -LiteralPath $Out -File -Filter "$prefix-*" | Get-FileHash | Select-Object Hash,Path
