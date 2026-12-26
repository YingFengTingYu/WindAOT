#requires -Version 7.2
[CmdletBinding()]
param(
    [string[]]$Manifest = @("$PSScriptRoot/artifacts/x64/manifest.json"),
    [ValidateSet('fixed','dispatch','alloc','live','race')] [string[]]$Case = @('fixed','dispatch','alloc','live'),
    [string[]]$Only,
    [ValidateRange(1,1000)] [int]$Rounds = 5,
    [ValidateSet('Both','Cold','Steady')] [string]$Phase = 'Both',
    [ValidateRange(1,1000000)] [int]$Warmup = 16,
    [ValidateRange(1,1000000)] [int]$Samples = 200,
    [ValidateRange(0,2147483647)] [int]$Work = 0,
    [hashtable]$Expected = @{},
    [ValidateRange(2,15)] [int]$Course = 3,
    [ValidateRange(1,1000000)] [int]$RaceWarmup = 256,
    [string]$Fixtures,
    [ValidateRange(1,86400)] [int]$TimeoutSeconds = 1200,
    [switch]$VerifyOnly,
    [switch]$GcStats,
    [string]$OutputPath = "$PSScriptRoot/artifacts/results-$(Get-Date -Format yyyyMMdd-HHmmss-fff).json"
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This runner uses Windows process memory counters.' }
if ($GcStats) {
    if ($Phase -eq 'Cold') { throw 'GC counters cover the full workload, including warmup.' }
    $Phase = 'Steady'
}
if (!('ProcessProbe' -as [type])) { Add-Type -Path "$PSScriptRoot/ProcessProbe.cs" }
if (Test-Path -LiteralPath $OutputPath) { throw "Choose a new OutputPath to preserve $OutputPath" }
$OutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $OutputPath))
$Case = @($Case | ForEach-Object { $_.ToLowerInvariant() } | Select-Object -Unique)
$batch = @{ fixed = 4096; dispatch = 65536; alloc = 4096; live = 4096 }
$golden = @{ fixed = '2149888694'; dispatch = '4086497530'; alloc = '3945329002'; live = '358099611' }
if ($Work -eq 1024) { $golden = @{ fixed = '3845567086'; dispatch = '1913093249'; alloc = '3830771976'; live = '3095219867' } }
foreach ($key in $Case) {
    if ($key -eq 'race') { continue }
    if ($Work -gt 0 -and $Work -ne $batch[$key]) {
        $batch[$key] = $Work
        if ($Work -ne 1024) { $golden[$key] = $null }
    }
    if ($Expected.ContainsKey($key)) { $golden[$key] = [string]$Expected[$key] }
}
$report = [ordered]@{
    schema = 1; status = 'verifying'; startedUtc = [DateTime]::UtcNow.ToString('o')
    os = [Environment]::OSVersion.VersionString; cpu = $env:PROCESSOR_IDENTIFIER
    logicalProcessors = [Environment]::ProcessorCount; powershell = "$($PSVersionTable.PSVersion)"
    configuration = 'Release'; diagnostics = $false; gcStats = $GcStats.IsPresent; order = 'forward/reverse alternating'
    cases = $Case; rounds = $Rounds; phase = $Phase; verifyOnly = $VerifyOnly.IsPresent
    warmup = $Warmup; samples = $Samples; batch = $batch; timeoutSeconds = $TimeoutSeconds
    inputs = @{}; manifests = @(); skipped = @(); checks = @(); runs = @(); summary = @()
}
function Save-Report {
    $report | ConvertTo-Json -Depth 24 -Compress | Set-Content -LiteralPath $OutputPath -Encoding utf8NoBOM
}
function Get-Sha([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }

function Test-RaceInputs($command, $identity, [string]$name) {
    # Check the files actually staged for this runtime, even if it is an
    # external command without a game dependency manifest.
    $content = if ($command['assetRoot']) {
        [IO.Path]::GetFullPath($command.assetRoot, $command.cwd)
    } else { Join-Path $command.cwd 'wind-assets' }
    if (!(Test-Path -LiteralPath "$content/Flipside.catalog" -PathType Leaf)) {
        throw "$name has no Flipside catalog in $content"
    }
    $items = @(Get-ChildItem -LiteralPath $content -File -Recurse | ForEach-Object {
        $relative = [IO.Path]::GetRelativePath($content, $_.FullName).Replace('\','/')
        "$(Get-Sha $_.FullName)  $relative"
    } | Sort-Object)
    if ($report.race['assets'] -and ($report.race.assets -join "`n") -cne ($items -join "`n")) {
        throw "Race assets differ for $name"
    }
    $report.race.assets = $items
    foreach ($file in 'Flipside.Game.dll','WindEngine.dll') {
        $hash = if ($identity) { $identity[$file] }
        $local = Join-Path $command.cwd $file
        if (Test-Path -LiteralPath $local -PathType Leaf) {
            $actual = Get-Sha $local
            if ($hash -and $hash -ne $actual) { throw "$name changed $file" }
            $hash = $actual
        }
        if (!$hash) { continue }
        if ($report.race.game[$file] -and $report.race.game[$file] -ne $hash) {
            throw "Race inputs differ for $file in $name"
        }
        $report.race.game[$file] = $hash
    }
}

$entries = [ordered]@{}
$arch = $null
foreach ($file in $Manifest) {
    $file = (Resolve-Path -LiteralPath $file).Path
    $root = Split-Path -Parent $file
    $spec = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json -AsHashtable
    if ($spec['architecture']) {
        if ($arch -and $arch -ne $spec['architecture']) { throw 'Do not combine architectures in one measurement.' }
        $arch = $spec['architecture']
    }
    if ($spec['configuration'] -and $spec['configuration'] -ne 'Release') { throw "$file is not Release" }
    if (!$Fixtures -and $spec['fixtures']) { $Fixtures = [IO.Path]::GetFullPath($spec['fixtures'], $root) }
    foreach ($entry in $spec['runtimes']) {
        $name = [string]$entry['name']
        if (!$name -or $entries.Contains($name)) { throw "Missing or duplicate runtime name '$name' in $file" }
        $entries[$name] = @{ runtime = $entry; root = $root; game = $spec['game'] }
    }
    $report.manifests += @{ path = $file; sha256 = Get-Sha $file; spec = $spec }
}
$report.architecture = $arch
foreach ($name in $Only) { if (!$entries.Contains($name)) { throw "Unknown runtime '$name'" } }

if ('race' -in $Case) {
    if (!$Fixtures) { throw 'Set -Fixtures to the Flipside.Checks/Fixtures directory.' }
    $prefix = Join-Path $Fixtures ('track{0:D2}-dual' -f $Course)
    $commands = (Resolve-Path -LiteralPath "$prefix.inputs").Path
    $fixture = Get-Content -LiteralPath "$prefix.json" -Raw | ConvertFrom-Json
    $sha = Get-Sha $commands
    if ($Course -eq 3 -and $sha -ne 'F46BCEB05C5E1C354DE1C29D4A99EF59D9D8B21362251176C1621C67555B2035') {
        throw 'Track 03 does not match Flipside 1.0.2.'
    }
    if ($fixture.Seed -ne 37 -or $fixture.Laps -ne 3 -or $fixture.Frames * 2 -ne (Get-Item $commands).Length -or
        $RaceWarmup -ge $fixture.Frames) { throw 'Invalid replay fixture or warmup.' }
    $report.race = @{ course = $Course; warmup = $RaceWarmup; commands = $commands; inputSha256 = $sha; game = @{}
        fixtureSha256 = Get-Sha "$prefix.json"; expected = $fixture }
    $golden.race = $fixture.FinalState
    if ($Course -eq 3) { $golden.cold = '955A35EE' }
}

$plans = @{}
foreach ($key in $Case) {
    $suite = if ($key -eq 'race') { 'race' } else { 'micro' }
    $plans[$key] = @()
    foreach ($name in $entries.Keys) {
        if ($Only -and $name -notin $Only) { continue }
        $entry = $entries[$name].runtime
        $cmd = $entry[$suite]
        if (!$cmd -or ($cmd['cases'] -and $key -notin $cmd['cases']) -or ($entry['cases'] -and $key -notin $entry['cases'])) {
            $report.skipped += @{ runtime = $name; case = $key; reason = 'not declared by manifest' }
            continue
        }
        if ($cmd['diagnostics'] -or [bool]$cmd['gcStats'] -ne $GcStats.IsPresent) {
            throw "Keep timing and -GcStats builds separate: $name $key"
        }
        $root = $entries[$name].root
        $cmd.exe = [IO.Path]::GetFullPath($cmd['exe'], $root)
        $cmd.cwd = if ($cmd['cwd']) { [IO.Path]::GetFullPath($cmd['cwd'], $root) } else { Split-Path -Parent $cmd.exe }
        $actual = Get-Sha $cmd.exe
        if ($cmd['exeSha256'] -and $cmd.exeSha256 -ne $actual) { throw "Executable changed: $($cmd.exe)" }
        $cmd.exeSha256 = $actual
        if ($cmd['inputSha256']) {
            $inputSha = $cmd.inputSha256
            if ($report.inputs[$suite] -and $report.inputs[$suite] -ne $inputSha) { throw "$suite has different IL inputs" }
            if ($cmd['args'] -and $cmd.args[0] -like '*.dll' -and
                (Get-Sha ([IO.Path]::GetFullPath($cmd.args[0],$cmd.cwd))) -ne $inputSha) { throw "$name entry assembly changed" }
            $report.inputs[$suite] = $inputSha
        }
        if ($key -eq 'race') { Test-RaceInputs $cmd $entries[$name].game $name }
        $plans[$key] += @{ name = $name; cmd = $cmd; case = $key }
    }
    if (!$plans[$key].Count) { Write-Warning "No selected runtime declares $key" }
}
$Case = @($Case | Where-Object { $plans[$_].Count })
if (!$Case.Count) {
    $report.status = 'unsupported'
    Save-Report
    throw "No selected runtime implements the requested cases. See $OutputPath"
}

function Invoke-Workload($plan, [string]$mode, [int]$round) {
    $cmd = $plan.cmd
    $key = $plan.case
    $label = "$($plan.name) $key $mode"
    $params = @()
    if ($cmd['args']) { $params += $cmd.args }
    $envVars = if ($cmd['env']) { $cmd.env } else { @{} }
    if ($key -eq 'race') {
        $arg = if ($mode -eq 'steady') { "$RaceWarmup" } else { $mode }
        $params += @("$Course",$commands,$arg)
    } else {
        $skip = if ($mode -eq 'steady') { $Warmup } else { 0 }
        $count = if ($mode -eq 'steady') { $Samples } else { 1 }
        $params += @($key,"$skip","$count","$($batch[$key])")
    }
    Write-Host "[$round] $label"
    $run = [ProcessProbe]::Run($cmd.exe,$cmd.cwd,$params,$envVars,$TimeoutSeconds)
    if ($run.ExitCode -ne 0) { throw "$label exited $($run.ExitCode) $($run.Error) $($run.Output)" }
    if ($GcStats) {
        if ($run.Error.Trim() -notmatch '^\[WindAOT-gc\] (\{[^\r\n]+\})$') {
            throw "$label expected a single GC report. $($run.Error)"
        }
        $stats = $Matches[1] | ConvertFrom-Json -AsHashtable
        if ($stats.version -ne 1 -or $stats.collections -ne ($stats.pause_histogram | Measure-Object -Sum).Sum -or
            $stats.pause_ns -ne ($stats.roots_ns + $stats.trace_ns + $stats.sweep_ns)) {
            throw "$label inconsistent GC report"
        }
    } elseif ($run.Error -match '\[WindAOT-gc\]') { throw "$label emitted GC statistics. Use a performance build." }
    $lines = @($run.Output -split '\r?\n' | Where-Object { $_ -match '^WA[BR]1 ' })
    if ($lines.Count -ne 1) { throw "$label did not return exactly one benchmark record. $($run.Error)" }
    $fields = $lines[0].Trim() -split '\s+'
    if ($key -eq 'race') {
        if ($fields.Count -lt 9 -or $fields[0] -ne 'WAR1' -or $fields[1] -ne "$Course" -or $fields[2] -ne $arg) {
            throw "$label returned a different race configuration"
        }
        if ($mode -eq 'cold') {
            if ($fields[3] -ne '1') { throw "$label must stop at the first frame" }
            if (!$golden['cold']) { $golden.cold = $fields[6] }
            if ($fields[6] -ne $golden.cold) { throw "$label first-frame checksum mismatch" }
        } elseif ($fields[3] -ne "$($fixture.Frames)" -or $fields[4] -ne "$($fixture.Winner)" -or
                  $fields[5] -ne "$($fixture.Score)" -or $fields[6] -ne $golden.race) {
            throw "$label final state mismatch: $($lines[0].Substring(0,[Math]::Min(100,$lines[0].Length)))"
        }
        if ($mode -eq 'verify' -and $fields[7] -ne $fixture.TrajectorySha256) { throw "$label trajectory mismatch" }
        $checksum = $fields[6]
        $first = 9
        $count = if ($mode -eq 'steady') { $fixture.Frames - $RaceWarmup } else { 0 }
    } else {
        if ($fields.Count -lt 7 -or $fields[0] -ne 'WAB1' -or $fields[1] -ne $key -or $fields[2] -ne "$skip" -or
            $fields[3] -ne "$count" -or $fields[4] -ne "$($batch[$key])") { throw "$label returned a different batch configuration" }
        $checksum = $fields[5]
        if (!$golden[$key]) {
            if ($plan.name -ne 'Jit') { throw "Custom -Work requires Jit as reference or -Expected for $key" }
            $golden[$key] = $checksum
        }
        if ($checksum -ne $golden[$key]) { throw "$label checksum $checksum differs from $($golden[$key])" }
        $first = 7
    }
    $frequency = [long]$fields[$first - 1]
    if ($frequency -le 0 -or $fields.Count -ne $first + $count) { throw "$label invalid clock or sample count" }
    $record = [ordered]@{ case = $key; runtime = $plan.name; checksum = $checksum }
    if ($mode -eq 'verify') {
        if ($key -eq 'race') { $record.trajectorySha256 = $fields[7] }
        return $record
    }
    $record.round = $round
    if ($GcStats) {
        # The diagnostic run uses the same workload and checksum, but contributes
        # no wall or tick times to performance summaries.
        $record.phase = 'gc'
        $record.stats = $stats
        $record.peakWorkingSetBytes = $run.PeakWorkingSetBytes
        return $record
    }
    $record.phase = $mode
    $record.wallMs = $run.WallMs
    $record.peakWorkingSetBytes = $run.PeakWorkingSetBytes
    if ($mode -eq 'steady') {
        $ticks = [long[]]$fields[$first..($fields.Count - 1)]
        if ($ticks -lt 0 -or !($ticks -gt 0)) { throw "$label bad timestamps. Increase batch size." }
        $record.frequency = $frequency
        $record.ticks = $ticks
    }
    return $record
}

function Get-Summary($group) {
    $head = $group[0]
    $values = [Collections.Generic.List[double]]::new()
    $unit = 'ms/process'
    $peak = 0L
    foreach ($sample in $group) {
        $peak = [Math]::Max($peak, $sample.peakWorkingSetBytes)
        if ($head.phase -eq 'cold') { $values.Add($sample.wallMs); continue }
        $scale = 1e9 / $sample.frequency
        if ($head.case -eq 'race') { $unit = 'ns/tick' }
        elseif ($head.case -eq 'live') { $unit = 'ns/batch' }
        else { $unit = 'ns/op'; $scale /= $batch[$head.case] }
        foreach ($tick in $sample.ticks) { $values.Add($scale * $tick) }
    }
    $values.Sort()
    $n = $values.Count
    $lo = [int][Math]::Floor(($n - 1) / 2)
    $hi = [int][Math]::Floor($n / 2)
    return [ordered]@{
        case = $head.case; runtime = $head.runtime; phase = $head.phase; unit = $unit
        processes = $group.Count; samples = $n; median = ($values[$lo] + $values[$hi]) / 2
        p99 = $values[[int][Math]::Ceiling($n * 0.99) - 1]
        mean = ($values | Measure-Object -Average).Average; peakWorkingSetBytes = $peak
    }
}

try {
    # No measured process is started until all selected programs have passed.
    foreach ($key in $Case) {
        $verify = $plans[$key]
        if (!$golden[$key]) { $verify = $verify | Sort-Object { $_.name -ne 'Jit' } }
        foreach ($plan in $verify) { $report.checks += Invoke-Workload $plan 'verify' 0 }
    }
    if (!$VerifyOnly) {
        $report.status = if ($GcStats) { 'profiling' } else { 'measuring' }
        Save-Report
        $phases = if ($Phase -eq 'Both') { 'cold','steady' } else { $Phase.ToLowerInvariant() }
        for ($round = 1; $round -le $Rounds; ++$round) {
            foreach ($key in $Case) {
                $order = $plans[$key].Clone()
                if ($round % 2 -eq 0) { [Array]::Reverse($order) }
                foreach ($mode in $phases) {
                    foreach ($plan in $order) { $report.runs += Invoke-Workload $plan $mode $round }
                }
            }
            Save-Report
        }
        if (!$GcStats) {
            foreach ($group in ($report.runs | ForEach-Object { [pscustomobject]$_ } | Group-Object case,runtime,phase)) {
                $report.summary += Get-Summary $group.Group
            }
        }
    }
    $report.status = 'passed'
} catch {
    $report.status = 'failed'
    $report.failure = $_.Exception.Message
    throw
} finally {
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    Save-Report
    Write-Host "Report $OutputPath"
}
if ($GcStats) {
    foreach ($run in $report.runs) {
        [pscustomobject]@{
            runtime = $run.runtime; case = $run.case; round = $run.round
            allocations = $run.stats.allocations; allocatedBytes = $run.stats.allocated_bytes
            collections = $run.stats.collections; pausesMs = $run.stats.pause_ns / 1e6
            maxPauseMs = $run.stats.max_pause_ns / 1e6; heapWaitMs = $run.stats.heap_lock_wait_ns / 1e6
        }
    }
} elseif (!$VerifyOnly) { $report.summary | ForEach-Object { [pscustomobject]$_ } | Format-Table -AutoSize }
