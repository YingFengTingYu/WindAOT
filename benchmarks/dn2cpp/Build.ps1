#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('Micro','Race','Both')] [string]$Suite = 'Micro',
    [string]$FrozenRoot = "$PSScriptRoot/../artifacts/x64/il",
    [string]$OutputRoot = "$PSScriptRoot/../../artifacts/dn2cpp",
    [ValidateRange(1,64)] [int]$Jobs = 2
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsWindows) { throw 'Use Windows x64 with the Visual Studio C++ desktop workload.' }
$env:DOTNET_PROCESSOR_COUNT = $Jobs
$suites = if ($Suite -eq 'Both') { 'Micro','Race' } else { $Suite }
$inputs = @{}
foreach ($item in $suites) {
    $file = if ($item -eq 'Micro') { 'Micro.dll' } else { 'Flipside.Checks.dll' }
    $inputs[$item] = Get-Item -LiteralPath "$FrozenRoot/$item/$file"
}
$root = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)).FullName
$revision = '564fa476f8d61ed9456810187c5aa089b540f98d'
$src = "$root/dn2cpp-$revision"
$zip = "$src.zip"
if (!(Test-Path -LiteralPath $zip)) {
    Invoke-WebRequest "https://codeload.github.com/takuma-komatsu/dn2cpp/zip/$revision" -OutFile $zip -ProgressAction SilentlyContinue
}
if ((Get-FileHash -LiteralPath $zip).Hash -ne 'A9BD37A0E9245E4DDEFD14E87D007668149AFE5D21B22424C83BE5A5B2BED7D2') {
    throw "Unexpected dn2cpp archive SHA256 in $zip"
}
if (!(Test-Path -LiteralPath $src)) { [IO.Compression.ZipFile]::ExtractToDirectory($zip, $root) }
# Keep WindAOT's Directory.Build.props out of the upstream SDK projects.
if (!(Test-Path -LiteralPath "$root/Directory.Build.props")) {
    Set-Content -LiteralPath "$root/Directory.Build.props" -Value '<Project />'
}

$dotnet = (Get-Command dotnet.exe).Source
if ($env:VSCMD_ARG_TGT_ARCH -ne 'x64') {
    # VsDevCmd runs through cmd.exe, which drops PATH above 8191 characters.
    if ($env:PATH.Length -gt 7000) { $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot;$(Split-Path $dotnet)" }
    $where = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $vs = & $where -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    & "$vs\Common7\Tools\Launch-VsDevShell.ps1" -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
}
# On some machines VsDevCmd finds MSVC but omits the Windows SDK.
if (!(Get-Command rc.exe -ErrorAction SilentlyContinue)) {
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10"
    $sdk = Get-ChildItem "$kits\bin" -Directory -Filter '10.*' |
        Where-Object { Test-Path "$($_.FullName)\x64\rc.exe" } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
    if (!$sdk) { throw 'Missing Windows SDK.' }
    $env:PATH = "$kits\bin\$sdk\x64;$env:PATH"
    $env:INCLUDE += ";$kits\Include\$sdk\ucrt;$kits\Include\$sdk\shared;$kits\Include\$sdk\um;$kits\Include\$sdk\winrt;$kits\Include\$sdk\cppwinrt"
    $env:LIB += ";$kits\Lib\$sdk\ucrt\x64;$kits\Lib\$sdk\um\x64"
}

$env:PATH = "$(Split-Path $dotnet);$env:PATH"
& $dotnet build "$src/src/Dn2Cpp.Cli" -c Release "-m:$Jobs" -p:UseSharedCompilation=false
$cli = "$src/src/Dn2Cpp.Cli/bin/Release/net11.0/dn2cpp.dll"
$runtime = "$root/runtime-x64"
cmake -S "$src/runtime" -B $runtime -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build $runtime --parallel $Jobs
$entry = [ordered]@{
    name = 'dn2cpp'
    metadata = [ordered]@{
        revision = $revision
        cliSha256 = (Get-FileHash -LiteralPath $cli).Hash
        sdk = (& $dotnet --version)
        framework = @(& $dotnet --list-runtimes | Where-Object { $_ -like 'Microsoft.NETCore.App 11.*' })
        msvcToolset = (Get-Command cl.exe).FileVersionInfo.ProductVersion
        cmake = (cmake --version)[0]
        ninja = (ninja --version)
        gc = 'Unity BDWGC, console default'
    }
}
foreach ($item in $suites) {
    $key = $item.ToLowerInvariant()
    $dll = $inputs[$item]
    $generated = "$root/generated/$key"
    $build = "$root/build/$key"
    $refs = @()
    if ($key -eq 'race') {
        # Pass the full assembly reference closure of the headless replay.
        # Unrelated Windows client DLLs also present in the snapshot import unsupported HID calls.
        $refs += '--no-ildiet'
        foreach ($name in 'Flipside.Game','WindEngine','Markdig','NLayer','StbImageSharp','StbTrueTypeSharp','ZstdSharp') {
            $refs += '-r', (Join-Path $dll.DirectoryName "$name.dll")
        }
    }
    & $dotnet $cli $dll.FullName --auto-ref --jobs $Jobs @refs -o $generated
    cmake -S "$src/runtime" -B $build -G Ninja -DCMAKE_BUILD_TYPE=Release `
        "-DDN2CPP_RUNTIME_EXPORT=$runtime/dn2cpp-targets.cmake" "-DDN2CPP_APP_DIR=$generated" "-DDN2CPP_APP_NAME=dn2cpp-$key"
    cmake --build $build --parallel $Jobs
    if ($key -eq 'race') {
        Copy-Item -LiteralPath "$($dll.DirectoryName)/wind-assets" -Destination $build -Recurse -Force
    }
    $exe = (Resolve-Path -LiteralPath "$build/dn2cpp-$key.exe").Path
    $entry[$key] = [ordered]@{
        exe = $exe
        cwd = (Split-Path $exe)
        args = @()
        ildiet = ($key -eq 'micro')
        exeSha256 = (Get-FileHash -LiteralPath $exe).Hash
        inputSha256 = (Get-FileHash -LiteralPath $dll.FullName).Hash
    }
}
$manifest = "$root/manifest.json"
[ordered]@{ schema = 1; architecture = 'x64'; configuration = 'Release'; runtimes = @($entry) } |
    ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
Write-Host "Manifest $manifest"
