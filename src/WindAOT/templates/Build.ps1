[CmdletBinding()]
param(
    [ValidateSet('x64','x86','arm64')][string] $Arch = 'x64',
    [ValidateRange(1,64)][int] $Jobs = 2,
    [ValidateSet('Release','Debug')][string] $Configuration = 'Release',
    [ValidateSet('strip','keep','separate')][string] $Symbols = 'strip',
    [string] $RuntimeExport,
    [string] $BuildDirectory,
    [ValidateSet('5.1','5.2','6.0','6.1','6.2','6.3','10.0')][string] $MinOS
)
$ErrorActionPreference = 'Stop'
$manifest = Join-Path $PSScriptRoot 'windaot.json'
if (Test-Path -LiteralPath $manifest -PathType Leaf) {
    $project = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    $target = $project.target
    if ($target -in 'x64','x86','arm64') {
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
if (($Arch -eq 'x64' -and $MinOS -eq '5.1') -or ($Arch -eq 'arm64' -and $MinOS -and $MinOS -ne '10.0')) {
    throw "Windows $MinOS does not support $Arch."
}
if (!$BuildDirectory) { $BuildDirectory = Join-Path $PSScriptRoot "build-$Arch" }
$BuildDirectory = [IO.Path]::GetFullPath($BuildDirectory)
if ($RuntimeExport) { $RuntimeExport = (Resolve-Path -LiteralPath $RuntimeExport).ProviderPath }
if ($env:VSCMD_ARG_TGT_ARCH -ne $Arch -or !(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $finder = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $components = @('Microsoft.VisualStudio.Component.VC.Tools.x86.x64')
    if ($Arch -eq 'arm64') { $components += 'Microsoft.VisualStudio.Component.VC.Tools.ARM64' }
    if (!(Get-Command cmake.exe -ErrorAction SilentlyContinue) -or !(Get-Command ninja.exe -ErrorAction SilentlyContinue)) {
        $components += 'Microsoft.VisualStudio.Component.VC.CMake.Project'
    }
    $vs = & $finder -latest -products '*' -requires @components -property installationPath
    if (!$vs) { throw "Install the Visual Studio C++ build tools for $Arch and CMake tools for Windows." }
    if ($env:PATH.Length -gt 7000) { $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot;$PSHOME" }
    $target = if ($Arch -eq 'x64') { 'amd64' } else { $Arch }
    & "$vs\Common7\Tools\Launch-VsDevShell.ps1" -Arch $target -HostArch amd64 -SkipAutomaticLocation
}
if (!(Get-Command rc.exe -ErrorAction SilentlyContinue)) {
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10"
    $sdk = Get-ChildItem "$kits\bin" -Directory -Filter '10.*' |
        Where-Object {
            (Test-Path -LiteralPath "$($_.FullName)\x64\rc.exe") -and
            (Test-Path -LiteralPath "$kits\Lib\$($_.Name)\ucrt\$Arch\libucrt.lib") -and
            (Test-Path -LiteralPath "$kits\Lib\$($_.Name)\um\$Arch\kernel32.lib")
        } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
    if (!$sdk) { throw 'Install the Windows SDK.' }
    $env:PATH = "$kits\bin\$sdk\x64;$env:PATH"
    $env:INCLUDE += ";$kits\Include\$sdk\ucrt;$kits\Include\$sdk\shared;$kits\Include\$sdk\um;$kits\Include\$sdk\winrt;$kits\Include\$sdk\cppwinrt"
    $env:LIB += ";$kits\Lib\$sdk\ucrt\$Arch;$kits\Lib\$sdk\um\$Arch"
}
foreach ($tool in 'cmake.exe','ninja.exe','cl.exe') {
    if (!(Get-Command $tool -ErrorAction SilentlyContinue)) { throw "Missing $tool in the developer shell." }
}
& cmake.exe -S $PSScriptRoot -B $BuildDirectory -G Ninja "-DCMAKE_BUILD_TYPE=$Configuration" "-DWINDAOT_SYMBOLS=$Symbols" "-DWINDAOT_BUILD_ARCH=$Arch" "-DWINDAOT_MIN_OS=$MinOS" "-DDN2CPP_RUNTIME_EXPORT=$RuntimeExport"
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
