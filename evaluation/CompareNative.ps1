#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Out,
    [ValidateRange(1,16)][int]$Jobs = 2,
    [ValidateRange(2,30)][int]$Rounds = 4,
    [ValidateRange(1,2097151)][int]$CppUnitKiB = 1024,
    [string]$RuntimeExport
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Run from a Windows x64 Visual Studio shell.'
}
if ($Rounds % 2) { throw 'Choose an even number of rounds to balance the execution order.' }
$tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
if ($RuntimeExport) { $RuntimeExport = (Resolve-Path -LiteralPath $RuntimeExport).ProviderPath }
$out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $out) { throw "Choose a new directory: $out" }
$linker = (Get-Command link.exe -CommandType Application).Source
$null = Get-Command dotnet.exe,cl.exe,cmake.exe,ninja.exe -CommandType Application
$src = (New-Item -ItemType Directory -Path "$out/source").FullName
foreach ($f in 'Program.cs','NativeWorkload.csproj','Enum.xml','CaptureInput.targets') {
    Copy-Item -LiteralPath "$PSScriptRoot/NativeWorkload/$f" -Destination $src
}
$build = [ordered]@{}
function Invoke-Stage([string]$Name, [string]$Exe, [string[]]$Options) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    & $Exe @Options *> "$out/$Name.log"
    $build[$Name] = $timer.Elapsed.TotalSeconds
    if ($LASTEXITCODE) {
        Get-Content -LiteralPath "$out/$Name.log" -Tail 15
        throw "$Name exited with code $LASTEXITCODE"
    }
}

function Read-Image([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $headers = $pe.PEHeaders
            if ($headers.CorHeader -or $headers.CoffHeader.Machine -ne 'Amd64') {
                throw "Not a native x64 image: $Path"
            }
            $sections = @($headers.SectionHeaders | ForEach-Object {
                [ordered]@{ name=$_.Name; fileBytes=$_.SizeOfRawData; virtualBytes=$_.VirtualSize }
            })
        } finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
    [ordered]@{ bytes=(Get-Item -LiteralPath $Path).Length; sha256=(Get-FileHash -LiteralPath $Path).Hash
        sections=$sections }
}

function Invoke-Workload([string]$Name, [string]$Image, [string[]]$Options) {
    $p = [Diagnostics.Process]::new()
    try {
        $info = $p.StartInfo
        $info.FileName = $Image
        $info.UseShellExecute = $false
        $info.WorkingDirectory = $out
        $info.CreateNoWindow = $true
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        foreach ($arg in $Options) { $info.ArgumentList.Add($arg) }
        if (!$p.Start()) { throw "Failed to launch $Name" }
        $start = $p.StartTime.ToUniversalTime()
        $stdout = $p.StandardOutput.ReadToEndAsync()
        $stderr = $p.StandardError.ReadToEndAsync()
        $peak = 0L
        while (!$p.WaitForExit(10)) {
            $p.Refresh()
            try { $peak = [math]::Max($peak, $p.PeakWorkingSet64) }
            catch [InvalidOperationException] { if (!$p.HasExited) { throw } }
            if (([DateTime]::UtcNow - $start).TotalMinutes -gt 3 -and !$p.HasExited) {
                $p.Kill($true)
                throw "Timeout in $Name"
            }
        }
        $text = $stdout.GetAwaiter().GetResult().Replace("`r`n","`n")
        $errorText = $stderr.GetAwaiter().GetResult()
        $file = "$out/$Name.out"
        [IO.File]::WriteAllText($file,$text)
        [IO.File]::WriteAllText("$out/$Name.err",$errorText)
        if ($p.ExitCode -ne 0 -or $errorText -or !$text -or !$peak) { throw "Invalid run $Name. See $out" }
        [pscustomobject]@{ name=$Name; seconds=($p.ExitTime.ToUniversalTime() - $start).TotalSeconds
            cpuSeconds=$p.TotalProcessorTime.TotalSeconds; observedPeakWorkingSet=$peak
            output=(Get-FileHash -LiteralPath $file).Hash }
    } finally { $p.Dispose() }
}

function Get-Median([double[]]$Numbers) {
    $ordered = @($Numbers | Sort-Object)
    $mid = [int]($ordered.Count / 2)
    ($ordered[$mid-1] + $ordered[$mid]) / 2
}

$framework = @(& dotnet --list-runtimes | ForEach-Object {
    if ($_ -match '^Microsoft.NETCore.App (11\.0\.\d+) ') { [version]$Matches[1] }
} | Sort-Object -Descending)[0]
if (!$framework) { throw 'Install the .NET 11 runtime and SDK.' }
$name = 'NativeWorkload'
$project = "$src/$name.csproj"
$props = @('-r','win-x64','-m:1','-p:NuGetAudit=false',"-p:RuntimeFrameworkVersion=$framework",
    "-p:WindJobs=$Jobs","-p:WindCapture=$out/captured", "-p:CppLinker=$linker")
Invoke-Stage 'restore' dotnet (@('restore',$project) + $props)
Invoke-Stage 'publish' dotnet (@('publish',$project,'-c','Release','--no-restore','--disable-build-servers',
    '-o',"$out/native") + $props)
$inputDll = "$out/captured/$name.dll"
$original = (Get-Content -LiteralPath "$out/captured/input.txt" -Raw).Trim()
$digest = (Get-FileHash -LiteralPath $inputDll).Hash
$rsp = Get-Content -LiteralPath "$out/captured/ilc.rsp"
$inputs = @($rsp | Where-Object { $_ -notmatch '^-' -and $_ -match '\.dll"?$' })
if ($inputs.Count -ne 1 -or [IO.Path]::GetFullPath($inputs[0].Trim('"'),$src) -ne $original -or
    (Get-FileHash -LiteralPath $original).Hash -ne $digest -or $rsp -notcontains "--parallelism:$Jobs" -or
    !($rsp -match '^--descriptor:.*[\\/]Enum\.xml"?$')) { throw 'Unexpected ILC application input or options.' }
@{ runtimeOptions=@{ tfm='net11.0'; framework=@{name='Microsoft.NETCore.App'; version="$framework"} } } |
    ConvertTo-Json -Depth 4 | Set-Content "$out/captured/$name.runtimeconfig.json" -Encoding utf8NoBOM
Invoke-Stage 'export' dotnet @($tool,$inputDll,'--platform','windows','--target','x64','--jobs',"$Jobs",
    '--cpp-unit-kib',"$CppUnitKiB",'-o',"$out/project")
$manifest = Get-Content -LiteralPath "$out/project/windaot.json" -Raw | ConvertFrom-Json
if ($manifest.assemblies.Count -ne 1 -or $manifest.assemblies[0].Sha256 -ne $digest -or
    $manifest.framework -ne "$framework" -or $manifest.interpreter -or $manifest.standard -ne 'c++11' -or
    $manifest.reflectionRoots.Count -ne 1 -or $manifest.reflectionRoots[0] -ne 'System.Enum, System.Private.CoreLib' -or
    !$manifest.ilDiet -or $manifest.cppUnitKiB -ne $CppUnitKiB -or (Get-FileHash $inputDll).Hash -ne $digest) {
    throw 'Input, framework or C++ options mismatch.'
}
$config = @('-S',"$out/project",'-B',"$out/build",'-G','Ninja','-DCMAKE_BUILD_TYPE=Release')
if ($RuntimeExport) { $config += "-DDN2CPP_RUNTIME_EXPORT=$RuntimeExport" }
Invoke-Stage 'configure' cmake $config
Invoke-Stage 'compile' cmake @('--build',"$out/build",'--target','app','--parallel',"$Jobs")
$paths = [ordered]@{ NativeAOT="$out/native/$name.exe"; WindAOT="$out/build/bin/$name.exe" }
$images = [ordered]@{}
foreach ($key in $paths.Keys) { $images[$key] = Read-Image $paths[$key] }
$reference = Invoke-Workload 'managed' (Get-Command dotnet.exe).Source @($inputDll)
if (@(Get-Content "$out/managed.out").Count -ne 9) { throw 'Incomplete managed baseline.' }
$samples = [Collections.Generic.List[object]]::new()
for ($round=0; $round -le $Rounds; ++$round) {
    $order = if ($round % 2) { 'WindAOT','NativeAOT' } else { 'NativeAOT','WindAOT' }
    foreach ($key in $order) {
        $run = Invoke-Workload "$key-$round" $paths[$key] @()
        if ($run.output -ne $reference.output) { throw "Different result in $($run.name)" }
        $samples.Add($run)
    }
}
$medians = [ordered]@{}
foreach ($key in $paths.Keys) {
    $data = @($samples | Where-Object { $_.name -like "$key-*" -and $_.name -ne "$key-0" })
    $medians[$key] = [ordered]@{ seconds=Get-Median $data.seconds; cpuSeconds=Get-Median $data.cpuSeconds
        observedPeakWorkingSet=Get-Median $data.observedPeakWorkingSet }
}
[ordered]@{ tool=$manifest.version; sdk=(& dotnet --version); framework="$framework"; inputSha256=$digest
    ilcResponseSha256=(Get-FileHash -LiteralPath "$out/captured/ilc.rsp").Hash
    configuration='Release'; target='win-x64'; memorySampleMs=10; compiler=$linker
    outputSha256=$reference.output; jobs=$Jobs; cppUnitKiB=$CppUnitKiB; units=$manifest.translationUnits
    reusedRuntime=[bool]$RuntimeExport; buildSeconds=$build; images=$images; rounds=$Rounds
    medians=$medians; samples=$samples } |
    ConvertTo-Json -Depth 8 | Set-Content "$out/comparison.json" -Encoding utf8NoBOM
Write-Output "PASS $Rounds timed pairs plus warmup. See $out/comparison.json"
