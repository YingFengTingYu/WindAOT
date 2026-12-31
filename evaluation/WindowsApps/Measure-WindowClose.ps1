#requires -Version 7.2
# Compare Activate.ps1 receipts with the original package and native compiler
# output. Run on the machine that performed the activations while it still has
# the event logs. Only aggregate counts leave the local logs.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][object[]] $Samples,
    [Parameter(Mandatory)][string] $Out
)
$ErrorActionPreference = 'Stop'
$channels = 'Application', 'Microsoft-Windows-AppModel-Runtime/Admin', 'Microsoft-Windows-TWinUI/Operational'
$applicationIds = 1000, 1001, 1002, 1005, 1026, 5973
foreach ($channel in $channels) {
    if (!(Get-WinEvent -ListLog $channel).IsEnabled) { throw "Log disabled: $channel" }
}

function Get-UtcTime($value) {
    # ConvertFrom-Json can return either an ISO string or a DateTime.
    if ($value -is [datetime]) { return $value.ToUniversalTime() }
    return [datetimeoffset]::Parse($value).UtcDateTime
}

$results = foreach ($sample in $Samples) {
    $folder = $sample.Activation
    $run = Get-Content -LiteralPath "$folder\activation.json" -Raw | ConvertFrom-Json
    $layout = "$folder\unpacked"
    $manifest = [xml][IO.File]::ReadAllText("$layout\AppxManifest.xml")
    $exe = $manifest.Package.Applications.Application.Executable
    $name = $manifest.Package.Identity.Name
    if (!$run.activated -or !$run.passed -or !$run.packageRemoved -or !$name -or !$exe -or
        $run.package -ne $run.processIdentity -or !$run.package.StartsWith($name + '_') -or
        $run.exeSha256 -ne (Get-FileHash -LiteralPath "$layout\$exe").Hash -or
        $run.exeSha256 -ne (Get-FileHash -LiteralPath $sample.NativeImage).Hash -or
        $run.appxSha256 -ne (Get-FileHash -LiteralPath $sample.Package).Hash) {
        throw "Package, image or activation mismatch in $folder"
    }
    $record = [ordered]@{
        build = $sample.Build
        application = $exe
        architecture = $run.architecture
        system = $run.system
        packageSha256 = $run.appxSha256.ToLowerInvariant()
        exeSha256 = $run.exeSha256.ToLowerInvariant()
        packageRemoved = $run.packageRemoved
        activatedUtc = $run.activatedUtc
        exitCode = $run.exitCode
    }
    if ($sample.Project) {
        $record.projectSha256 = (Get-FileHash -LiteralPath $sample.Project).Hash.ToLowerInvariant()
    }
    $begin = Get-UtcTime $run.activatedUtc
    $end = Get-UtcTime $run.removalStartedUtc
    if ($run.view) {
        $request = Get-UtcTime $run.closeRequestedUtc
        $exit = Get-UtcTime $run.exitedUtc
        if (!$run.closePosted -or $run.closeTarget -ne 'ApplicationFrameWindow' -or
            $run.beforeRemoval -ne 'exited' -or $run.window.class -ne 'Windows.UI.Core.CoreWindow' -or
            $run.visibleForMs -lt 4000 -or $request -lt $begin -or $exit -lt $request -or $exit -gt $end) {
            throw "Could not verify close before removal in $folder"
        }
        $record.closeTarget = $run.closeTarget
        $record.visibleForMs = $run.visibleForMs + [int]$run.receipt.additionalDwell
        $record.closeRequestedUtc = $run.closeRequestedUtc
        $record.exitedUtc = $run.exitedUtc
        $record.closeToExitMs = [math]::Round(($exit - $request).TotalMilliseconds, 2)
    } else {
        if ($run.mainResult -ne '0') { throw "Missing successful Main result in $folder" }
        $record.mainResult = 0
    }
    $record.removalStartedUtc = $run.removalStartedUtc
    $through = $end.AddSeconds(15)
    if ([datetime]::UtcNow -lt $through) { throw 'Allow 15 seconds after the last run for event delivery.' }
    $matchesByChannel = [ordered]@{}
    $names = [regex]::Escape($exe) + '|' + [regex]::Escape($name)
    foreach ($channel in $channels) {
        $query = @{ LogName = $channel; StartTime = $begin.AddSeconds(-1).ToLocalTime(); EndTime = $through.ToLocalTime() }
        if ($channel -eq 'Application') { $query.Id = $applicationIds }
        else { $query.Level = 1, 2, 3 }
        try { $events = @(Get-WinEvent -FilterHashtable $query -ErrorAction Stop) }
        catch {
            if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound,*') { throw }
            $events = @()
        }
        $matchesByChannel[$channel] = @($events | Where-Object { $_.ToXml() -match $names }).Count
    }
    $record.matchingEvents = $matchesByChannel
    $record
}
[ordered]@{
    method = 'WM_SYSCOMMAND / SC_CLOSE on verified ApplicationFrameWindow, or independent Main result'
    applicationEventIds = $applicationIds
    appModelAndTWinUILevels = @(1, 2, 3)
    eventWindow = '1 second before activation through 15 seconds after start of removal, matching executable or package name'
    tests = @($results)
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $Out -Encoding utf8NoBOM
