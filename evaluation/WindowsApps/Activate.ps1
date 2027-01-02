# Run as the interactive developer. Only TestSigner.ps1 -Trust installs a certificate.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Appx,
    [Parameter(Mandatory)][string] $Out,
    [string] $Framework,
    [string] $Arguments = 'WindAOT activation',
    [switch] $TestSign,
    [switch] $Stock,
    [switch] $Probe,
    [ValidateRange(5,600)][int] $Timeout = 90,
    [switch] $View,
    [switch] $Capture,
    [string[]] $ExpectedOutput,
    # Trusted local callback. Receives the verified WindView and may return a JSON receipt.
    [scriptblock] $ViewAction
)
$ErrorActionPreference = 'Stop'
if ($Stock -and $Probe) { throw 'Select a stock template or the managed test probe.' }
if ($View -and ($Stock -or $Probe)) { throw 'Use -View separately from -Stock and -Probe.' }
if (!$View -and ($Capture -or $ViewAction -or $ExpectedOutput)) { throw '-Capture, -ViewAction and -ExpectedOutput require -View.' }
if ($View -and !('WindView' -as [type])) {
    $refs = 'System.Drawing','System.Core','System'
    if ($PSVersionTable.PSEdition -eq 'Core') {
        $refs = (Get-ChildItem "$PSHOME\ref\*.dll","$PSHOME\System.Drawing.Common.dll","$PSHOME\System.Private.Windows*.dll").FullName
    }
    Add-Type -Path (Join-Path $PSScriptRoot 'View.cs') -ReferencedAssemblies $refs
}

function Copy-ActivationLogs([string] $LocalState, [string] $Destination) {
    foreach ($file in 'windaot-result.txt','windaot-stdout.txt','windaot-stderr.txt') {
        $log = Join-Path $LocalState $file
        if (!(Test-Path -LiteralPath $log)) { continue }
        # A diagnostic file can still be open after the process signals
        # exit. Read with sharing, retry only lock violations, and
        # keep failures visible before the package's LocalState is removed.
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        while ($true) {
            try {
                $stream = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite, Delete')
                break
            } catch {
                $code = $_.Exception.GetBaseException().HResult -band 0xffff
                if ($code -notin 32,33 -or [DateTime]::UtcNow -ge $deadline) { throw }
                Start-Sleep -Milliseconds 100
            }
        }
        try {
            $copy = [IO.File]::Create((Join-Path $Destination $file))
            try { $stream.CopyTo($copy) }
            finally { $copy.Dispose() }
        } finally { $stream.Dispose() }
    }
}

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
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool GetTokenInformation(IntPtr token, int kind, out uint value, uint size, out uint used);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern uint WaitForSingleObject(IntPtr process, uint timeout);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetExitCodeProcess(IntPtr process, out int code);
    // Keep the original process object alive even if it exits before
    // Process.GetProcessById would enumerate it. Never re-open a PID.
    public sealed class TestProcess : IDisposable {
        readonly IntPtr handle;
        bool closed;
        public readonly uint Id;
        public TestProcess(uint id, IntPtr process) { Id=id; handle=process; }
        public bool WaitForExit(int timeout) {
            if (closed) throw new ObjectDisposedException("TestProcess");
            uint status=WaitForSingleObject(handle, checked((uint)timeout));
            if (status == 0) return true;
            if (status == 258) return false;
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        public bool HasExited { get { return WaitForExit(0); } }
        public int ExitCode {
            get {
                if (!HasExited) throw new InvalidOperationException("Process is still running.");
                int code;
                if (!GetExitCodeProcess(handle, out code))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return code;
            }
        }
        public void Dispose() { if (!closed) { closed=true; CloseHandle(handle); } }
    }
    static bool IsAppContainer(IntPtr process) {
        const uint TokenQuery = 8;
        const int TokenIsAppContainer = 29;
        IntPtr token;
        if(!OpenProcessToken(process, TokenQuery, out token))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try {
            uint value, used;
            if(!GetTokenInformation(token, TokenIsAppContainer, out value, sizeof(uint), out used))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return used == sizeof(uint) && value == 1;
        } finally { CloseHandle(token); }
    }
    public static string Identity(IntPtr process) {
        uint size=1024;
        var name=new StringBuilder((int)size);
        int error=GetPackageFullName(process,ref size,name);
        if(error!=0) throw new System.ComponentModel.Win32Exception(error);
        return name.ToString();
    }
    public static object Launch(string id, string args, out string identity, bool requireSandbox, bool view) {
        var mgr=(IActivationManager)new ActivationManager();
        uint pid;
        Marshal.ThrowExceptionForHR(mgr.ActivateApplication(id, args, 2, out pid));
        if(requireSandbox && !view) {
            const uint SynchronizeAndQueryLimited = 0x101000;
            IntPtr handle = OpenProcess(SynchronizeAndQueryLimited, false, pid);
            if(handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try {
                if(!IsAppContainer(handle)) throw new InvalidOperationException("Expected an AppContainer token.");
                identity = Identity(handle);
                return new TestProcess(pid, handle);
            } catch {
                CloseHandle(handle);
                throw;
            }
        }
        // Query the returned process immediately. A short-lived Main can
        // exit during a PowerShell pipeline between activation and lookup.
        var process = System.Diagnostics.Process.GetProcessById(checked((int)pid));
        try {
            identity = Identity(process.Handle);
            if(requireSandbox && !IsAppContainer(process.Handle))
                throw new InvalidOperationException("Expected an AppContainer token.");
            return process;
        } catch {
            process.Dispose();
            throw;
        }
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
$target = $null
if ($View) { $run.view = $true }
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
    if ($TestSign) {
        $run.deployment = 'signed-appx'
        $signed = Join-Path $Out 'test.appx'
        $signer = & (Join-Path $PSScriptRoot 'TestSigner.ps1') -Appx $Appx -SignedAppx $signed
        if (!$signer.Trusted) { throw 'Run TestSigner.ps1 -Trust once before signed deployment.' }
        $run.signedAppxSha256 = (Get-FileHash -LiteralPath $signed).Hash
        $run.signerSha256 = $signer.Sha256
        if ((Get-FileHash -LiteralPath $Appx).Hash -ne $run.appxSha256) { throw 'The input AppX changed.' }
        Add-AppxPackage -Path $signed
        $package = Get-AppxPackage -Name $name | Where-Object {
            $_.Architecture -eq $arch -and $_.Publisher -ceq $signer.Publisher -and
            [version]$_.Version -eq [version]$xml.Package.Identity.Version -and !$_.IsDevelopmentMode
        }
    } else {
        Add-AppxPackage -Register -Path $manifest
        $package = Get-AppxPackage -Name $name | Where-Object { $_.InstallLocation -eq $layout }
    }
    if (!$package) { throw 'Could not verify package registration.' }
    $run.package = $package.PackageFullName
    $aumid = $package.PackageFamilyName + '!' + $xml.Package.Applications.Application.Id
    $local = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalState"
    $result = Join-Path $local 'windaot-result.txt'
    if (Test-Path -LiteralPath $result) { throw 'Stale result file.' }
    $started = [DateTime]::UtcNow
    $identity = $null
    $process = [WindActivation]::Launch($aumid, $Arguments, [ref]$identity, [bool]$TestSign, [bool]$View)
    if ($TestSign) { $run.tokenIsAppContainer = $true }
    $processId = $process.Id
    $run.activated = $true
    $run.activatedUtc = [DateTime]::UtcNow.ToString('o')
    $run.pid = $processId
    $run.processIdentity = $identity
    if ($identity -ne $run.package) { throw 'Activation returned a different package.' }
    if ($View) {
        $deadline = $started.AddSeconds($Timeout)
        do {
            if ($process.HasExited) { throw 'Process exited before showing a CoreWindow.' }
            $target = [WindView]::Find($process, $run.package, $local, $Out)
            if ($target) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if (!$target) { throw 'Timed out waiting for a visible CoreWindow owned by the activated process.' }
        $run.window = [ordered]@{
            class = 'Windows.UI.Core.CoreWindow'
            hwnd = $target.Hwnd.ToInt64()
            frameHosted = $target.FrameHosted
            width = $target.Width
            height = $target.Height
        }
        for ($i = 0; $i -lt 20; $i++) {
            if ($process.WaitForExit(200)) { throw 'Process exited during the CoreWindow test.' }
            $target.AssertVisible()
        }
        $run.visibleForMs = 4000
        if ($Capture) { $run.capture = $target.Capture($false) }
        if ($ViewAction) {
            $target.AssertVisible()
            $run.receipt = & $ViewAction $target
            if ($Capture) { $run.captureAfter = $target.Capture($true) }
        }
        $target.AssertVisible()
    } elseif ($Stock) {
        if (!$process -or $process.WaitForExit(4000)) { throw 'The template process exited unexpectedly.' }
        $run.aliveAfterMs = 4000
    } else {
        $deadline = $started.AddSeconds($Timeout)
        while (!(Test-Path -LiteralPath $result) -and [DateTime]::UtcNow -lt $deadline) {
            if ($process -and $process.HasExited) { break }
            Start-Sleep -Milliseconds 100
        }
        if (!(Test-Path -LiteralPath $result) -and !$process.HasExited) {
            throw 'Timed out waiting for the native host result.'
        }
        if ((Test-Path -LiteralPath $result) -and $process -and !$process.WaitForExit(15000)) {
            throw 'The activated process did not exit.'
        }
        if ($process.HasExited) { $run.exitCode = $process.ExitCode }
        Copy-ActivationLogs $local $Out
        if (!(Test-Path -LiteralPath $result)) { throw 'Missing native host result.' }
        $run.mainResult = [IO.File]::ReadAllText($result).Trim()
        if ($run.mainResult -ne '0') { throw "Main failed with result $($run.mainResult)." }
        # The shell can finish a successful CoreApplication with 1. A crash
        # after Main wrote its result (e.g. VC12 _exit) must still fail.
        if ($run.exitCode -notin 0,1) {
            throw ('Unexpected process exit after Main returned 0 (0x{0:X8}).' -f $run.exitCode)
        }
        if ($Probe) {
            $log = [IO.File]::ReadAllLines((Join-Path $Out 'windaot-stdout.txt'))
            $width = if ($arch -eq 'x86') { '32-bit' } else { '64-bit' }
            foreach ($line in 'Launch arguments OK',$width,'GC active and waiting roots OK','GC WaitAny and WaitAll OK',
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
    if ($package -and $local -and (!$process -or $process.HasExited)) {
        try { Copy-ActivationLogs $local $Out }
        catch { $run.logError = $_.Exception.Message }
    }
    throw
} finally {
    $cleanupErrors = @()
    if ($View -and $run.processIdentity -and $run.processIdentity -eq $run.package) {
        try {
            # -View verifies window lifetime and any requested action. Record the
            # shell's close outcome separately from the test or a Main result.
            $run.cleanExit = $false
            if ($target) {
                $run.closeRequestedUtc = [DateTime]::UtcNow.ToString('o')
                $run.closeTarget = $target.RequestClose()
            }
            $run.closePosted = [bool]$run.closeTarget
            if ($run.closePosted) { [void]$process.WaitForExit(5000) }
            if ($process.HasExited) {
                $run.beforeRemoval = 'exited'
                $run.exitCode = $process.ExitCode
                $run.exitedUtc = $process.ExitTime.ToUniversalTime().ToString('o')
                $run.cleanExit = $process.ExitCode -eq 0
                if (!$run.closePosted -and $run.passed) { $cleanupErrors += 'Process exited before the close request.' }
            } else {
                $process.Refresh()
                $threads = $process.Threads
                $active = $threads | Where-Object { $_.ThreadState -ne 'Wait' -or $_.WaitReason -ne 'Suspended' }
                $run.beforeRemoval = if ($threads.Count -and !$active) { 'suspended' } else { 'alive' }
            }
            Copy-ActivationLogs $local $Out
            if ($ExpectedOutput) {
                $log = [IO.File]::ReadAllLines((Join-Path $Out 'windaot-stdout.txt'))
                foreach ($line in $ExpectedOutput) {
                    if ($log -cnotcontains $line) { throw "Missing view output $line." }
                }
                $run.stdout = @($log | Where-Object { $ExpectedOutput -ccontains $_ })
            }
        } catch { $cleanupErrors += $_.Exception.Message }
    }
    if ($package) {
        try {
            $run.removalStartedUtc = [DateTime]::UtcNow.ToString('o')
            Remove-AppxPackage -Package $package.PackageFullName
            $remaining = Get-AppxPackage -Name $name | Where-Object { $_.PackageFullName -eq $run.package }
            $run.packageRemoved = !$remaining
            if ($remaining) { $cleanupErrors += 'The test package is still registered.' }
            if ($View) {
                if ($run.beforeRemoval -in 'alive','suspended') {
                    $run.exitedOnRemoval = $process.WaitForExit(5000)
                    if (!$run.exitedOnRemoval) { $cleanupErrors += 'Process remained alive after package removal.' }
                }
            }
        } catch { $cleanupErrors += $_.Exception.Message }
    }
    if ($installed) {
        try { Remove-AppxPackage -Package $installed.PackageFullName }
        catch { $cleanupErrors += $_.Exception.Message }
    }
    if ($process) { $process.Dispose() }
    if ($cleanupErrors) {
        $run.cleanupErrors = $cleanupErrors
        $run.passed = $false
    }
    $run | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Out 'activation.json') -Encoding UTF8
    if ($cleanupErrors -and !$run.error) { throw ($cleanupErrors -join ' ') }
}
$run | ConvertTo-Json -Depth 8
