#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Out,
    [ValidateSet('x86','x64','arm64')][string]$Arch = 'x64',
    [ValidateSet('UwpFiles','WindowsStorage','WindowsFinalizers','WinrtArrays','ComTrackerCalls','ComTrackerRcw','ComWeakRcw')]
    [string[]]$Cases = @('UwpFiles','WindowsStorage','WindowsFinalizers','WinrtArrays','ComTrackerCalls','ComTrackerRcw','ComWeakRcw'),
    [string]$Sdk = '10.0.26100.0',
    [string]$Minimum = '10.0.19041.0',
    [string]$Toolset = 'v145',
    [ValidateRange(1,32)][int]$Jobs = 2
)
$ErrorActionPreference = 'Stop'
$Tool = (Resolve-Path -LiteralPath $Tool).Path
$Out = [IO.Path]::GetFullPath($Out)
$metadata = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\UnionMetadata\$Sdk\Windows.winmd"
if (!(Test-Path -LiteralPath $metadata)) { throw "No Windows.winmd at $metadata" }

foreach ($case in $Cases) {
    $root = Join-Path $Out "$case-$Arch"
    if (Test-Path -LiteralPath $root) { throw "Choose a new test directory. Already exists: $root" }
    $dir = switch ($case) {
        UwpFiles { Join-Path $PSScriptRoot 'Files' }
        WindowsStorage { Join-Path $PSScriptRoot 'Storage' }
        WindowsFinalizers { Join-Path $PSScriptRoot 'Finalizers' }
        WinrtArrays { Join-Path $PSScriptRoot 'Arrays' }
        default { Join-Path $PSScriptRoot "..\$case" }
    }
    $source = Join-Path $dir "$case.csproj"
    $project = Join-Path $root 'project'
    $managed = Join-Path $root 'managed'
    $result = Join-Path $root 'activation'
    $id = "WindAOT.Tests.$case.$Arch"
    dotnet build $source -c Release --artifacts-path "$root\dotnet" -o $managed -p:WindowsApp=true -v:q
    if ($LASTEXITCODE) { throw "$case managed compile failed" }
    dotnet $Tool "$managed\$case.dll" --platform windows --windows-model uwp --target $Arch --jobs $Jobs `
        --windows-family desktop --windows-toolset $Toolset --windows-sdk $Sdk --min-os $Minimum `
        --windows-package $id --winmd $metadata -o $project
    if ($LASTEXITCODE) { throw "$case export failed" }
    if ($case -in 'ComTrackerRcw', 'ComWeakRcw') {
        # Link the SDK mock into the test executable. No additional DLL
        # deployment, application-side registration or custom trust needed.
        $probe = if ($case -eq 'ComWeakRcw') { 'ComWeakProbe.cpp' } else { 'ComTrackerProbe.cpp' }
        Copy-Item -LiteralPath "$dir\$probe" -Destination "$project\ComProbe.cpp"
        Add-Content -LiteralPath "$project\CMakeLists.txt" -Value @'

target_sources(program PRIVATE "${CMAKE_CURRENT_LIST_DIR}/ComProbe.cpp")
set_source_files_properties(ComProbe.cpp TARGET_DIRECTORY program PROPERTIES SKIP_PRECOMPILE_HEADERS ON)
'@
    }
    python -B "$project\windows\build.py" --diagnostics --jobs $Jobs
    if ($LASTEXITCODE) { throw "$case package build failed" }
    if ($Arch -eq 'arm64') {
        Write-Output "CROSS-LINK $case $Arch"
        continue
    }
    & "$PSScriptRoot\Activate.ps1" -Appx "$project\build-$Arch\$case-$Arch.appx" -Out $result
    $expected = switch ($case) {
        UwpFiles { 'PASS UwpFiles' }
        WindowsStorage { 'PASS WindowsStorage' }
        WindowsFinalizers { 'PASS WindowsFinalizers' }
        WinrtArrays { 'PASS WinRT byte array and guard bytes' }
        ComTrackerCalls { 'COM tracker ABI, identity and lifetime passed' }
        ComTrackerRcw { 'COM tracker manager, RCW identity, finalizer and thread teardown passed' }
        ComWeakRcw { 'COM weak reference rehydration, identity and expiration passed' }
    }
    $lines = Get-Content -LiteralPath "$result\windaot-stdout.txt"
    if ($lines -cnotcontains $expected) { throw "Missing $case completion record" }
    Write-Output "PASS $case $Arch"
}
