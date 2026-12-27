#requires -Version 7.0
# From a Windows VS Developer PowerShell, pass a trusted export's root directory.
# WindAOT is based on [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) solely to support older platforms.
[CmdletBinding()]
param([Parameter(Mandatory,Position=0)][string] $ProjectDirectory)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Run in a Windows VS Developer PowerShell.' }
Get-Command cl.exe,cmake.exe,ninja.exe -ErrorAction Stop | Out-Null
$project = (Resolve-Path -LiteralPath $ProjectDirectory).ProviderPath
$cmake = Get-Content -LiteralPath (Join-Path $project 'CMakeLists.txt') -Raw
$pattern = '(?ms)^[ \t]*function\(wind_msvc_include_prefix\).*?^[ \t]*endfunction\(\)\s*wind_msvc_include_prefix\(\)'
$probe = [regex]::Match($cmake, $pattern)
if (!$probe.Success) { throw 'The exported MSVC /showIncludes probe was not found.' }

$temp = [IO.Path]::TrimEndingDirectorySeparator(
    (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath)
$leaf = 'wind-deps-' + [guid]::NewGuid().ToString('N')
$root = Join-Path $temp $leaf
if ($root.StartsWith($project.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Set TEMP outside the exported project directory.'
}
New-Item -ItemType Directory -Path $root | Out-Null
Write-Host "Test files in $root"
@"
cmake_minimum_required(VERSION 3.20)
project(DepTest LANGUAGES CXX)
if(NOT CMAKE_CXX_COMPILER_ID STREQUAL "MSVC")
    message(FATAL_ERROR "Select MSVC in the VS Developer PowerShell")
endif()
$($probe.Value)
add_library(check_deps OBJECT dep_test.cpp)
"@ | Set-Content -LiteralPath "$root/CMakeLists.txt"
'#include "dep_test.h"', 'int value() { return TEST_VALUE; }' | Set-Content -LiteralPath "$root/dep_test.cpp"
'#define TEST_VALUE 1' | Set-Content -LiteralPath "$root/dep_test.h"

$worker = {
    param([string] $Mode)
    $ErrorActionPreference = 'Stop'
    $build = Join-Path $PSScriptRoot $Mode
    function Invoke-Checked([string] $Tool, [string[]] $Arguments) {
        & $Tool @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$Tool exited $LASTEXITCODE ($Mode)" }
    }
    Write-Host "$Mode output code page $([Console]::OutputEncoding.CodePage)"
    Invoke-Checked cmake.exe @('-S',$PSScriptRoot,'-B',$build,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release')
    if (!(Test-Path -LiteralPath "$build/CMakeFiles/rules.ninja" -PathType Leaf)) {
        throw "CMake did not generate rules.ninja ($Mode)"
    }
    Invoke-Checked ninja.exe @('-C',$build,'-j1','check_deps')
    $deps = Invoke-Checked ninja.exe @('-C',$build,'-t','deps')
    if (!($deps -match '(^|[\\/\s])dep_test\.h$')) { throw "Missing header dependency ($Mode)" }
    $plan = @('-C',$build,'-n','-v','-j1','check_deps')
    if ((Invoke-Checked ninja.exe $plan) -match 'dep_test\.cpp') { throw "Expected a clean build ($Mode)" }
    Invoke-Checked cmake.exe @('-E','touch',"$PSScriptRoot/dep_test.h")
    if (!((Invoke-Checked ninja.exe $plan) -match 'dep_test\.cpp')) { throw "Header change ignored ($Mode)" }
    Write-Host "PASS $Mode tracked dep_test.h and scheduled recompilation"
}
$script = Join-Path $root 'worker.ps1'
$worker.ToString() | Set-Content -LiteralPath $script
& $script direct
$child = Start-Process -FilePath "$PSHOME/pwsh.exe" -WindowStyle Hidden -WorkingDirectory $root -Wait -PassThru `
    -ArgumentList "-NoLogo -NoProfile -NonInteractive -File `"$script`" hidden" `
    -RedirectStandardOutput "$root/hidden.log" -RedirectStandardError "$root/hidden.err"
Get-Content -LiteralPath "$root/hidden.log"
if ($child.ExitCode -ne 0) { throw (Get-Content -LiteralPath "$root/hidden.err" -Raw) }

# Retain failures for inspection. On success remove only this test's own new tree.
$actual = (Resolve-Path -LiteralPath $root).ProviderPath
if ($actual -cne [IO.Path]::GetFullPath($root) -or [IO.Path]::GetDirectoryName($actual) -ine $temp -or
    [IO.Path]::GetFileName($actual) -cne $leaf -or
    ((Get-Item -LiteralPath $actual -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (Get-ChildItem -LiteralPath $actual -Force -Recurse -Attributes ReparsePoint)) {
    throw 'Unexpected dependency test directory.'
}
Remove-Item -LiteralPath $actual -Recurse -Force
