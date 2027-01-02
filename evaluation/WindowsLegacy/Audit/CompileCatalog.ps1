param(
    [Parameter(Mandatory)][ValidateSet('x86','x64')][string]$Arch,
    [Parameter(Mandatory)][string]$Out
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
$exe = Join-Path $bin 'ExportCatalog.exe'
$obj = Join-Path $outDir 'ExportCatalog.obj'
cl.exe /nologo /EHsc /W4 /WX /MT /O1 "/D_WIN32_WINNT=$target" "/DWINVER=$target" /c `
    "$PSScriptRoot/ExportCatalog.cpp" "/Fo$obj" *> "$outDir/compile.log"
if ($LASTEXITCODE) { throw "See $outDir/compile.log" }
link.exe /nologo "/subsystem:console,$version" "/machine:$Arch" "/out:$exe" $obj *> "$outDir/link.log"
if ($LASTEXITCODE) { throw "See $outDir/link.log" }
cmake "-DWINDAOT_IMAGE=$exe" "-DWINDAOT_MIN_OS=$floor" "-DWINDAOT_CPU=$Arch" `
    "-DWINDAOT_DUMPBIN=$((Get-Command dumpbin.exe).Source)" `
    -P "$PSScriptRoot/../../../src/WindAOT/templates/CheckWindows.cmake" *> "$outDir/pe.log"
if ($LASTEXITCODE) { throw "See $outDir/pe.log" }
Copy-Item -LiteralPath "$PSScriptRoot/modules.txt" -Destination $bin
Get-FileHash -LiteralPath $exe, "$bin/modules.txt" | Export-Csv -NoTypeInformation "$outDir/inputs.csv"
Get-Content "$outDir/pe.log" -First 1
