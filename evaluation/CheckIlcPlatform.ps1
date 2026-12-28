#requires -Version 7.2
using namespace System.Reflection.Metadata
using namespace System.Reflection.Metadata.Ecma335
using namespace System.Reflection.PortableExecutable
# Scan a small platform selector. The alternate targets below exercise the
# analysis API only. No native toolchain or cross-platform host is required.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][string] $IlcScanner,
    [Parameter(Mandatory)][string] $Out
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version Latest
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Use Windows x64 and the .NET 11 scanner.'
}
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$IlcScanner = (Resolve-Path -LiteralPath $IlcScanner).ProviderPath
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Choose a fresh output folder.' }
$null = New-Item -ItemType Directory -Path $Out
$toolFolder = Split-Path -Parent $Tool

function Invoke-Stage([string] $Label, [string[]] $Options, [switch] $Conflict) {
    $path = "$Out/$Label.log"
    & dotnet @Options *> $path
    if ($Conflict) {
        if (!$LASTEXITCODE -or !(Select-String -LiteralPath $path -SimpleMatch 'differs from the ILC scan' -Quiet)) {
            throw 'The API must reject conflicting scan and target operating systems.'
        }
    } elseif ($LASTEXITCODE) {
        Get-Content -LiteralPath $path -Tail 8 | ForEach-Object { Write-Host $_ }
        throw "$Label failed. See $path"
    }
}

function Check-Reachable([string] $Label, [string] $Platform, [switch] $Extra, [switch] $Ilc) {
    $closure = "$Out/$Label/closure"
    $modules = @{}
    foreach ($row in Import-Csv -LiteralPath "$closure/modules.tsv" -Delimiter ([char]9)) {
        $modules[$row.id] = $row.assembly
    }
    $trace = @{}
    $ordinal = 0
    foreach ($row in Import-Csv -LiteralPath "$closure/admissions.tsv" -Delimiter ([char]9)) {
        $trace[$row.method] = @{ origin=$row.origin; order=$ordinal++ }
    }
    $active = @{}
    foreach ($row in Import-Csv -LiteralPath "$closure/methods.tsv" -Delimiter ([char]9)) {
        $name = $modules[$row.module]
        if ($name -in 'PlatformRoots','WindowsCase','OtherCase','ShadowPlatform','CallbackCase' -and $row.reachable -eq '1') {
            $active.Add("$name.$($row.name)", $trace[$row.id])
        }
    }
    foreach ($method in 'ShadowPlatform.IsLinux','ShadowPlatform.IsWindows','PlatformRoots.ShadowFalse','PlatformRoots.ShadowTrue') {
        if (!$active.ContainsKey($method)) { throw "$Label folded a custom predicate or branch $method" }
    }
    foreach ($choice in 'WindowsCase.Load','OtherCase.Apple','OtherCase.Linux','OtherCase.Bsd') {
        if ($active.ContainsKey($choice) -ne ($Platform -eq $choice)) { throw "$Label wrong branch for $choice" }
    }
    if (!$Ilc) {
        foreach ($owner in 'WindowsCase','OtherCase','CallbackCase') {
            if (!$active.ContainsKey("$owner..cctor")) { throw "Unexpected standard startup change for $owner" }
        }
        return
    }
    if (!$active.ContainsKey('WindowsCase.RegisterWindows') -or !$active.ContainsKey('WindowsCase..cctor') -or
        $active.ContainsKey('OtherCase..cctor') -or $active.ContainsKey('OtherCase.RegisterOther')) {
        throw "$Label did not isolate the platform-specific initializer."
    }
    $callback = @($active.Keys | Where-Object { $_ -like 'CallbackCase.*' })
    if (!$Extra) {
        if ($callback.Count) { throw 'An unused input initialized without any demand.' }
    } else {
        $native = $active['CallbackCase.NativeRead']
        $init = $active['CallbackCase..cctor']
        $register = $active['CallbackCase.RegisterCallback']
        if ($callback.Count -ne 3 -or !$native -or !$init -or !$register -or
            $init.origin -notin 'ActivateIlcModule','ILC') {
            throw 'Expected exactly the extra method, its module initializer and registration.'
        }
    }
}

$build = @('-c','Release','-m:1','-nr:false','-p:UseSharedCompilation=false','-p:NuGetAudit=false')
Invoke-Stage fixture (@('build',"$PSScriptRoot/PlatformRoots/PlatformRoots.csproj") + $build +
    @("-p:ArtifactsPath=$Out/obj",'-o',"$Out/managed"))
Invoke-Stage driver (@('build',"$PSScriptRoot/PlatformDriver/PlatformDriver.csproj") + $build +
    @("-p:ArtifactsPath=$Out/driver-obj","-p:ToolFolder=$toolFolder",'-o',"$Out/driver"))
$dll = "$Out/managed/PlatformRoots.dll"
Invoke-Stage coreclr @($dll)
if ((Get-Content -LiteralPath "$Out/coreclr.log" -Raw).Trim() -cne 'Platform roots passed') { throw 'Unexpected reference output.' }

$scan = "$Out/graph"
$command = @($Tool,$dll,'--check','--closure','--report',"$Out/baseline",'--ilc-scanner',$IlcScanner,
    '--save-ilc-graph',$scan,'--platform','windows','--target','x64','--jobs','1')
foreach ($module in 'CallbackCase','OtherCase','ShadowPlatform','WindowsCase') {
    $command += @('-r',"$Out/managed/$module.dll")
}
Invoke-Stage baseline $command
Check-Reachable baseline WindowsCase.Load -Ilc
$api = @("$Out/driver/PlatformDriver.dll","$Out/managed")
# A plain replay cannot add roots. Give the actual MethodDef to ILC,
# then let the backend consume the recomputed module initializer dependencies.
$library = "$Out/managed/CallbackCase.dll"
$pe = [PEReader]::new([IO.File]::OpenRead($library))
try {
    $md = [PEReaderExtensions]::GetMetadataReader($pe)
    $mvid = $md.GetGuid($md.GetModuleDefinition().Mvid).ToString('D')
    $target = @($md.MethodDefinitions | Where-Object {
        $md.GetString($md.GetMethodDefinition($_).Name) -ceq 'NativeRead'
    })
    if ($target.Count -ne 1) { throw 'Missing callback entry' }
    $token = [MetadataTokens]::GetToken([EntityHandle]$target[0]).ToString('x8')
} finally { $pe.Dispose() }
$digest = (Get-FileHash $library).Hash
$root = "$Out/backend.tsv"
@("assembly`tmvid`tsha256`ttoken`trole`treason", "CallbackCase`t$mvid`t$digest`t$token`tbody`tPlatformEntry") |
    Out-File -LiteralPath $root -NoClobber -Encoding utf8NoBOM
$augmented = @($command | ForEach-Object {
    if ($_ -ceq "$Out/baseline") { "$Out/extra" }
    elseif ($_ -ceq $scan) { "$Out/extra-graph" }
    else { $_ }
})
Invoke-Stage extra ($augmented + @('--ilc-backend-roots',$root))
Check-Reachable extra WindowsCase.Load -Ilc -Extra
Invoke-Stage conflict ($api + @("$Out/conflict",'linux',$scan)) -Conflict
$cases = [ordered]@{ windows='WindowsCase.Load'; linux='OtherCase.Linux'; OSX='OtherCase.Apple'; FreeBSD='OtherCase.Bsd' }
foreach ($entry in $cases.GetEnumerator()) {
    Invoke-Stage $entry.Key ($api + @("$Out/$($entry.Key)", $entry.Key, '-'))
    Check-Reachable $entry.Key $entry.Value
}
Write-Host 'PASS target platform predicates and demand-driven module initialization'
