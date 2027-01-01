# Run in an x64-to-ARM v143 developer shell. This never launches a target executable.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][string] $Out,
    [Parameter(Mandatory)][string] $SdkArm,
    [string] $ExternalRuntimePack,
    [switch] $AppContainer,
    [ValidateRange(1,64)][int] $Jobs = 2
)
$ErrorActionPreference = 'Stop'
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$SdkArm = (Resolve-Path -LiteralPath $SdkArm).ProviderPath
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Use a new output directory.' }
if ($env:VSCMD_ARG_TGT_ARCH -ne 'arm') { throw 'Use the x64-to-ARM v143 developer shell.' }
foreach ($toolName in 'dotnet.exe','cl.exe','dumpbin.exe','cmake.exe','ninja.exe','python.exe') {
    if (!(Get-Command $toolName -ErrorAction SilentlyContinue)) { throw "Missing $toolName" }
}
function Invoke-WindArmCheck {
    param([string] $Program, [string[]] $Options)
    & $Program @Options
    if ($LASTEXITCODE) { throw "$Program failed with code $LASTEXITCODE." }
}
$native = "$Out/native"
$project = "$Out/project"
$managed = "$Out/il/WindowsArm32.dll"
$export = @($Tool,$managed,'--platform','windows','--target','arm32')
if ($ExternalRuntimePack) {
    $export += @('--external-runtime-pack',(Resolve-Path -LiteralPath $ExternalRuntimePack).ProviderPath)
}
if ($AppContainer) {
    $store = Join-Path $env:VCToolsInstallDir 'lib/arm/store'
    if (!(Test-Path -LiteralPath "$store/vcruntime.lib")) { throw 'Missing v143 Store CRT.' }
    Invoke-WindArmCheck dotnet @('build',"$PSScriptRoot/WindowsArm32.csproj",'-c','Release',
        '-p:DefineConstants=WIND_ARM_APP','-o',"$Out/il")
    Invoke-WindArmCheck dotnet ($export + @('--min-os','10.0','--tls-provider','disabled',
        '--invariant-globalization','true','-o',$project))
    Invoke-WindArmCheck cmake @('-S',$project,'-B',$native,'-G','Ninja',
        '-DCMAKE_SYSTEM_NAME=WindowsStore','-DCMAKE_SYSTEM_VERSION=10.0',
        '-DCMAKE_BUILD_TYPE=Release','-DDN2CPP_USE_CURL=OFF')
    Invoke-WindArmCheck cmake @('--build',$native,'--target','app','--parallel',"$Jobs")
    Push-Location -LiteralPath "$native/bin"
    try {
        Invoke-WindArmCheck cl.exe @('/nologo','/EHsc','/LD','/O2','/MD','/D_WIN32_WINNT=0x0A00',
            '/DWINAPI_FAMILY=WINAPI_FAMILY_APP','/DWIND_ARM_APP',"$PSScriptRoot/abi.cpp",
            "/Fo$native/abi.obj",'/link','/MACHINE:ARM','/APPCONTAINER','/SUBSYSTEM:WINDOWS,10.0',
            "/LIBPATH:$store",'WindowsApp.lib','/OUT:WindArmProbe.dll',"/IMPLIB:$native/WindArmProbe.lib")
    } finally { Pop-Location }
    Invoke-WindArmCheck python @('-B',"$PSScriptRoot/check_pe.py",'--project',$project,'--build',$native,
        '--input',$managed,'--sdk-arm',$SdkArm,'--store-crt',$store,'--out',"$native/static.json")
    Invoke-WindArmCheck cmake @("-DIMAGE=$native/bin/WindowsArm32.dll","-DPROBE=$native/bin/WindArmProbe.dll",
        '-DAPP_CONTAINER=ON','-P',"$PSScriptRoot/Reject.cmake")
    Write-Output "AppContainer DLLs linked and inspected. Device execution and package certification pending."
    return
}
Invoke-WindArmCheck dotnet @('build',"$PSScriptRoot/WindowsArm32.csproj",'-c','Release','-o',"$Out/il")
Invoke-WindArmCheck dotnet ($export + @('-o',$project))
& "$project/Build.ps1" -Arch arm32 -Configuration Release -BuildDirectory $native -Jobs $Jobs
Push-Location -LiteralPath "$native/bin"
try {
    Invoke-WindArmCheck cl.exe @('/nologo','/EHsc','/LD','/O2','/MT','/D_WIN32_WINNT=0x0602',
        "$PSScriptRoot/abi.cpp","/Fo$native/abi.obj",'/link','/MACHINE:ARM',
        '/OUT:WindArmProbe.dll',"/IMPLIB:$native/WindArmProbe.lib")
} finally { Pop-Location }
$dll = "$native/bin/WindArmProbe.dll"
Invoke-WindArmCheck python @('-B',"$PSScriptRoot/check_pe.py",'--project',$project,'--build',$native,
    '--input',$managed,'--sdk-arm',$SdkArm,'--out',"$native/static.json")
Invoke-WindArmCheck cmake @("-DIMAGE=$native/bin/WindowsArm32.exe","-DPROBE=$dll",
    '-P',"$PSScriptRoot/Reject.cmake")
Invoke-WindArmCheck cmake @("-DOUT=$Out/delay","-DEXPORT=$native/dn2cpp-targets.cmake",
    "-DPROBE=$dll",'-P',"$PSScriptRoot/Delay.cmake")
Write-Output "ARMNT built and inspected. No target execution. See $native/static.json."
