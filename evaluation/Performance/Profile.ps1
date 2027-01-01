# Sample one long kernel outside the timing run. Only attach to our own child.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $VariantDir,
    [Parameter(Mandatory)][ValidateSet('trees','sparse','fft','sor','lu','game','binarytrees',
        'isinst','append','newarray','alloc_mixed','alloc_medium','cast_mixed','quests','fields')][string] $Case,
    [ValidateSet(0,1)][int] $Incremental = 0,
    [int] $Mask = 0,
    [string] $CollectorDir = (Join-Path $env:VSINSTALLDIR 'Team Tools/DiagnosticsHub/Collector'),
    [string] $Xperf = 'xperf.exe'
)
$ErrorActionPreference = 'Stop'
$dir = (Resolve-Path -LiteralPath $VariantDir).ProviderPath
$exe = "$dir/build/bin/WindPerf.exe"
$collector = (Resolve-Path -LiteralPath "$CollectorDir/VSDiagnostics.exe").ProviderPath
$Xperf = (Get-Command $Xperf -CommandType Application).Source
$work = @{trees=92; sparse=1200; fft=380; sor=570; lu=1220; binarytrees=48; isinst=10000; append=10000
          newarray=10000; alloc_mixed=10000; alloc_medium=10000; cast_mixed=10000; quests=10000; fields=350}
$options = @($Case,$work[$Case])
if ($Case -eq 'game') {
    $exe = "$dir/build/bin/Flipside.Checks.exe"
    $options = @('perf',1,6,9,13,15,1,6,9,13,15)
}
$id = [guid]::NewGuid().ToString()
$output = "$dir/$Case-profile.json"
$session = Join-Path $dir "$id.diagsession"
if (Test-Path -LiteralPath $output) { throw "Profile already present in $dir." }
$previous = $env:DN2CPP_GC_INCREMENTAL
$p = $null
$started = $false
try {
    try {
        $env:DN2CPP_GC_INCREMENTAL = "$Incremental"
        $launch = @{
            FilePath=$exe; ArgumentList=$options; PassThru=$true; WindowStyle='Hidden'
            RedirectStandardOutput="$dir/$Case-stdout.log"; RedirectStandardError="$dir/$Case-stderr.log"
        }
        $p = Start-Process @launch
        if ($Mask) { $p.ProcessorAffinity = [IntPtr]$Mask }
        & $collector start $id "/attach:$($p.Id)" "/loadConfig:$CollectorDir/AgentConfigs/CpuUsageBase.json" '/package:dir'
        if ($LASTEXITCODE) { throw "VS CPU collector could not start." }
        $started = $true
        if (!$p.WaitForExit(120000)) { throw 'Kernel timed out.' }
        if ($p.ExitCode) { throw "Kernel exit code $($p.ExitCode)." }
    } finally {
        $env:DN2CPP_GC_INCREMENTAL = $previous
        if ($p -and !$p.HasExited) { $p.Kill() }
        if ($started) { & $collector stop $id "/output:$session" }
    }
    $trace = @(Get-ChildItem -LiteralPath $session -Recurse -File -Filter 'sc.user_aux.etl')
    if ($trace.Count -ne 1) { throw "Unexpected VS session layout in $session." }
    & python -B "$PSScriptRoot/profile.py" $exe $p.Id $trace[0].FullName $output --xperf $Xperf
    if ($LASTEXITCODE) { throw 'Sample reduction failed.' }
} finally {
    if (Test-Path -LiteralPath $session -PathType Container) {
        foreach ($f in (Get-ChildItem -LiteralPath $session -Recurse -File -Filter 'sc.user_aux.etl')) {
            if (!$f.LinkType -and $f.FullName.StartsWith($session+'\')) {
                Remove-Item -LiteralPath $f.FullName
            }
        }
    }
}
