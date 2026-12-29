#requires -Version 7.2
# Run with a native x64 C++11 toolchain, CMake and Ninja on PATH.
# Linux uses CC/CXX from the environment or CMake's normal compiler discovery.
# For an isolated toolchain pass -ToolchainFile or -Sysroot. Seed is a NativeAOT publish.
# Managed is the matching managed publish. Both input directories remain read-only.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Seed,
    [Parameter(Mandatory)][string] $Managed,
    [Parameter(Mandatory)][string] $Out,
    [ValidateRange(1, 2147483647)][int] $Jobs = 2,
    [string] $RuntimeExport,
    [string] $ToolchainFile,
    [string] $Sysroot,
    [string] $OpenSslPal
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version Latest

. "$PSScriptRoot/BootstrapHost.ps1"
$platform = Get-BootstrapPlatform
if ($OpenSslPal -and !$IsLinux) { throw 'OpenSslPal is only used for Linux bootstrap.' }

# Mono.Cecil reaches signing APIs beyond the portable digest subset. Use the
# NativeAOT pack restored for the seed as the source of target libraries.
function Resolve-BootstrapOpenSslPal([string] $Path, [string] $Framework) {
    if (!$Path) {
        $rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
        if ($rid -cnotin 'linux-x64','linux-musl-x64' -or $Framework -cnotmatch '^11[.]0[.][0-9]+$') {
            throw "Pass -OpenSslPal for the target runtime $rid $Framework."
        }
        $packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }
        $pack = "microsoft.netcore.app.runtime.nativeaot.$rid"
        $Path = "$packages/$pack/$Framework/runtimes/$rid/native/libSystem.Security.Cryptography.Native.OpenSsl.a"
        $core = "$packages/microsoft.netcore.app.runtime.$rid/$Framework/runtimes/$rid/lib/net11.0/System.Private.CoreLib.dll"
        if (!(Test-Path -LiteralPath $core -PathType Leaf) -or (Get-Digest $core) -ne $coreHash) {
            throw "No matching seed CoreLib at $core. Set NUGET_PACKAGES or pass -OpenSslPal for the seed."
        }
    }
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Missing Linux OpenSSL PAL at $Path. Restore the seed's NativeAOT pack or pass -OpenSslPal."
    }
    return (Resolve-Path -LiteralPath $Path).ProviderPath
}

function Get-Tree([string] $Root) {
    $files = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($item in Get-ChildItem -LiteralPath $Root -Force -Recurse) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link $($item.FullName)" }
        if (!$item.PSIsContainer) {
            $name = [IO.Path]::GetRelativePath($Root, $item.FullName).Replace('\', '/')
            $files.Add($name, (Get-Digest $item.FullName))
        }
    }
    return ,$files
}

function Compare-Files([string] $Label, $First, $Second) {
    $names = [Collections.Generic.SortedSet[string]]::new($First.Keys, [StringComparer]::Ordinal)
    $names.UnionWith($Second.Keys)
    foreach ($name in $names) {
        if (!$First.ContainsKey($name)) { throw "$Label missing from first tree: $name" }
        if (!$Second.ContainsKey($name)) { throw "$Label missing from second tree: $name" }
        if ($First[$name] -cne $Second[$name]) { throw "$Label differs at $name ($($First[$name]) vs $($Second[$name]))" }
    }
}

function Read-Project([string] $Root) {
    $files = Get-Tree $Root
    if (!$files.Remove('SHA256SUMS')) { throw "Missing SHA256SUMS in $Root" }
    $lines = [IO.File]::ReadAllLines("$Root/SHA256SUMS")
    $index = 0
    foreach ($name in $files.Keys) {
        if ($index -ge $lines.Length -or $lines[$index] -cne "$($files[$name])  $name") {
            throw "SHA256SUMS mismatch in $Root at $name (line $($index + 1))"
        }
        $index++
    }
    if ($index -ne $lines.Length) { throw "Extra SHA256SUMS entry in $Root at $($lines[$index])" }
    return ,$files
}

function Invoke-Step([string] $Name, [string] $Command, [string[]] $Options) {
    Write-Host "Running $Name"
    & $Command @Options 1> "$Out/$Name.out" 2> "$Out/$Name.err"
    if ($LASTEXITCODE -ne 0) { throw "$Name exited $LASTEXITCODE. See $Out/$Name.out and $Out/$Name.err" }
}

function Export-Compiler([string] $Name, [string] $Compiler) {
    Invoke-Step "$Name-version" $Compiler @('--version')
    if ([IO.File]::ReadAllText("$Out/$Name-version.out").Trim() -cne $version) {
        throw "$Name compiler version differs from $version."
    }
    $project = "$Out/$Name"
    Invoke-Step $Name $Compiler @($inputDll, '--platform',$platform,'--target','x64','--jobs',"$Jobs",
        '--cpp-unit-kib','4096','--closure','-o',$project)
    $info = Get-Content -LiteralPath "$project/windaot.json" -Raw | ConvertFrom-Json
    if ($info.version -cne $version -or $info.platform -cne $platform -or $info.target -cne 'x64' -or
        $info.framework -notmatch '^11[.]' -or $info.standard -cne 'c++11' -or $info.interpreter -ne $false -or
        $info.translationUnits -lt 1 -or $info.translationUnits -ne @(Get-ChildItem -LiteralPath "$project/generated" -File -Filter 'generated*.cpp').Count -or
        (Test-Path -LiteralPath "$project/Build.ps1" -PathType Leaf) -ne $IsWindows -or
        ($IsLinux -and $info.win32Resources -ne 0) -or
        $info.app -cne 'windaot' -or !$info.ilDiet -or $info.assemblies[0].Sha256 -ne $inputHash -or
        !(Test-Path -LiteralPath "$project/generated/generated.cpp" -PathType Leaf)) { throw "Invalid $Name project." }
    foreach ($assembly in $info.assemblies) {
        if ($assembly.Sha256 -ne (Get-Digest "$Managed/$($assembly.Name).dll")) { throw "Changed compiler input $($assembly.Name)" }
    }
    $closure = "$project/generated/closure"
    $summary = Get-Content -LiteralPath "$closure/summary.json" -Raw | ConvertFrom-Json
    if ($summary.stage -cne 'emit' -or $summary.schema -ne 1 -or $summary.bodies -lt 1 -or
        !(Get-Item -LiteralPath "$closure/tokens.tsv").Length) { throw "Invalid $Name closure." }
    $modules = Import-Csv -LiteralPath "$closure/modules.tsv" -Delimiter ([char]9)
    $core = @($modules | Where-Object assembly -ceq 'System.Private.CoreLib')
    if ($core.Count -ne 1 -or $core[0].sha256 -ne $coreHash) { throw "Wrong target framework in $Name." }
}

function Install-Compiler([string] $Bin, [string] $Destination) {
    # Only CMake's bin contributes the launcher and runfile licenses.
    $built = Get-Digest "$Bin/$exe"
    if ($built -eq $seedHash) { throw 'The compiler is byte-identical to the NativeAOT seed.' }
    Copy-Item -LiteralPath $Bin -Destination $Destination -Recurse
    foreach ($name in $payload.Keys) {
        if ($name -match '(^|/)windaot$|\.exe$') { throw "Unexpected seed executable $name" }
        $target = "$Destination/$name"
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy("$Seed/$name", $target)
        if ((Get-Digest $target) -ne $payload[$name]) { throw "Staged payload mismatch at $name" }
    }
    if ((Get-Digest "$Destination/$exe") -cne $built) { throw 'Staged compiler differs from CMake output.' }
    Assert-BootstrapLauncher "$Destination/$exe"
}

$Seed = (Resolve-Path -LiteralPath $Seed).ProviderPath
$Managed = (Resolve-Path -LiteralPath $Managed).ProviderPath
$Out = Get-BootstrapOutput $Out @($Seed, $Managed)
if (Test-Path -LiteralPath "$Seed/windaot.dll") {
    throw 'Expected a standalone NativeAOT seed. This directory contains a managed apphost.'
}
Assert-BootstrapCoreLib "$Seed/framework/System.Private.CoreLib.dll"
$exe = if ($IsWindows) { 'windaot.exe' } else { 'windaot' }
Assert-BootstrapLauncher "$Seed/$exe"
$seedHash = Get-Digest "$Seed/$exe"
$inputDll = Join-Path $Managed 'windaot.dll'
$inputHash = Get-Digest $inputDll
$version = Get-BootstrapVersion $inputDll

$templates = Get-Tree "$Seed/templates"
Compare-Files 'Templates' $templates (Get-Tree "$Managed/templates")
$payload = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
$shared = @('Dn2Cpp.Runtime.dll','DnBrotli.dll','DnHttp.dll','DnZlib.dll','DnZstd.dll',
            'windaot-runtime.zip','Mono.Cecil.LICENSE.txt','DnZlib.NOTICES.txt','DnZstd.NOTICES.txt','WindAOT.targets')
# The managed transpiler is a compiler input. The runtime and codec DLLs are target IL.
foreach ($file in Get-ChildItem -LiteralPath $Seed,$Managed -File -Filter 'Dn*.dll') {
    if ($file.Name -cne 'Dn2Cpp.Transpiler.dll' -and $file.Name -cnotin $shared) { $shared += $file.Name }
}
foreach ($name in $shared) {
    $hash = Get-Digest "$Seed/$name"
    if ($hash -ne (Get-Digest "$Managed/$name")) { throw "Mismatched publish payload at $name" }
    $payload.Add($name, $hash)
}
$framework = Get-Tree "$Seed/framework"
foreach ($name in 'System.Private.CoreLib.dll','LICENSE.TXT','THIRD-PARTY-NOTICES.TXT') {
    if (!$framework.ContainsKey($name)) { throw "Missing framework/$name" }
}
$coreHash = $framework['System.Private.CoreLib.dll']
foreach ($name in $templates.Keys) { $payload.Add("templates/$name", $templates[$name]) }
foreach ($name in $framework.Keys) { $payload.Add("framework/$name", $framework[$name]) }

$cmake = (Get-Command -Name cmake -CommandType Application)[0].Source
$ninja = (Get-Command -Name ninja -CommandType Application)[0].Source.Replace('\', '/')
$build = "$Out/build"
$configure = @('-S',"$Out/first",'-B',$build,'-G','Ninja',"-DCMAKE_MAKE_PROGRAM:FILEPATH=$ninja",'-DCMAKE_BUILD_TYPE=Release')
if ($ToolchainFile) {
    if (!(Test-Path -LiteralPath $ToolchainFile -PathType Leaf)) { throw "Expected a CMake toolchain file at $ToolchainFile" }
    $toolchain = (Get-Item -LiteralPath $ToolchainFile).FullName.Replace('\', '/')
    $configure += "-DCMAKE_TOOLCHAIN_FILE:FILEPATH=$toolchain"
}
if ($Sysroot) {
    if (!$IsLinux -or !(Test-Path -LiteralPath $Sysroot -PathType Container)) { throw 'Use a Linux sysroot directory.' }
    $configure += "-DCMAKE_SYSROOT:PATH=$((Resolve-Path -LiteralPath $Sysroot).ProviderPath)"
}
if ($IsLinux) { $configure += '-DDN2CPP_PORTABLE_WIDE=ON' }
if ($RuntimeExport) {
    if (!(Test-Path -LiteralPath $RuntimeExport -PathType Leaf)) { throw "Expected a CMake export file at $RuntimeExport" }
    $runtime = (Resolve-Path -LiteralPath $RuntimeExport).ProviderPath.Replace('\', '/')
    $configure += "-DDN2CPP_RUNTIME_EXPORT=$runtime"
}
$null = [IO.Directory]::CreateDirectory($Out)
Export-Compiler 'first' "$Seed/$exe"
if ($IsLinux) {
    $frameworkVersion = (Get-Content -LiteralPath "$Out/first/windaot.json" -Raw | ConvertFrom-Json).framework
    $pal = Resolve-BootstrapOpenSslPal $OpenSslPal $frameworkVersion
    $palHash = Get-Digest $pal
    $configure += "-DDN2CPP_OPENSSL_PAL:FILEPATH=$pal"
    # A cross toolchain cannot infer the target PAL from the host NuGet
    # cache. Use the same target pack for additional direct System.Native
    # calls, and keep OpenSSL-only bootstraps independent of that archive.
    $systemPal = $null
    $imports = "$Out/first/generated/linux-pal-imports.txt"
    if ((Test-Path -LiteralPath $imports -PathType Leaf) -and
        (Select-String -LiteralPath $imports -CaseSensitive -Quiet -Pattern '^SystemNative_')) {
        $palDir = [IO.Path]::GetDirectoryName($pal)
        $systemPal = Join-Path $palDir 'libSystem.Native.a'
        if (!(Test-Path -LiteralPath $systemPal -PathType Leaf)) {
            throw "The generated compiler imports System.Native. Supply -OpenSslPal from a matching NativeAOT pack containing $systemPal."
        }
        $systemPalHash = Get-Digest $systemPal
        $configure += "-DDN2CPP_NATIVEAOT_PAL_DIR:PATH=$palDir"
    }
}
# Keep the toolchain's CMAKE_CXX_FLAGS_INIT and any caller flags intact.
$originalFlags = $env:CXXFLAGS
try {
    if ($IsLinux) { $env:CXXFLAGS = "$originalFlags -pedantic-errors".Trim() }
    Invoke-Step 'configure' $cmake $configure
} finally {
    if ($IsLinux) { $env:CXXFLAGS = $originalFlags }
}
Invoke-Step 'build' $cmake @('--build',$build,'--target','app','--parallel',"$Jobs")
Install-Compiler "$build/bin" "$Out/native"
Export-Compiler 'second' "$Out/native/$exe"

# Compare actual files first so a changed manifest cannot obscure a source difference.
$firstFiles = Read-Project "$Out/first"
$secondFiles = Read-Project "$Out/second"
Compare-Files 'Bootstrap project' $firstFiles $secondFiles
$manifest = Get-Digest "$Out/first/SHA256SUMS"
if ($manifest -cne (Get-Digest "$Out/second/SHA256SUMS")) { throw 'SHA256SUMS differs between exports.' }
if ((Get-Digest $inputDll) -cne $inputHash -or (Get-Digest "$Seed/$exe") -cne $seedHash -or
    (Get-Digest "$Seed/framework/System.Private.CoreLib.dll") -cne $coreHash) {
    throw 'A compiler input changed during bootstrap.'
}
$result = [ordered]@{
    platform = $platform; target = 'x64'; standard = 'c++11'
    version = $version; inputSha256 = $inputHash; coreLibSha256 = $coreHash; seedSha256 = $seedHash
    compilerSha256 = Get-Digest "$Out/native/$exe"; files = $firstFiles.Count; manifestSha256 = $manifest
}
if ($IsLinux) {
    if ((Get-Digest $pal) -cne $palHash) { throw 'Linux OpenSSL PAL changed during bootstrap.' }
    $result.openSslPalSha256 = $palHash
    if ($systemPal) {
        if ((Get-Digest $systemPal) -cne $systemPalHash) { throw 'Linux System.Native PAL changed during bootstrap.' }
        $result.systemPalSha256 = $systemPalHash
    }
}
$result | ConvertTo-Json | Set-Content -LiteralPath "$Out/bootstrap.json" -Encoding utf8NoBOM
Write-Output "PASS $($firstFiles.Count) matching files, SHA256SUMS $manifest. Compiler at $Out/native/$exe"
