[CmdletBinding()]
param(
    [ValidateSet('x64','x86','arm64','arm32')][string] $Arch = 'x64',
    [ValidateRange(1,64)][int] $Jobs = 2,
    [ValidateSet('Release','Debug')][string] $Configuration = 'Release',
    [ValidateSet('strip','keep','separate')][string] $Symbols = 'strip',
    [string] $RuntimeExport,
    [string] $BuildDirectory,
    [ValidateSet('5.1','5.2','6.0','6.1','6.2','6.3','10.0')][string] $MinOS,
    [string] $NativeMainLibrary,
    [string] $CCompiler,
    [string] $CxxCompiler,
    [string] $Linker,
    [ValidateSet('MT','MD')][string] $RuntimeLibrary,
    [string] $UcrtLibraryDirectory,
    [string[]] $UnoptimizedSource,
    [ValidateSet('unity','upstream')][string] $GcBackend
)
$ErrorActionPreference = 'Stop'
$requestedSdk = $requestedTools = $null
$manifest = Join-Path $PSScriptRoot 'windaot.json'
if (Test-Path -LiteralPath $manifest -PathType Leaf) {
    $project = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    if ($project.PSObject.Properties['targetProfile'] -and $project.targetProfile.PSObject.Properties['windowsSdk']) {
        $requestedSdk = $project.targetProfile.windowsSdk
        $requestedTools = $project.targetProfile.windowsToolset
    }
    $target = $project.target
    if ($target -in 'x64','x86','arm64','arm32') {
        if ($PSBoundParameters.ContainsKey('Arch') -and $Arch -ne $target) {
            throw "This project targets $target. Use -Arch $target."
        }
        $Arch = $target
    }
    # Older projects have no targetProfile. Keep them usable under StrictMode.
    if ($project.PSObject.Properties['targetProfile'] -and $project.targetProfile.minOS) {
        $minimum = $project.targetProfile.minOS
        if ($MinOS -and $MinOS -ne $minimum) {
            throw "This project targets Windows $minimum. Use -MinOS $minimum."
        }
        $MinOS = $minimum
    }
}
$Arch = $Arch.ToLowerInvariant()
if (($Arch -eq 'x64' -and $MinOS -eq '5.1') -or
    ($Arch -eq 'arm64' -and $MinOS -and $MinOS -ne '10.0') -or
    ($Arch -eq 'arm32' -and $MinOS -and $MinOS -notin '6.2','6.3','10.0')) {
    throw "Windows $MinOS does not support $Arch."
}
if (!$BuildDirectory) { $BuildDirectory = Join-Path $PSScriptRoot "build-$Arch" }
$BuildDirectory = [IO.Path]::GetFullPath($BuildDirectory)
if ($RuntimeExport) { $RuntimeExport = (Resolve-Path -LiteralPath $RuntimeExport).ProviderPath }
# MSVC, vcvars and the SDK call 32-bit ARM "arm", WindAOT calls it "arm32".
$vcArch = if ($Arch -eq 'arm32') { 'arm' } else { $Arch }
$customCompiler = $CCompiler -or $CxxCompiler -or $env:CC -or $env:CXX
$shellArch = if ($env:VSCMD_ARG_TGT_ARCH -eq 'amd64') { 'x64' } else { $env:VSCMD_ARG_TGT_ARCH }
if ($shellArch -ne $vcArch -or
    (!$customCompiler -and !(Get-Command cl.exe -ErrorAction SilentlyContinue))) {
    $finder = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $components = @('Microsoft.VisualStudio.Component.VC.Tools.x86.x64')
    if ($Arch -eq 'arm64') { $components += 'Microsoft.VisualStudio.Component.VC.Tools.ARM64' }
    if ($Arch -eq 'arm32') { $components += 'Microsoft.VisualStudio.Component.VC.Tools.ARM' }
    if (!(Get-Command cmake.exe -ErrorAction SilentlyContinue) -or !(Get-Command ninja.exe -ErrorAction SilentlyContinue)) {
        $components += 'Microsoft.VisualStudio.Component.VC.CMake.Project'
    }
    $versionFilter = @()
    if ($Arch -eq 'arm32') { $versionFilter = @('-version','[17.0,18.0)') }
    $vs = & $finder -latest -products '*' @versionFilter -requires @components -property installationPath
    if (!$vs -and $Arch -eq 'arm32') {
        throw 'Use a v143 x64-to-ARM developer shell with an ARM32 Windows SDK such as 10.0.22621.0, or install the VS 2022 C++ ARM tools.'
    }
    if (!$vs) { throw "Install the Visual Studio C++ build tools for $Arch and CMake tools for Windows." }
    # vcvars may exceed cmd's environment limit. Keep tools supplied by
    # the caller reachable after the developer shell has initialized.
    $originalPath = $env:PATH
    $shortenPath = $originalPath.Length -gt 7000
    if ($shortenPath) { $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot;$PSHOME" }
    $target = if ($Arch -eq 'x64') { 'amd64' } else { $vcArch }
    try {
        & "$vs\Common7\Tools\Launch-VsDevShell.ps1" -Arch $target -HostArch amd64 -SkipAutomaticLocation
    } finally {
        if ($shortenPath) { $env:PATH += ";$originalPath" }
    }
}
# The v145 static STL imports GetSystemTimePreciseAsFileTime (Windows 8).
# Prefer the v143 downlevel implementation for a Windows 7 desktop export.
# Keep an explicit toolset and older developer shells authoritative.
$legacy = $MinOS -in '5.1','5.2','6.0' -and $Arch -in 'x86','x64'
$preferV141 = !$requestedTools -and !$customCompiler -and $legacy -and
    $env:VCToolsVersion -match '^14\.[2-9]'
$preferV143 = !$requestedTools -and !$customCompiler -and $MinOS -eq '6.1' -and $Arch -in 'x86','x64' -and
    $env:VCToolsVersion -match '^14\.5'
if ($preferV141 -or $requestedTools -eq 'v141_xp') { $requestedTools = 'v141' }
if ($preferV143) { $requestedTools = 'v143' }
if ($requestedTools) {
    $versionPattern = switch ($requestedTools) {
        'v145' { '^14\.5' }
        'v143' { '^14\.[34]' }
        'v142' { '^14\.2' }
        'v141' { '^14\.1' }
        'v140' { '^14\.0' }
        default { throw "Unknown toolset $requestedTools." }
    }
    if ($env:VCToolsVersion -notmatch $versionPattern) {
        $finder = "$env:ProgramFiles\Microsoft Visual Studio\Installer\vswhere.exe"
        if (!(Test-Path -LiteralPath $finder)) {
            $finder = [IO.Path]::Combine([Environment]::GetFolderPath('ProgramFilesX86'), 'Microsoft Visual Studio\Installer\vswhere.exe')
        }
        $preferredRoot = $null
        $candidates = @(
            if ($requestedTools -in 'v141','v143') {
                $variable = 'WINDAOT_' + $requestedTools.ToUpperInvariant() + '_ROOT'
                $root = [Environment]::GetEnvironmentVariable($variable)
                if (!$root) { $root = [Environment]::GetEnvironmentVariable($variable, 'User') }
                if ($root) {
                    $preferredRoot = Get-Item -LiteralPath $root -ErrorAction SilentlyContinue
                    $preferredRoot
                }
            }
            if (Test-Path -LiteralPath $finder) {
                & $finder -all -products '*' -property installationPath |
                    ForEach-Object { Get-ChildItem "$_\VC\Tools\MSVC\14.*" -Directory -ErrorAction SilentlyContinue }
            }
        )
        $chosen = $candidates |
            Where-Object { $_.Name -match $versionPattern -and
                (Test-Path -LiteralPath "$($_.FullName)\bin\Hostx64\$vcArch\cl.exe") -and
                (Test-Path -LiteralPath "$($_.FullName)\lib\$vcArch\libcpmt.lib") } |
            Sort-Object { $null -ne $preferredRoot -and $_.FullName -eq $preferredRoot.FullName }, { [version]$_.Name } -Descending |
            Select-Object -First 1
        if ($chosen) {
            $vc = $chosen.FullName
            $env:VCToolsVersion = $chosen.Name
            $env:VCToolsInstallDir = "$vc\"
            $env:PATH = "$vc\bin\Hostx64\$vcArch;$vc\bin\Hostx64\x64;$env:PATH"
            $env:INCLUDE = "$vc\include;$env:INCLUDE"
            $env:LIB = "$vc\lib\$vcArch;$env:LIB"
        } elseif ($preferV141) {
            Write-Warning 'For XP or Vista use v141 and a compatible UCRT. The selected toolchain must pass the PE check.'
        } elseif ($preferV143) {
            Write-Warning 'MSVC v145 may import Windows 8 APIs. Install the v143 x86/x64 tools if the Windows 7 PE check fails.'
        } else {
            throw "Use a matching $requestedTools developer shell for $vcArch."
        }
    }
}
$needSdk = !(Get-Command rc.exe -ErrorAction SilentlyContinue) -or
    ($requestedSdk -and "$env:WindowsSDKVersion".TrimEnd('\','/') -ne $requestedSdk)
if ($Arch -eq 'arm32') {
    # A newer installed kit may provide rc.exe and headers but omit ARM libs.
    foreach ($lib in 'libucrt.lib','kernel32.lib') {
        if (!($env:LIB -split ';' | Where-Object { $_ -and (Test-Path -LiteralPath "$_\$lib" -PathType Leaf) })) {
            $needSdk = $true
        }
    }
}
if ($needSdk) {
    $sdk = $null
    foreach ($kits in @($env:WindowsSdkDir, "${env:ProgramFiles(x86)}\Windows Kits\10")) {
        if (!$kits) { continue }
        $sdk = Get-ChildItem -LiteralPath "$kits\bin" -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
            Where-Object {
                (!$requestedSdk -or $_.Name -eq $requestedSdk) -and
                (Test-Path -LiteralPath "$($_.FullName)\x64\rc.exe") -and
                (Test-Path -LiteralPath "$kits\Lib\$($_.Name)\ucrt\$vcArch\libucrt.lib") -and
                (Test-Path -LiteralPath "$kits\Lib\$($_.Name)\um\$vcArch\kernel32.lib")
            } |
            Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
        if ($sdk) { break }
    }
    if (!$sdk) { throw "Install a Windows SDK $requestedSdk with $vcArch libraries." }
    $env:WindowsSDKVersion = "$sdk\"
    $env:WindowsSdkDir = "$kits\"
    $env:PATH = "$kits\bin\$sdk\x64;$env:PATH"
    $sdkInclude = "$kits\Include\$sdk\ucrt;$kits\Include\$sdk\shared;$kits\Include\$sdk\um;$kits\Include\$sdk\winrt;$kits\Include\$sdk\cppwinrt"
    $sdkLib = "$kits\Lib\$sdk\ucrt\$vcArch;$kits\Lib\$sdk\um\$vcArch"
    $env:INCLUDE = "$sdkInclude;$env:INCLUDE"
    $env:LIB = "$sdkLib;$env:LIB"
}
if (!$UcrtLibraryDirectory -and $legacy -and $env:WINDAOT_LEGACY_UCRT_ROOT) {
    $UcrtLibraryDirectory = Join-Path $env:WINDAOT_LEGACY_UCRT_ROOT $vcArch
}
if ($UcrtLibraryDirectory) {
    $directory = (Resolve-Path -LiteralPath $UcrtLibraryDirectory -ErrorAction Stop).ProviderPath
    $lib = if ($RuntimeLibrary -eq 'MD') { 'ucrt' } else { 'libucrt' }
    if ($Configuration -eq 'Debug') { $lib += 'd' }
    if (!(Test-Path -LiteralPath "$directory\$lib.lib" -PathType Leaf)) {
        throw "Missing $lib.lib for $vcArch in $directory."
    }
    $env:LIB = "$directory;$env:LIB"
}
$requiredTools = @('cmake.exe','ninja.exe')
if (!$customCompiler) { $requiredTools += 'cl.exe' }
foreach ($tool in $requiredTools) {
    if (!(Get-Command $tool -ErrorAction SilentlyContinue)) { throw "Missing $tool in the developer shell." }
}
$extra = @()
if ($GcBackend) { $extra += "-DDN2CPP_GC_BACKEND:STRING=$($GcBackend.ToLowerInvariant())" }
if ($PSBoundParameters.ContainsKey('UnoptimizedSource')) {
    $extra += "-DWINDAOT_MSVC_UNOPTIMIZED_SOURCES:STRING=$($UnoptimizedSource -join ';')"
}
foreach ($item in @(
    @{ Key = 'CMAKE_C_COMPILER'; Value = $CCompiler },
    @{ Key = 'CMAKE_CXX_COMPILER'; Value = $CxxCompiler },
    @{ Key = 'CMAKE_LINKER'; Value = $Linker }
)) {
    if (!$item.Value) { continue }
    $program = (Get-Command $item.Value -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $extra += "-D$($item.Key):FILEPATH=$program"
}
if ($RuntimeLibrary) {
    $runtime = 'MultiThreaded$<$<CONFIG:Debug>:Debug>'
    if ($RuntimeLibrary -eq 'MD') { $runtime += 'DLL' }
    $extra += "-DCMAKE_MSVC_RUNTIME_LIBRARY:STRING=$runtime"
}
if ($NativeMainLibrary) {
    $library = (Resolve-Path -LiteralPath $NativeMainLibrary -ErrorAction Stop).ProviderPath
    $extra += "-DWINDAOT_NATIVE_MAIN_LIBRARY:FILEPATH=$library"
}
& cmake.exe -S $PSScriptRoot -B $BuildDirectory -G Ninja "-DCMAKE_BUILD_TYPE=$Configuration" "-DWINDAOT_SYMBOLS=$Symbols" "-DWINDAOT_BUILD_ARCH=$Arch" "-DWINDAOT_MIN_OS=$MinOS" "-DDN2CPP_RUNTIME_EXPORT=$RuntimeExport" @extra
if ($LASTEXITCODE -ne 0) { throw 'CMake configuration failed.' }
$graph = Join-Path $BuildDirectory 'build.ninja'
if (!(Test-Path -LiteralPath $graph -PathType Leaf)) { throw "CMake did not generate $graph." }
$rules = Join-Path $BuildDirectory 'CMakeFiles/rules.ninja'
if (!(Test-Path -LiteralPath $rules -PathType Leaf) -and
    (Select-String -LiteralPath $graph -Pattern '^\s*include\s+CMakeFiles[\\/]rules\.ninja\s*$' -Quiet)) {
    throw "CMake omitted $rules. Check the MSVC /showIncludes output encoding."
}
& cmake.exe --build $BuildDirectory --target app --parallel $Jobs
if ($LASTEXITCODE -ne 0) { throw 'Native compilation or linking failed.' }
Write-Host "Output $BuildDirectory\bin"
