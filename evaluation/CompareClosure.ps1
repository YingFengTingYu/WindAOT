#requires -Version 7.2
# Replay a trusted, local NativeWorkload result from CompareNative.ps1.
# WindAOT is based on dn2cpp (https://github.com/takuma-komatsu/dn2cpp)
# solely to support older platforms. No program from the sample is run here.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Observer,
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Out,
    [switch]$ClosureCases,
    [switch]$NoDiet,
    [switch]$Full,
    [switch]$IlcOnly,
    [string]$Packages = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" })
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Use Windows x64 with the .NET 11.0.1 runtime and its NativeAOT packages.'
}
$base = (Resolve-Path -LiteralPath $Baseline).ProviderPath
$probe = (Resolve-Path -LiteralPath $Observer).ProviderPath
$cache = (Resolve-Path -LiteralPath $Packages).ProviderPath
$cli = (Resolve-Path -LiteralPath $Tool).ProviderPath
$dest = [IO.Path]::TrimEndingDirectorySeparator($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out))
$dotnet = (Get-Command dotnet.exe -CommandType Application).Source
if (Test-Path -LiteralPath $dest) { throw "Choose a new directory: $dest" }
foreach ($dir in $base,$probe,$cache) {
    if ($dest.StartsWith($dir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Keep the output outside the baseline, observer and package cache.'
    }
}
$version = '11.0.1'
$stock = "$cache/runtime.win-x64.microsoft.dotnet.ilcompiler/$version/tools"
$pack = "$cache/microsoft.netcore.app.runtime.nativeaot.win-x64/$version/runtimes/win-x64"
$bindings = [IO.Path]::GetFullPath("$cache/microsoft.dotnet.ilcompiler/$version/build/WindowsAPIs.txt")
$observerBin = "$probe/out/ilc"
$descriptor = [IO.Path]::GetFullPath("$base/source/Enum.xml")
$sample = [IO.Path]::GetFullPath("$base/captured/NativeWorkload.dll")
$captured = "$base/captured/ilc.rsp"
if (@(Get-ChildItem -LiteralPath "$base/captured" -File -Filter '*.dll' -Force).Count -ne 1) {
    throw 'Expected a single application under captured/.'
}
$manifest = Get-Content -LiteralPath "$base/comparison.json" -Raw | ConvertFrom-Json
$build = Get-Content -LiteralPath "$probe/build.json" -Raw | ConvertFrom-Json
if ($manifest.configuration -cne 'Release' -or $manifest.target -cne 'win-x64' -or
    $manifest.framework -ne $version -or $manifest.jobs -notin (1..16) -or
    $build.runtime -ne 'ee358105ac01d75539f3b08a5afd8230664af4ff') {
    throw 'Expected a CompareNative Release win-x64 baseline and v11.0.1 observer.'
}
$enumRoot = (Get-Content -LiteralPath $descriptor -Raw).Trim()
if ($enumRoot -cnotmatch '^<linker>\s*<assembly fullname="System\.Private\.CoreLib">\s*<type fullname="System\.Enum" preserve="all"\s*/>\s*</assembly>\s*</linker>$') {
    throw 'Expected the NativeWorkload System.Enum descriptor.'
}

$files = @{}
$hashes = [ordered]@{}
function Register-ClosureInput([string]$Key, [string]$File, [string]$Expected = '') {
    $digest = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash
    if ($Expected -and $Expected -ne $digest) { throw "Input mismatch: $Key" }
    $files.Add($Key, $File)
    $hashes.Add($Key, $digest)
}
function Assert-ClosureInputs {
    foreach ($key in $files.Keys) {
        if ((Get-FileHash -LiteralPath $files[$key]).Hash -ne $hashes[$key]) {
            throw "Input changed during comparison: $key"
        }
    }
}
foreach ($digest in $manifest.inputSha256,$manifest.ilcResponseSha256,$build.compiler,
         $build.observer,$build.analysis,$build.overlay) {
    if ($digest -notmatch '^[0-9a-f]{64}$') { throw 'Missing or invalid input SHA-256.' }
}
Register-ClosureInput 'comparison.json' "$base/comparison.json"
Register-ClosureInput 'captured/NativeWorkload.dll' $sample $manifest.inputSha256
Register-ClosureInput 'captured/ilc.rsp' $captured $manifest.ilcResponseSha256
foreach ($name in 'Enum.xml','NativeWorkload.csproj','Program.cs') {
    Register-ClosureInput "source/$name" "$base/source/$name"
}
if (Test-Path -LiteralPath "$base/source/CaptureInput.targets") {
    Register-ClosureInput 'source/CaptureInput.targets' "$base/source/CaptureInput.targets"
}
Register-ClosureInput 'dotnet.exe' $dotnet
Register-ClosureInput 'WindowsAPIs.txt' $bindings
Register-ClosureInput 'sdk/ilc.exe' "$stock/ilc.exe" $build.compiler
Register-ClosureInput 'observer/build.json' "$probe/build.json"
Register-ClosureInput 'observer/NodeIdentities.cs' "$probe/NodeIdentities.cs" $build.overlay
Register-ClosureInput 'observer/ilc.dll' "$observerBin/ilc.dll" $build.observer
Register-ClosureInput 'observer/ILCompiler.Compiler.dll' "$observerBin/ILCompiler.Compiler.dll" $build.analysis
foreach ($name in 'jitinterface_x64.dll','clrjit_win_x64_x64.dll') {
    Register-ClosureInput "sdk/$name" "$stock/$name"
    Register-ClosureInput "observer/$name" "$observerBin/$name" $hashes["sdk/$name"]
}
Register-ClosureInput 'tool/windaot.dll' $cli
$hostDirs = [ordered]@{ observer=$observerBin; runtime="$(Split-Path $dotnet)/shared/Microsoft.NETCore.App/$version" }
if (!$IlcOnly) {
    $hostDirs['tool'] = Split-Path $cli
    # Old releases can still be compared against an in-process build.
    $legacyDiet = Join-Path (Split-Path $cli) 'ildiet'
    if (!$NoDiet -and (Test-Path -LiteralPath $legacyDiet -PathType Container)) {
        $hostDirs['tool/ildiet'] = $legacyDiet
    }
}
foreach ($prefix in $hostDirs.Keys) {
    $items = Get-ChildItem -LiteralPath $hostDirs[$prefix] -File | Sort-Object Name
    foreach ($item in $items) {
        $key = "$prefix/$($item.Name)"
        if ($item.Name -match '(\.dll|\.(runtimeconfig|deps)\.json|^windaot-runtime\.zip)$' -and !$hashes.Contains($key)) {
            Register-ClosureInput $key $item.FullName
        }
    }
}

# Match the known application, SDK reference paths and fixed options by whole
# line. Rebuild every output option ourselves. This parser has no fallback for
# arbitrary response files, path aliases, nested @files or additional outputs.
$allowed = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$intermediate = 'obj\Release\net11.0\win-x64'
$app = "$intermediate\NativeWorkload.dll"
$allowed.Add($app, $sample)
$allowed.Add("-r:$app", "-r:$sample")
$allowed.Add("--parallelism:$($manifest.jobs)", '--parallelism:1')
$allowed.Add("-o:$intermediate\native\NativeWorkload.obj", '')
$allowed.Add("--exportsfile:$intermediate\native\NativeWorkload.def", '')
foreach ($flag in '--targetos:win','--targetarch:x64','-O','--scanreflection','--resilient',
         '--stacktracedata:frames','--methodbodyfolding:generic','--win32resourcemodule:NativeWorkload',
         '--export-dynamic-symbol:DotNetRuntimeContractDescriptor,DATA','--nosinglewarnassembly:NativeWorkload',
         '--generateunmanagedentrypoints:System.Private.CoreLib,HIDDEN','--runtimeknob:RUNTIME_IDENTIFIER=win-x64',
         '--directpinvoke:System.Globalization.Native','--directpinvoke:System.IO.Compression.Native',
         '--initassembly:System.Private.CoreLib','--initassembly:System.Private.StackTraceMetadata',
         '--initassembly:System.Private.TypeLoader','--initassembly:System.Private.Reflection.Execution',
         "--descriptor:$descriptor","--directpinvokelist:$bindings") {
    $allowed.Add($flag, $flag)
}
foreach ($part in 'native','lib/net11.0') {
    foreach ($dll in Get-ChildItem -LiteralPath "$pack/$part" -File -Filter '*.dll' | Sort-Object Name) {
        Register-ClosureInput "pack/$part/$($dll.Name)" $dll.FullName
        $reference = "-r:$($dll.FullName)"
        $allowed.Add($reference, $reference)
    }
}
$common = [Collections.Generic.List[string]]::new()
$settings = [ordered]@{}
foreach ($line in [IO.File]::ReadAllLines($captured)) {
    $entry = $line
    if ($entry -cmatch '^(?:-r:|-o:|--descriptor:|--exportsfile:|--directpinvokelist:)?"[^"]+"$') {
        $entry = $entry.Replace('"','')
    }
    if ($allowed.ContainsKey($entry)) {
        if ($allowed[$entry]) { $common.Add($allowed[$entry]) }
        $null = $allowed.Remove($entry)
    } elseif ($entry -cmatch '^--(feature|runtimeknob):([A-Za-z0-9_.]+)=(true|false)$') {
        $settings.Add("$($Matches[1]):$($Matches[2])", $Matches[3])
        $common.Add($entry)
    } elseif ($entry -cmatch '^--(?:nowarn|warnaserr):(?:"[A-Za-z0-9;]+"|[A-Za-z0-9;]+)$') {
        $common.Add($entry)
    } else {
        throw "Unexpected NativeWorkload response line: $line"
    }
}
if ($allowed.Count -or !$settings.Count) {
    throw "Incomplete NativeWorkload response. Missing: $($allowed.Keys -join ', ')"
}

$null = New-Item -ItemType Directory -Path $dest
$hashes | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$dest/inputs.json" -Encoding utf8NoBOM
$runs = [ordered]@{}
function Invoke-ClosureStage([string]$Name, [string]$Folder, [string]$Exe, [string[]]$Options) {
    $p = [Diagnostics.Process]::new()
    try {
        $info = $p.StartInfo
        $info.FileName = $Exe
        $info.WorkingDirectory = $Folder
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.WindowStyle = 'Hidden'
        $info.Environment['DOTNET_PROCESSOR_COUNT'] = '1'
        $info.RedirectStandardOutput = $info.RedirectStandardError = $true
        foreach ($option in $Options) { $info.ArgumentList.Add($option) }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        if (!$p.Start()) { throw "Cannot launch $Name" }
        $stdout = $p.StandardOutput.ReadToEndAsync()
        $stderr = $p.StandardError.ReadToEndAsync()
        $p.WaitForExit()
        $timer.Stop()
        [IO.File]::WriteAllText("$dest/$Name.stdout", $stdout.GetAwaiter().GetResult())
        [IO.File]::WriteAllText("$dest/$Name.stderr", $stderr.GetAwaiter().GetResult())
        if ($p.ExitCode) { throw "$Name exited $($p.ExitCode). See $dest/$Name.stderr and .stdout" }
        $runs[$Name] = [ordered]@{ seconds=$timer.Elapsed.TotalSeconds; exit=$p.ExitCode }
        Assert-ClosureInputs
    } finally { $p.Dispose() }
}

$appHash = $manifest.inputSha256
if ($ClosureCases) {
    # Keep the trusted project's framework references and descriptor, changing
    # only the entry assembly, its reference and the two assembly-specific flags.
    Invoke-ClosureStage 'fixture' $dest $dotnet @('build',"$PSScriptRoot/ClosureCases/ClosureCases.csproj",
        '-c','Release','-m:1','-p:NuGetAudit=false','--disable-build-servers',
        '--artifacts-path',"$dest/fixture-build",'-o',"$dest/managed")
    $fixture = [IO.Path]::GetFullPath("$dest/managed/ClosureCases.dll")
    Register-ClosureInput 'managed/ClosureCases.dll' $fixture
    $appHash = $hashes['managed/ClosureCases.dll']
    foreach ($pair in @(
        @{ old=$sample; new=$fixture }, @{ old="-r:$sample"; new="-r:$fixture" },
        @{ old='--win32resourcemodule:NativeWorkload'; new='--win32resourcemodule:ClosureCases' },
        @{ old='--nosinglewarnassembly:NativeWorkload'; new='--nosinglewarnassembly:ClosureCases' })) {
        $index = $common.IndexOf($pair.old)
        if ($index -lt 0) { throw 'The fixture input could not be substituted.' }
        $common[$index] = $pair.new
    }
    $sample = $fixture
    $hashes | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$dest/inputs.json" -Encoding utf8NoBOM
}
$required = @('scan.dgml','final.dgml','app.mstat','metadata.log','app.obj')
foreach ($name in 'sdk','observer') {
    $dir = (New-Item -ItemType Directory -Path "$dest/$name").FullName
    $argsFile = "$dir\ilc.rsp"
    $lines = @($common) + @("-o:$dir\app.obj","--exportsfile:$dir\app.def",
        "--mstat:$dir\app.mstat","--scandgmllog:$dir\scan.dgml","--dgmllog:$dir\final.dgml",
        "--metadatalog:$dir\metadata.log")
    if ($Full) { $lines += '--fulllog','--scanfulllog' }
    [IO.File]::WriteAllLines($argsFile, [string[]]$lines)
    $responseHash = (Get-FileHash -LiteralPath $argsFile).Hash
    $outputs = $required + @('ilc.rsp','app.def')
    if ($name -eq 'sdk') {
        Invoke-ClosureStage $name $dir "$stock/ilc.exe" @("@$argsFile")
    } else {
        Invoke-ClosureStage $name $dir $dotnet @('exec','--fx-version',$version,"$observerBin/ilc.dll","@$argsFile")
        $outputs += 'scan.dgml.ids.tsv','final.dgml.ids.tsv','final.dgml.maps.tsv'
    }
    $digests = [ordered]@{}
    foreach ($file in $outputs) {
        if (!(Get-Item -LiteralPath "$dir/$file").Length) { throw "Empty $name output: $file" }
        $digests[$file] = (Get-FileHash -LiteralPath "$dir/$file").Hash
    }
    if ($digests['ilc.rsp'] -ne $responseHash) { throw "$name response changed during compilation." }
    $digests | ConvertTo-Json | Set-Content -LiteralPath "$dir/sha256.json" -Encoding utf8NoBOM
    $runs[$name]['sha256'] = $digests
}
foreach ($file in $required) {
    if ($runs.sdk.sha256[$file] -ne $runs.observer.sha256[$file]) {
        throw "Observer changed $file. Inspect both sha256.json files before using these results."
    }
}
Write-Host 'PASS matching SDK and observer DGML, metadata, MSTAT and object file'

if (!$IlcOnly) {
    $wind = @('exec','--fx-version',$version,$cli,$sample,'--platform','windows','--target','x64','--jobs','1','--closure')
    if ($NoDiet) { $wind += '--no-ildiet' }
    Invoke-ClosureStage project $dest $dotnet ($wind + @('--cpp-unit-kib',"$($manifest.cppUnitKiB)",'-o',"$dest/project"))
    Invoke-ClosureStage report $dest $dotnet ($wind + @('--check','--report',"$dest/report"))
    $project = Get-Content -LiteralPath "$dest/project/windaot.json" -Raw | ConvertFrom-Json
    $report = Get-Content -LiteralPath "$dest/report/summary.json" -Raw | ConvertFrom-Json
    foreach ($run in $project,$report) {
        if ($run.framework -ne $version -or $run.platform -ne 'windows' -or $run.target -ne 'x64' -or
            $run.ilDiet -ne (!$NoDiet) -or $run.reflectionTrimLevel -ne 'aggressive' -or
            $run.reflectionRoots.Count -ne 1 -or $run.reflectionRoots[0] -ne 'System.Enum, System.Private.CoreLib') {
            throw 'WindAOT framework, target or root mismatch.'
        }
    }
    if ($report.inputs.Count -ne 1 -or $project.assemblies.Count -ne 1 -or
        $report.inputs[0].mvid -ne $project.assemblies[0].mvid -or
        $report.inputs[0].sha256 -ne $appHash -or $project.assemblies[0].sha256 -ne $appHash -or
        $project.version -ne $report.tool -or !$report.passedStaticAnalysis -or $project.standard -ne 'c++11' -or
        $project.interpreter -or $project.cppUnitKiB -ne $manifest.cppUnitKiB) {
        throw 'Unexpected application or static-analysis result.'
    }
    $folders = [ordered]@{ project='project/generated/closure'; report='report/closure' }
    foreach ($name in $folders.Keys) {
        $folder = "$dest/$($folders[$name])"
        $closure = Get-Content -LiteralPath "$folder/summary.json" -Raw | ConvertFrom-Json
        $phase = if ($name -eq 'project') { 'emit' } else { 'check' }
        if ($closure.stage -ne $phase -or !$closure.reachable -or !$closure.bodies) {
            throw "Unexpected $name closure summary."
        }
        $tables = @(Get-ChildItem -LiteralPath $folder -File -Filter '*.tsv' | Sort-Object Name)
        $digests = [ordered]@{ 'summary.json'=(Get-FileHash -LiteralPath "$folder/summary.json").Hash }
        foreach ($table in $tables) {
            if (!$table.Length) { throw "Empty closure table: $($table.Name)" }
            $digests[$table.Name] = (Get-FileHash -LiteralPath $table.FullName).Hash
        }
        foreach ($key in 'admissions','requests','reuse','dispatch','sites','modules','methods','types','bodies',
                          'definitions','allocations','slot-roots') {
            if (!$digests.Contains("$key.tsv")) { throw "Missing $name closure table: $key" }
        }
        if ($digests.Contains('members.tsv') -ne ($phase -eq 'emit') -or $digests.Contains('tokens.tsv') -ne (!$NoDiet)) {
            throw "Unexpected $name member or token tables."
        }
        $runs[$name]['sha256'] = $digests
    }
    # Interned IDs and table sizes can differ across passes. The loaded
    # assemblies and the mapping back to the captured IL must agree.
    foreach ($table in 'modules.tsv','tokens.tsv','definitions.tsv') {
        if ($runs.project.sha256[$table] -ne $runs.report.sha256[$table]) {
            throw "WindAOT used different inputs across phases: $table"
        }
    }
    Write-Host 'PASS WindAOT export and static analysis used the captured application'
}
[ordered]@{
    schema=1; framework=$version; baselineSDK=$manifest.sdk; observerSDK=$build.sdk; runtime=$build.runtime
    application=[IO.Path]::GetFileName($sample); inputSha256=$appHash; capturedResponseSha256=$manifest.ilcResponseSha256
    full=[bool]$Full; ilcOnly=[bool]$IlcOnly; noDiet=[bool]$NoDiet; jobs=1
    settings=$settings; matched=$required; runs=$runs
} | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath "$dest/comparison.json" -Encoding utf8NoBOM
Write-Host "Evidence at $dest/comparison.json"
