#requires -Version 7.2
# Check the argv produced by MSBuild's Exec task, without an Android workload
# or a C++ compiler. The test DLL records arguments only.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Out)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Use a new verification directory.' }
$app = (New-Item -ItemType Directory -Path "$Out/managed app").FullName
$sdk = (New-Item -ItemType Directory -Path "$Out/tool dir").FullName
$project = "$app/Probe.csproj"
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <UseAppHost>false</UseAppHost>
  </PropertyGroup>
  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup>
  <ItemGroup>
    <WindAOTAndroidPermission Include="$(FirstPermission)" Condition="'$(FirstPermission)' != ''" />
    <WindAOTAndroidPermission Include="$(SecondPermission)" Condition="'$(SecondPermission)' != ''" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath $project -Encoding utf8NoBOM
'System.IO.File.WriteAllLines(System.IO.Path.Combine(System.AppContext.BaseDirectory, "argv.txt"), args);' |
    Set-Content -LiteralPath "$app/Program.cs" -Encoding utf8NoBOM
$common = @('msbuild', $project, '-nologo', '-m:1', '-nr:false', '-p:UseSharedCompilation=false', '-p:NuGetAudit=false')
& dotnet @common -restore -t:Build -p:AssemblyName=windaot "-p:OutputPath=$sdk/" -p:AppendTargetFrameworkToOutputPath=false *> "$Out/recorder.log"
if ($LASTEXITCODE) { throw "Could not build argument recorder. See $Out/recorder.log" }
Copy-Item -LiteralPath "$PSScriptRoot/../../src/WindAOT/WindAOT.targets" -Destination $sdk
$common += "-p:CustomAfterMicrosoftCommonTargets=$sdk/WindAOT.targets"
$argv = "$sdk/argv.txt"
& dotnet @common -t:Build "-p:WindAOTOutput=$Out/unused" *> "$Out/build.log"
if ($LASTEXITCODE -or (Test-Path -LiteralPath $argv)) { throw 'Ordinary Build must remain opt-in.' }

function Test-Arguments([string] $Name, [string[]] $Options, [string[]] $Expected, [string] $Diagnostic) {
    & dotnet @common -t:WindAOT @Options *> "$Out/$Name.log"
    if (!$Expected) {
        if (!$LASTEXITCODE -or (Test-Path -LiteralPath $argv)) { throw "Expected MSBuild rejection for $Name." }
        if ($Diagnostic -and !(Select-String -LiteralPath "$Out/$Name.log" -SimpleMatch $Diagnostic -Quiet)) {
            throw "Expected the diagnostic '$Diagnostic' in $Out/$Name.log."
        }
        return
    }
    if ($LASTEXITCODE) { throw "Invocation failed. See $Out/$Name.log" }
    $actual = Get-Content -LiteralPath $argv
    if ([IO.Path]::GetFileName($actual[0]) -cne 'Probe.dll' -or
        ($actual[1..($actual.Length-1)] -join '|') -cne ($Expected -join '|')) {
        throw "Unexpected arguments for $Name at $argv"
    }
    Move-Item -LiteralPath $argv -Destination "$Out/$Name.args"
}
$path = "$Out/测试 & export"
$output = "-p:WindAOTOutput=$path"
$gradle = "-p:WindAOTAndroidProject=$path/"
Test-Arguments windows @($output, '-p:WindAOTPlatform=windows', '-p:WindAOTTarget=x86', '-p:WindAOTMinOS=6.1') @(
    '-o', $path, '--platform', 'windows', '--target', 'x86', '--min-os', '6.1')
Test-Arguments linux @($output, '-p:WindAOTPlatform=linux', '-p:WindAOTTarget=ppc64', '-p:WindAOTMinOS=2.17') @(
    '-o', $path, '--platform', 'linux', '--target', 'ppc64', '--min-os', '2.17')
Test-Arguments linuxCrypto @($output, '-p:WindAOTPlatform=linux', '-p:WindAOTTarget=arm64', '-p:WindAOTCryptoBackend=portable', '-p:WindAOTTlsProvider=MbedTLS') @(
    '-o', $path, '--platform', 'linux', '--crypto-backend', 'portable', '--tls-provider', 'MbedTLS', '--target', 'arm64')
Test-Arguments windowsTls @($output, '-p:WindAOTPlatform=windows', '-p:WindAOTTarget=x86', '-p:WindAOTTlsProvider=mbedtls', '-p:WindAOTPortableHttp=false') @(
    '-o', $path, '--platform', 'windows', '--tls-provider', 'mbedtls', '--target', 'x86')
Test-Arguments windowsChain @($output, "-p:WindAOTRuntimePack=$path", '-p:WindAOTPlatform=windows', '-p:WindAOTTarget=x64', '-p:WindAOTWindowsModel=uwp',
    '-p:WindAOTChainProvider=System', '-p:WindAOTTlsProvider=mbedtls') @(
    '-o', $path, '--platform', 'windows', '--tls-provider', 'mbedtls', '--chain-provider', 'System',
    '--target', 'x64', '--windows-model', 'uwp', '--runtime-pack', $path)
Test-Arguments phoneStream @($output, "-p:WindAOTRuntimePack=$path", '-p:WindAOTPlatform=windows', '-p:WindAOTWindowsModel=phone81',
    '-p:WindAOTWindowsSocketProvider=StreamSocket', '-p:WindAOTWindowsInternetClient=true') @(
    '-o', $path, '--platform', 'windows', '--windows-model', 'phone81',
    '--windows-socket-provider', 'StreamSocket', '--windows-internet-client', '--runtime-pack', $path)
Test-Arguments phoneWinsock @($output, "-p:WindAOTRuntimePack=$path", '-p:WindAOTPlatform=windows', '-p:WindAOTWindowsModel=phone80',
    '-p:WindAOTWindowsSocketProvider=winsock') @(
    '-o', $path, '--platform', 'windows', '--windows-model', 'phone80', '--windows-socket-provider', 'winsock', '--runtime-pack', $path)
Test-Arguments badSocket @($output, '-p:WindAOTWindowsSocketProvider=winsock --check') -Diagnostic 'WindAOTWindowsSocketProvider to winsock'
Test-Arguments windowsInternet @($output, "-p:WindAOTRuntimePack=$path", '-p:WindAOTPlatform=windows',
    '-p:WindAOTWindowsModel=phone80', '-p:WindAOTWindowsInternetClient=True') @(
    '-o', $path, '--platform', 'windows', '--windows-model', 'phone80', '--windows-internet-client', '--runtime-pack', $path)
Test-Arguments windowsOffline @($output, "-p:WindAOTRuntimePack=$path", '-p:WindAOTPlatform=windows',
    '-p:WindAOTWindowsModel=store', '-p:WindAOTWindowsInternetClient=false') @(
    '-o', $path, '--platform', 'windows', '--windows-model', 'store', '--runtime-pack', $path)
Test-Arguments badInternet @($output, '-p:WindAOTWindowsInternetClient=1') -Diagnostic 'WindAOTWindowsInternetClient to true or false'
Test-Arguments appleHttp @($output, '-p:WindAOTPlatform=macos', '-p:WindAOTPortableHttp=True') @(
    '-o', $path, '--platform', 'macos', '--portable-http')
Test-Arguments androidTls @($gradle, '-p:WindAOTTlsProvider=disabled', '-p:WindAOTPortableHttp=true') @(
    '--android-project', "$path/.", '--platform', 'android', '--tls-provider', 'disabled', '--portable-http')
Test-Arguments badHttp @($output, '-p:WindAOTPortableHttp=yes') -Diagnostic 'WindAOTPortableHttp to true or false'
Test-Arguments badTls @($output, '-p:WindAOTTlsProvider=portable') -Diagnostic 'WindAOTTlsProvider to system'
Test-Arguments badChain @($output, '-p:WindAOTChainProvider=system --check') -Diagnostic 'WindAOTChainProvider to system'
Test-Arguments badCrypto @($output, '-p:WindAOTCryptoBackend=auto --check') -Diagnostic 'WindAOTCryptoBackend to auto'
Test-Arguments single @($output, '-p:WindAOTPlatform=android', '-p:WindAOTAbi=x86', "-p:WindAOTRuntimePack=$path/") @(
    '-o', $path, '--platform', 'android', '--abi', 'x86', '--runtime-pack', "$path/.")
Test-Arguments defaults @($gradle) @('--android-project', "$path/.", '--platform', 'android')
# Escape the comma for -p. In a project file use a literal comma.
Test-Arguments subset @($gradle, '-p:WindAOTAbi=arm64-v8a%2Cx86_64', '-p:WindAOTMinOS=24', '-p:WindAOTCompileSdk=36',
    '-p:WindAOTTargetSdk=36', '-p:WindAOTApplicationId=org.example.app', '-p:WindAOTNdkVersion=27.3.13750724') @(
    '--android-project', "$path/.", '--platform', 'android', '--min-os', '24', '--abi', 'arm64-v8a,x86_64',
    '--compile-sdk', '36', '--target-sdk', '36', '--application-id', 'org.example.app', '--ndk-version', '27.3.13750724')
$r16 = '-p:WindAOTNdkVersion=16.1.4479499'
$private = "-p:WindAOTRuntimePack=$path/"
Test-Arguments legacy @($gradle, $r16, $private, '-p:WindAOTAbi=armeabi%2Cmips%2Cmips64%2Cx86', '-p:WindAOTMinOS=21') @(
    '--android-project', "$path/.", '--platform', 'android', '--min-os', '21', '--abi', 'armeabi,mips,mips64,x86',
    '--ndk-version', '16.1.4479499', '--runtime-pack', "$path/.")
Test-Arguments legacyRaw @($output, $r16, $private, '-p:WindAOTPlatform=android', '-p:WindAOTAbi=mips') @(
    '-o', $path, '--platform', 'android', '--abi', 'mips', '--ndk-version', '16.1.4479499', '--runtime-pack', "$path/.")
Test-Arguments legacyInvalid @($gradle, $r16, '-p:WindAOTAbi=mips%2Cmipseb') -Diagnostic 'for WindAOTAbi'
Test-Arguments conflict @($gradle, $output)
Test-Arguments misplaced @($output, '-p:WindAOTCompileSdk=36')
Test-Arguments invalid @($gradle, '-p:WindAOTMinOS=24 --check')
Test-Arguments delimiter @($gradle, '-p:WindAOTRuntimePack=files%3Bother')
$window = '-p:WindAOTAndroidWindow=true'
$permission = '-p:FirstPermission=android.permission.INTERNET'
$second = 'android.permission.ACCESS_NETWORK_STATE'
$longest = 'android.permission.' + ('A' * 235) + '9'
Test-Arguments disabled @($gradle, '-p:WindAOTAndroidWindow=false') @('--android-project', "$path/.", '--platform', 'android')
Test-Arguments window @($gradle, $window) @('--android-project', "$path/.", '--platform', 'android', '--android-window')
Test-Arguments permissions @($gradle, $window, '-p:WindAOTAbi=x86', $permission, "-p:SecondPermission=$second") @(
    '--android-project', "$path/.", '--platform', 'android', '--abi', 'x86', '--android-window',
    '--android-permission', 'android.permission.INTERNET', '--android-permission', $second)
Test-Arguments longest @($gradle, $window, "-p:FirstPermission=$longest") @(
    '--android-project', "$path/.", '--platform', 'android', '--android-window', '--android-permission', $longest)
Test-Arguments badWindow @($gradle, '-p:WindAOTAndroidWindow=yes') -Diagnostic 'WindAOTAndroidWindow to true or false'
Test-Arguments desktopWindow @($gradle, $window, '-p:WindAOTPlatform=windows') -Diagnostic 'WindAOTAndroidWindow requires'
Test-Arguments noProject @($output, $window, '-p:WindAOTPlatform=android') -Diagnostic 'WindAOTAndroidWindow requires'
Test-Arguments noWindow @($gradle, $permission) -Diagnostic 'WindAOTAndroidPermission items require'
Test-Arguments duplicate @($gradle, $window, $permission, '-p:SecondPermission=android.permission.INTERNET') -Diagnostic 'must be unique'
foreach ($case in @{
    lowercase = 'android.permission.Wifi'
    prefix = 'app.permission.INTERNET'
    empty = 'android.permission.'
    extra = 'android.permission.INTERNET --check'
    tooLong = $longest + 'A'
}.GetEnumerator()) {
    Test-Arguments $case.Key @($gradle, $window, $permission, "-p:SecondPermission=$($case.Value)") -Diagnostic 'Use android.permission.NAME'
}
Write-Output 'PASS desktop, Android, Gradle, window permissions, HTTP, TLS, crypto, path quoting and argument validation'
