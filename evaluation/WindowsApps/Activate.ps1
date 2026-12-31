# Run as the interactive developer, without elevation or certificate installation.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Appx,
    [Parameter(Mandatory)][string] $Out,
    [string] $Framework,
    [string] $Arguments = 'WindAOT activation',
    [switch] $Stock,
    [switch] $Probe,
    [ValidateRange(5,600)][int] $Timeout = 90
)
$ErrorActionPreference = 'Stop'
if ($Stock -and $Probe) { throw 'Select a stock template or the managed test probe.' }
$Appx = (Resolve-Path -LiteralPath $Appx).ProviderPath
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Use a new activation evidence directory.' }
$kit = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\makeappx.exe" |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (!$kit) { throw 'Install the Windows 10 SDK packaging tools.' }
$layout = Join-Path $Out 'unpacked'
[void][IO.Directory]::CreateDirectory($Out)
& $kit.FullName unpack /p $Appx /d $layout
if ($LASTEXITCODE) { throw "MakeAppx unpack failed with $LASTEXITCODE." }
$manifest = Join-Path $layout 'AppxManifest.xml'
$xml = [xml][IO.File]::ReadAllText($manifest)
$name = $xml.Package.Identity.Name
$arch = $xml.Package.Identity.ProcessorArchitecture
$exe = $xml.Package.Applications.Application.Executable
if (!$name -or $arch -notin 'x86','x64' -or $xml.Package.Dependencies.TargetDeviceFamily.Name -eq 'Windows.Mobile' -or
    $xml.Package.Prerequisites.OSMinVersion -eq '6.3.1') { throw "No matching Windows desktop package for $name." }
if (Get-AppxPackage -Name $name) { throw "A package named $name already exists. Use a separate test identity." }

if (!('WindActivation' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
[ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
class ActivationManager {}
[ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IActivationManager {
    [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
        [MarshalAs(UnmanagedType.LPWStr)] string args, uint options, out uint pid);
}
public static class WindActivation {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    static extern int GetPackageFullName(IntPtr process, ref uint size, StringBuilder name);
    public static string Identity(IntPtr process) {
        uint size=1024;
        var name=new StringBuilder((int)size);
        int error=GetPackageFullName(process,ref size,name);
        if(error!=0) throw new System.ComponentModel.Win32Exception(error);
        return name.ToString();
    }
    public static uint Launch(string id, string args) {
        var mgr=(IActivationManager)new ActivationManager();
        uint pid;
        Marshal.ThrowExceptionForHR(mgr.ActivateApplication(id, args, 2, out pid));
        return pid;
    }
}
'@
}
$run = [ordered]@{
    system = [Environment]::OSVersion.Version.ToString()
    architecture = $arch
    appxSha256 = (Get-FileHash -LiteralPath $Appx).Hash
    exeSha256 = (Get-FileHash -LiteralPath (Join-Path $layout $exe)).Hash
    deployment = 'unpacked-appx-developer-registration'
    stock = [bool]$Stock
    activated = $false
    passed = $false
}
$package = $null
$installed = $null
$process = $null
try {
    $dependency = $xml.Package.Dependencies.PackageDependency
    if ($dependency) {
        $ready = Get-AppxPackage -Name $dependency.Name -PackageTypeFilter Framework | Where-Object {
            $_.Architecture -eq $arch -and $_.Publisher -eq $dependency.Publisher -and [version]$_.Version -ge [version]$dependency.MinVersion
        }
        if (!$ready) {
            if (!$Framework) { throw "Supply -Framework with the matching signed $arch $($dependency.Name) AppX." }
            if (Get-AppxPackage -Name $dependency.Name -PackageTypeFilter Framework | Where-Object Architecture -EQ $arch) {
                throw 'Refusing to replace an existing framework during verification.'
            }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Framework).ProviderPath)
            try {
                $reader = [IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
                try { $fx = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
            } finally { $zip.Dispose() }
            $id = $fx.Package.Identity
            if ($id.Name -ne $dependency.Name -or $id.Publisher -ne $dependency.Publisher -or
                $id.ProcessorArchitecture -ne $arch -or [version]$id.Version -lt [version]$dependency.MinVersion -or
                $fx.Package.Properties.Framework -ne 'true') { throw 'Framework does not match the manifest.' }
            Add-AppxPackage -Path $Framework
            $installed = Get-AppxPackage -Name $id.Name -PackageTypeFilter Framework |
                Where-Object { $_.Architecture -eq $arch -and $_.Version -eq $id.Version }
            $ready = $installed
        }
        if (!$ready) { throw 'Dependency registration failed.' }
        $run.framework = $ready.PackageFullName
    }
    Add-AppxPackage -Register -Path $manifest
    $package = Get-AppxPackage -Name $name | Where-Object { $_.InstallLocation -eq $layout }
    if (!$package) { throw 'Could not verify development registration.' }
    $run.package = $package.PackageFullName
    $aumid = $package.PackageFamilyName + '!' + $xml.Package.Applications.Application.Id
    $local = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalState"
    $result = Join-Path $local 'windaot-result.txt'
    if (Test-Path -LiteralPath $result) { throw 'Stale result file.' }
    $started = [DateTime]::UtcNow
    $processId = [WindActivation]::Launch($aumid, $Arguments)
    $run.activated = $true
    $run.pid = $processId
    $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
    if ($process -and !$process.HasExited) {
        $run.processIdentity = [WindActivation]::Identity($process.Handle)
        if ($run.processIdentity -ne $run.package) { throw 'Activation returned a different package.' }
    }
    if ($Stock) {
        if (!$process -or $process.WaitForExit(4000)) { throw 'The template process exited unexpectedly.' }
        $run.aliveAfterMs = 4000
    } else {
        $deadline = $started.AddSeconds($Timeout)
        while (!(Test-Path -LiteralPath $result) -and [DateTime]::UtcNow -lt $deadline) {
            if ($process -and $process.HasExited) { break }
            Start-Sleep -Milliseconds 100
        }
        if ((Test-Path -LiteralPath $result) -and $process -and !$process.WaitForExit(15000)) {
            throw 'The activated process did not exit.'
        }
        foreach ($file in 'windaot-result.txt','windaot-stdout.txt','windaot-stderr.txt') {
            $log = Join-Path $local $file
            if (Test-Path -LiteralPath $log) { Copy-Item -LiteralPath $log -Destination $Out }
        }
        if (!(Test-Path -LiteralPath $result)) { throw 'Missing native host result.' }
        $run.mainResult = [IO.File]::ReadAllText($result).Trim()
        if ($run.mainResult -ne '0') { throw "Main failed with result $($run.mainResult)." }
        if ($Probe) {
            $log = [IO.File]::ReadAllLines((Join-Path $Out 'windaot-stdout.txt'))
            $width = if ($arch -eq 'x86') { '32-bit' } else { '64-bit' }
            foreach ($line in 'Launch arguments OK',$width,'GC active and waiting roots OK',
                               'WinRT ABI OK','Direct3D present OK','PASS WindowsProbe') {
                if ($log -cnotcontains $line) { throw "Missing test output $line." }
            }
            $run.stdout = $log
        }
    }
    $run.passed = $true
} catch {
    $run.error = $_.Exception.Message
    # Main can fail before the activation broker returns a PID. Copy any
    # diagnostic output while the just-registered package still exists.
    if ($package -and $local) {
        foreach ($file in 'windaot-result.txt','windaot-stdout.txt','windaot-stderr.txt') {
            $log = Join-Path $local $file
            if (Test-Path -LiteralPath $log) { Copy-Item -LiteralPath $log -Destination $Out -Force }
        }
    }
    throw
} finally {
    $run | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Out 'activation.json') -Encoding UTF8
    if ($package) { Remove-AppxPackage -Package $package.PackageFullName }
    if ($installed) { Remove-AppxPackage -Package $installed.PackageFullName }
}
$run | ConvertTo-Json
