#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Root)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path
$out = "$Root/verification-$(Get-Date -Format yyyyMMdd-HHmmss-fff)"
[void][IO.Directory]::CreateDirectory($out)
& "$PSScriptRoot/../Measure.ps1" -Manifest "$Root/manifest.json" -Case alloc,live -VerifyOnly -OutputPath "$out/checks.json"
$stats = Get-Content "$Root/stats.json" -Raw | ConvertFrom-Json
$results = @()
if (($stats.runtimes.name -join ',') -cne 'WindBase,WindPoolRange,WindBDWGC') { throw 'Expected all three statistics builds.' }
$expected = @{ alloc = '3945329002'; live = '358099611' }
foreach ($case in 'alloc','live') {
    $base = $null
    foreach ($entry in $stats.runtimes) {
        $cmd = $entry.micro
        $name = $entry.name
        if (!$cmd.gcStats -or $cmd.diagnostics -or (Get-FileHash $cmd.exe).Hash -ne $cmd.exeSha256) { throw "Wrong statistics binary: $name" }
        $run = [ProcessProbe]::Run($cmd.exe,(Split-Path $cmd.exe),@($case,'16','200','4096'),@{},120)
        $run.Error | Set-Content -LiteralPath "$out/$case-$name.log" -Encoding utf8NoBOM
        if ($run.ExitCode -or $run.Output -cnotmatch "^WAB1 $case 16 200 4096 $($expected[$case]) [1-9]\d*( \d+){200}\s*$" -or
            $run.Error.Trim() -cnotmatch '^\[WindAOT-gc\] (\{.*\})$') { throw "Bad statistics run: $name $case. See $out" }
        $s = $Matches[1] | ConvertFrom-Json
        if (!$base) { $base = $s }
        if ($s.allocations -lt 216*4096 -or $s.allocations -ne $base.allocations -or $s.allocated_bytes -ne $base.allocated_bytes -or
            $s.object_header_bytes -ne 56 -or $s.collections -le 0 -or $s.pause_ns -le 0) { throw "Allocation or GC mismatch: $name $case" }
        if ($name -eq 'WindBDWGC') {
            $forced = if ($case -eq 'live') { 216 } else { 0 }
            if ($s.collector -ne 'BDWGC-8.2.8' -or $s.interior_pointers -ne 1 -or $s.explicit_collections -ne $forced -or
                $s.collections -lt $forced -or $s.bdwgc_allocated_bytes -lt $s.allocated_bytes -or
                $s.bdwgc_reclaimed_bytes_approx -lt $s.allocated_bytes / 2 -or $s.bdwgc_heap_bytes -ge $s.allocated_bytes) {
                throw "Missing BDWGC reclamation or explicit collection evidence: $case"
            }
        } elseif ($s.freed_objects -le 0 -or ($name -eq 'WindPoolRange') -ne ($s.pool_reuses -gt 0)) {
            throw "Missing WindAOT reclamation or pool evidence: $name $case"
        }
        $results += [ordered]@{ runtime = $name; case = $case; checksum = $expected[$case]; stats = $s }
    }
}
$results | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$out/evidence.json" -Encoding utf8NoBOM
Write-Host "Evidence $out/evidence.json"
