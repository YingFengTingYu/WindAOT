# Run in an x64-to-ARM v143 developer shell. This never launches a target executable.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][string] $Out,
    [Parameter(Mandatory)][string] $SdkArm,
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
Invoke-WindArmCheck dotnet @('build',"$PSScriptRoot/WindowsArm32.csproj",'-c','Release','-o',"$Out/il")
Invoke-WindArmCheck dotnet @($Tool,$managed,'--platform','windows','--target','arm32','-o',$project)
& "$project/Build.ps1" -Arch arm32 -Configuration Release -BuildDirectory $native -Jobs $Jobs
Push-Location -LiteralPath "$native/bin"
try {
    Invoke-WindArmCheck cl.exe @('/nologo','/EHsc','/LD','/O2','/MT','/D_WIN32_WINNT=0x0A00',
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
