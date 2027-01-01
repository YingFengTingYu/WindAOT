#requires -Version 7.2
# Validate the raw WinMD signature before reachability trimming, without
# calling any of the imported methods or requiring device capabilities.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][string] $Out,
    [string] $Sdk = '10.0.26100.0'
)
$ErrorActionPreference = 'Stop'
$Tool = (Resolve-Path -LiteralPath $Tool).Path
$metadata = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\UnionMetadata\$Sdk\Windows.winmd"
if (!(Test-Path -LiteralPath $metadata)) { throw "No Windows.winmd at $metadata" }
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Choose a new test directory. Already exists: $Out" }
$null = New-Item -ItemType Directory -Path $Out
Copy-Item -LiteralPath "$PSScriptRoot\..\..\src\WindAOT.Windows\WindowsRuntime.cs" -Destination $Out
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath "$Out\Bindings.csproj"

function Test-Import([string]$Id, [string]$Interface, [string]$Name, [string]$Parameters, [string]$ErrorText) {
    @"
using System.Runtime.InteropServices;
using WindAOT.Windows;
[StructLayout(LayoutKind.Sequential)]
internal struct Point { public float X, Y; }

internal static unsafe class Program
{
    [WinRTMethod("$Interface", "$Name")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_test", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Test(nint instance, $Parameters);
    public static void Main() { }
}
"@ | Set-Content -LiteralPath "$Out\Program.cs"
    dotnet build "$Out\Bindings.csproj" -c Release -v:q *> "$Out\$Id-build.log"
    if ($LASTEXITCODE) { throw "Managed build failed for $Id" }
    $log = "$Out\$Id.log"
    dotnet $Tool "$Out\bin\Release\net11.0\Bindings.dll" --windows-model uwp --target x64 `
        --windows-sdk $Sdk --winmd $metadata --check *> $log
    if ($ErrorText) {
        if (!$LASTEXITCODE -or !(Select-String -LiteralPath $log -SimpleMatch $ErrorText -Quiet)) {
            throw "Expected rejection '$ErrorText' for $Id. See $log"
        }
    } elseif ($LASTEXITCODE) { throw "Expected successful binding for $Id. See $log" }
    Write-Output "PASS $Id"
}

$array = 'Windows.Devices.Sms.ISmsBinaryMessage'
$vector = 'Windows.UI.Xaml.Interop.IBindableVector'
$item = 'Windows.Storage.IStorageItem'
Test-Import ReturnArray $array GetData 'uint* count, byte** data'
Test-Import OutAndReturn $vector IndexOf 'nint item, uint* index, byte* found'
Test-Import UnsignedFlags $item IsOfType 'uint types, byte* result'
Test-Import MissingCount $array GetData 'byte** data' 'WinRT ABI mismatch'
Test-Import WrongDepth $array GetData 'uint* count, byte* data' 'WinRT ABI mismatch'
Test-Import BadOut $vector IndexOf 'nint item, uint index, byte* found' 'WinRT ABI mismatch'
Test-Import SignedFlags $item IsOfType 'int types, byte* result' 'WinRT ABI mismatch'
# A scalar with the same byte size does not have Point's field layout.
Test-Import Point 'Windows.Foundation.IPropertyValue' GetPoint 'Point* point'
Test-Import Struct 'Windows.Foundation.IPropertyValue' GetPoint 'long* point' 'WinRT ABI mismatch for Windows.Foundation.IPropertyValue.GetPoint'
