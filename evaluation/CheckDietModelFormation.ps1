#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Cli,
    [Parameter(Mandatory)][string] $Out
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$Cli = (Resolve-Path -LiteralPath $Cli).ProviderPath
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Choose an unused verification directory.' }
$null = [IO.Directory]::CreateDirectory($Out)

# Only Seed binds the interface parameter to Payload. Other implementations
# contribute evidence through that parameter, including the later Relay<T>.
$rows = foreach ($i in 0..127) {
    @"
sealed class Leaf$i { }
sealed class Row$i : IGeneric<Box<Leaf$i>> {
    Box<Leaf$i> IGeneric<Box<Leaf$i>>.Identity(Box<Leaf$i> item) => item;
    public static int Cold() => -3;
}
"@
}
[IO.File]::WriteAllText("$Out/Matrix.csproj", @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <UseAppHost>false</UseAppHost>
  </PropertyGroup>
</Project>
"@)
[IO.File]::WriteAllText("$Out/Program.cs", @"
using System;
namespace Fixture;
interface IGeneric<T> { T Identity(T value); }
sealed class Box<T> { }
sealed class Payload<T> { internal static int Support() => 7; }
sealed class Marker { }
sealed class Unused { }
class Relay<T> : IGeneric<Box<T>> {
    Box<T> IGeneric<Box<T>>.Identity(Box<T> item) => item;
}
// The two virtual signatures bind Left.T and Right.T to one another.
abstract class Left<T> { public abstract Right<T> PassLeft(); }
abstract class Right<T> { public abstract Left<T> PassRight(); }
sealed class LeftLeaf : Left<Payload<Marker>> {
    public override Right<Payload<Marker>> PassLeft() => throw new Exception();
}
sealed class RightLeaf : Right<Marker> {
    public override Left<Marker> PassRight() => throw new Exception();
}
sealed class Alpha { public static int Value() => 19; }
sealed class Beta { public static int Value() => 23; }
static class Program {
    static int Arg<T>() => (int)typeof(T).GetGenericArguments()[0].GetMethod("Value")!.Invoke(null, null)!;
    static int Run<T>(IGeneric<T> api, T value) => ReferenceEquals(api.Identity(value), value) ? 42 : -42;
    static void Main() {
        if (Arg<Box<Alpha>>() + Arg<Box<Beta>>() != 42) throw new Exception();
        Console.WriteLine(Run(new Row0(), new Box<Leaf0>()));
    }
}
$($rows -join [Environment]::NewLine)
sealed class Seed : IGeneric<Payload<Marker>> {
    Payload<Marker> IGeneric<Payload<Marker>>.Identity(Payload<Marker> item) => item;
}
sealed class RelayLeaf : Relay<Marker> { }
"@)
[IO.File]::WriteAllText("$Out/link.xml",
    '<linker><assembly fullname="Matrix"><type fullname="Fixture.Payload`1"><method name="Support" /></type></assembly></linker>')

& dotnet build "$Out/Matrix.csproj" -c Release -m:1 --disable-build-servers -p:NuGetAudit=false -p:UseSharedCompilation=false -o "$Out/input"
if ($LASTEXITCODE) { throw 'Failed to build the formation fixture.' }

function Get-MethodRows([string] $Path) {
    $pe = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($Path))
    try {
        $metadata = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $types = @{}
        foreach ($handle in $metadata.TypeDefinitions) {
            $type = $metadata.GetTypeDefinition($handle)
            $types[$metadata.GetString($type.Name)] = @(
                foreach ($method in $type.GetMethods()) {
                    $metadata.GetString($metadata.GetMethodDefinition($method).Name)
                }
            )
        }
        return $types
    }
    finally { $pe.Dispose() }
}

foreach ($mode in 'bare', 'policy') {
    $extra = @()
    if ($mode -eq 'policy') { $extra = '--link-xml', "$Out/link.xml" }
    # This input uses about 13k units with shared provenance and 81k when
    # replaying every source against every binding. No wall-clock threshold.
    $options = '--stripping-level', 'high', '--work-budget', '32768', '--result', "$Out/$mode.xml"
    & dotnet $Cli "$Out/input/Matrix.dll" -o "$Out/$mode" @options @extra
    if ($LASTEXITCODE) { throw "ILDiet failed in $mode." }
    $result = ([xml][IO.File]::ReadAllText("$Out/$mode.xml")).ildietResult
    if ($result.fallback -ne 'none') { throw "Unexpected $mode fallback $($result.fallback)." }
    $output = & dotnet exec --runtimeconfig "$Out/input/Matrix.runtimeconfig.json" $result.input
    if ($LASTEXITCODE -or "$output" -ne '42') { throw "Incorrect execution in $mode." }
    $types = Get-MethodRows $result.input
    if ($types.ContainsKey('Unused')) { throw 'Retained an unrelated type.' }
    foreach ($name in @('Relay`1', 'Seed') + (1..127 | ForEach-Object { "Row$_" })) {
        if ($mode -eq 'bare') {
            if ($types.ContainsKey($name)) { throw "Kept $name without a policy root." }
        }
        elseif ($types[$name].Count -ne 1 -or $types[$name][0] -notlike '*.Identity') {
            throw "Expected just the original MethodImpl signature on $name."
        }
    }
    if ($mode -eq 'policy' -and ($types['Payload`1'] -notcontains 'Support' -or
            $types.RightLeaf -notcontains 'PassRight' -or $types['Right`1'] -notcontains 'PassRight')) {
        throw 'Missing a policy member or a signature reached through cyclic bindings.'
    }
    Write-Host "PASS $mode work=$($result.counters.work)"
}
