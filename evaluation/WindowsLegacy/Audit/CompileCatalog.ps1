param(
    [Parameter(Mandatory)][ValidateSet('x86','x64')][string]$Arch,
    [Parameter(Mandatory)][string]$Out,
    [string]$Contracts,
    [string]$Forwarders,
    [switch]$WinHttpMapping
)
# Run in the appropriate XP-capable developer shell. Keep compilation,
# linking and PE validation distinct from a run inside a reference guest.
$ErrorActionPreference = 'Stop'
$outDir = [IO.Path]::GetFullPath($Out)
$bin = Join-Path $outDir 'bin'
if (Test-Path $bin) { throw "Use a new output directory for $Arch" }
[void](New-Item -ItemType Directory $bin)
$target, $version, $floor = if ($Arch -eq 'x86') {
    '0x0501', '5.01', '5.1'
} else {
    '0x0502', '5.02', '5.2'
}
$reader = if ($Contracts) { 'ContractHosts' } elseif ($Forwarders) { 'SystemLookups' } else { 'ExportCatalog' }
if (($Contracts -and $Forwarders) -or (($Contracts -or $Forwarders) -and $WinHttpMapping)) {
    throw 'Use separate probes for contracts, forwarders and WinHTTP'
}
$defines = @()
if ($WinHttpMapping) { $defines += '/DWINDAOT_AUDIT_WINHTTP' }
$exe = Join-Path $bin "$reader.exe"
$obj = Join-Path $outDir "$reader.obj"
cl.exe /nologo /EHsc /W4 /WX /MT /O1 "/D_WIN32_WINNT=$target" "/DWINVER=$target" @defines /c `
    "$PSScriptRoot/$reader.cpp" "/Fo$obj" *> "$outDir/compile.log"
if ($LASTEXITCODE) { throw "See $outDir/compile.log" }
link.exe /nologo "/subsystem:console,$version" "/machine:$Arch" "/out:$exe" $obj *> "$outDir/link.log"
if ($LASTEXITCODE) { throw "See $outDir/link.log" }
cmake "-DWINDAOT_IMAGE=$exe" "-DWINDAOT_MIN_OS=$floor" "-DWINDAOT_CPU=$Arch" `
    "-DWINDAOT_DUMPBIN=$((Get-Command dumpbin.exe).Source)" `
    -P "$PSScriptRoot/../../../src/WindAOT/templates/CheckWindows.cmake" *> "$outDir/pe.log"
if ($LASTEXITCODE) { throw "See $outDir/pe.log" }
if ($Contracts) {
    $list = "$bin/contracts.txt"
    $names = @(Get-Content -LiteralPath $Contracts)
    if (!$names.Count -or ($names -cnotmatch '^(api|ext)-ms-win-[a-z0-9-]+\.dll$')) {
        throw 'Expected system API-set contract names'
    }
    $names | Sort-Object -Unique | Set-Content -LiteralPath $list -Encoding Ascii
} elseif ($Forwarders) {
    $list = "$bin/forwarders.txt"
    $names = @(Get-Content -LiteralPath $Forwarders)
    if (!$names.Count -or ($names -cnotmatch '^kernel32\.dll![a-zA-Z_][a-zA-Z_0-9]+$')) {
        throw 'Expected named Kernel32 exports'
    }
    $names | Sort-Object -CaseSensitive -Unique | Set-Content -LiteralPath $list -Encoding Ascii
} elseif ($WinHttpMapping) {
    $list = "$bin/modules.txt"
    'winhttp.dll' | Set-Content -LiteralPath $list -Encoding Ascii
} else {
    $list = "$bin/modules.txt"
    Copy-Item -LiteralPath "$PSScriptRoot/modules.txt" -Destination $list
}
Get-FileHash -LiteralPath $exe, $list | Export-Csv "$outDir/inputs.csv"
Get-Content "$outDir/pe.log" -First 1
