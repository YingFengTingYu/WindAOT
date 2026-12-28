#requires -Version 7.2
# Shared by the seed -> native build and managed -> candidate comparison.
function Get-BootstrapPlatform {
    if ((!$IsWindows -and !$IsLinux) -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64' -or
        [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
        throw 'Use x64 PowerShell on a Windows or Linux x64 host.'
    }
    if ($IsWindows) { return 'windows' }
    return 'linux'
}

function Get-BootstrapOutput([string] $Path, [string[]] $Inputs) {
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    if (Test-Path -LiteralPath $full) { throw 'Choose an unused output directory.' }
    $comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
    foreach ($root in $Inputs) {
        $prefix = [IO.Path]::TrimEndingDirectorySeparator($root) + [IO.Path]::DirectorySeparatorChar
        if ($full.StartsWith($prefix, $comparison)) { throw 'Keep output outside both tool directories.' }
    }
    return $full
}

function Assert-BootstrapLauncher([string] $Path) {
    # Reject a cross-target or managed image before invoking it. An SDK apphost
    # also has a native header, so the caller checks for windaot.dll separately.
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($IsWindows) {
            if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Expected a Windows executable at $Path" }
            $reader.BaseStream.Position = 0x3c
            $reader.BaseStream.Position = $reader.ReadUInt32()
            if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
                throw "Expected a Windows x64 PE image at $Path"
            }
        } else {
            if ($reader.ReadUInt32() -ne 0x464c457f -or $reader.ReadByte() -ne 2 -or $reader.ReadByte() -ne 1) {
                throw "Expected a little-endian ELF64 image at $Path"
            }
            $reader.BaseStream.Position = 16
            if ($reader.ReadUInt16() -notin 2,3 -or $reader.ReadUInt16() -ne 62) {
                throw "Expected a Linux x64 ELF executable at $Path"
            }
            # PowerShell command discovery accepts non-executable files on Linux.
            & (Get-Command -Name test -CommandType Application)[0].Source -x $Path
            if ($LASTEXITCODE) { throw "Missing execute permission on $Path" }
        }
    } finally { $reader.Dispose() }
}

function Assert-BootstrapCoreLib([string] $Path) {
    $assembly = [Reflection.AssemblyName]::GetAssemblyName($Path)
    if ($assembly.Name -cne 'System.Private.CoreLib' -or $assembly.Version.Major -ne 11) {
        throw "Expected a .NET 11 System.Private.CoreLib at $Path"
    }
}

function Get-BootstrapVersion([string] $CompilerDll) {
    $config = [IO.Path]::ChangeExtension($CompilerDll, 'runtimeconfig.json')
    $settings = Get-Content -LiteralPath $config -Raw | ConvertFrom-Json
    if ($settings.runtimeOptions.tfm -cne 'net11.0') { throw "Expected a .NET 11 compiler at $CompilerDll" }
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($CompilerDll).ProductVersion
    if (!$version) { throw "Cannot read the version of $CompilerDll" }
    return $version
}

function Get-Digest([string] $Path) {
    $stream = [IO.File]::OpenRead($Path)
    try { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
    finally { $stream.Dispose() }
}
