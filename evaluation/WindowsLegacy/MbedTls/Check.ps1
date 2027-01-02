param(
    [Parameter(Mandatory)][ValidateSet("x86", "x64")][string]$Arch,
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$Out
)

# Run in the XP-capable developer environment used for this archive.
$ErrorActionPreference = "Stop"
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
$lib = (Resolve-Path -LiteralPath $Archive).Path
$dest = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $dest) { throw "Select a new output directory" }
[void](New-Item -ItemType Directory -Path $dest)
$target, $floor, $subsystem = if ($Arch -eq "x86") {
    "0x0501", "5.1", "5.01"
} else {
    "0x0502", "5.2", "5.02"
}
$defs = @("/D_WIN32_WINNT=$target", "/DWINVER=$target", "/DWIN32_LEAN_AND_MEAN",
          "/I$root/runtime/core/security/mbedtls", "/I$root/third_party/mbedtls/include")
$obj = "$dest/Probe.obj"
$exe = "$dest/LegacyMbedTls.exe"
Get-FileHash -LiteralPath $lib | Export-Csv "$dest/archive.csv"
cl.exe /nologo /W4 /WX /MT /O1 /c @defs "$PSScriptRoot/Probe.c" "/Fo$obj" *> "$dest/compile.log"
if ($LASTEXITCODE) { throw "See $dest/compile.log" }
link.exe /nologo "/SUBSYSTEM:CONSOLE,$subsystem" "/MACHINE:$Arch" "/OUT:$exe" $obj $lib advapi32.lib ws2_32.lib *> "$dest/link.log"
if ($LASTEXITCODE) { throw "See $dest/link.log" }
dumpbin.exe /headers /imports $exe *> "$dest/imports.log"
if ($LASTEXITCODE) { throw "See $dest/imports.log" }
cmake "-DWINDAOT_IMAGE=$exe" "-DWINDAOT_CPU=$Arch" "-DWINDAOT_MIN_OS=$floor" `
    "-DWINDAOT_DUMPBIN=$((Get-Command dumpbin.exe).Source)" `
    -P "$root/src/WindAOT/templates/CheckWindows.cmake" *> "$dest/pe.log"
if ($LASTEXITCODE) { throw "See $dest/pe.log" }
& $exe *> "$dest/host.log"
$rc = $LASTEXITCODE
"host=$rc" | Set-Content "$dest/exit.txt"
if ($rc) { throw "Native probe exited $rc" }
Get-Content "$dest/pe.log", "$dest/host.log"
