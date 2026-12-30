#requires -Version 7
param(
    [Parameter(Mandatory)][string]$InputDll,
    [Parameter(Mandatory)][string]$NativeAotExe,
    [Parameter(Mandatory)][string]$WindAotExe
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'This reference comparison requires a Windows x64 process.'
}
$name = [IO.Path]::GetFileNameWithoutExtension($InputDll)
if ($name -eq 'RuntimeDelegateCallbacks') {
    $common = @(
        'same-pointer=True'
        'generic-pointer=True'
        'separate-targets=True'
        'peer=ok'
        'reverse-identity=True'
        'reverse-call=ok'
        'mixed-stdcall=ok'
        'mixed-pointer=True'
        'double-return=ok'
        'void-return=ok'
        'native-thread=ok'
        'null=ArgumentNullException'
        'closed-generic=ArgumentException'
    )
    $core = $common + @('unsupported=accepted', 'reverse-null=ArgumentNullException')
    $native = $common + @('unsupported=NotSupportedException', 'reverse-null=ArgumentNullException')
    $wind = $native
} elseif ($name -eq 'Plain') {
    $core = $wind = @('plain=ok')
    $native = @('plain=NotSupportedException')
} else {
    throw "Unknown probe $name"
}

function Compare-CallbackResult([string]$Runtime, [string]$File, [string[]]$Expected) {
    $path = (Resolve-Path -LiteralPath $File).ProviderPath
    $actual = if ($Runtime -eq 'CoreCLR') { dotnet $path } else { & $path }
    if ($LASTEXITCODE -ne 0 -or ($actual -join "`n") -cne ($Expected -join "`n")) {
        throw "$Runtime $name exited with $LASTEXITCODE and returned`n$($actual -join "`n")"
    }
    Write-Output "PASS $name $Runtime $((Get-FileHash -LiteralPath $path).Hash)"
}

Compare-CallbackResult CoreCLR $InputDll $core
Compare-CallbackResult NativeAOT $NativeAotExe $native
Compare-CallbackResult WindAOT $WindAotExe $wind
