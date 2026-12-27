#requires -Version 7.2
using namespace System.Reflection.Metadata
using namespace System.Reflection.Metadata.Ecma335
using namespace System.Reflection.PortableExecutable
# Supply a built ILDiet.dll and a fresh scratch directory. Pass -WindTool
# to check admission to the transpiler as well as the trimmer's decisions.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Tool, [Parameter(Mandatory)][string] $Out,
      [string] $WindTool)

$ErrorActionPreference = 'Stop'
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
if ($WindTool) { $WindTool = (Resolve-Path -LiteralPath $WindTool).ProviderPath }
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Choose a fresh scratch directory.' }
New-Item -ItemType Directory -Path $Out | Out-Null

function Add-Project([string] $Name, [string[]] $Dependencies, [string] $Source) {
    $dir = Join-Path $Out $Name
    New-Item -ItemType Directory -Path $dir | Out-Null
    $exe = if ($Name -eq 'Sample') { '<OutputType>Exe</OutputType>' } else { '' }
    $refs = foreach ($ref in $Dependencies) { "<ProjectReference Include=""../$ref/$ref.csproj"" />" }
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><Nullable>enable</Nullable>$exe</PropertyGroup>
  <ItemGroup>$refs</ItemGroup>
</Project>
"@ | Set-Content -LiteralPath "$dir/$Name.csproj"
    $Source | Set-Content -LiteralPath "$dir/Source.cs"
}

Add-Project Tags @() @'
using System;
using System.Reflection;
using System.Diagnostics.CodeAnalysis;
using D = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class)]
public class ChooseAttribute : Attribute {
    public ChooseAttribute([DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] Type type,
        [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] string text) {}
    [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] public Type? Property { get; set; }
    [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] public Type? Field;
    [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] public string? Local;
    [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] public string? Remote { get; set; }
    [DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] public string? Unknown { get; set; }
}
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class IgnoreAttribute : Attribute {
    public IgnoreAttribute([DynamicallyAccessedMembers(D.PublicParameterlessConstructor)] Type unused) {}
}
public static class Read {
    public static object? One(Assembly a) => a.GetCustomAttribute<ChooseAttribute>();
    public static object[] Many(Assembly a) => a.GetCustomAttributes(typeof(ChooseAttribute), false);
    public static bool Probe(Assembly a) => a.IsDefined(typeof(ChooseAttribute), false);
    public static object? Member(Type t) => t.GetCustomAttribute<ChooseAttribute>();
}
'@
Add-Project Secondary @('Tags') @'
[assembly: Choose(typeof(Second), "Nested+ByName")]
public sealed class Second { public Second() {} }
public sealed class Forwarded { public Forwarded() {} }
public static class Nested { public sealed class ByName { public ByName() {} } }
'@
Add-Project Facade @('Secondary') @'
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Forwarded))]
'@
Add-Project First @('Tags') @'
[assembly: Choose(typeof(Outer.Selected), "StringParameter", Property = typeof(ByProperty),
    Field = typeof(ByField), Local = "Nested+ByName", Remote = "Forwarded, Facade", Unknown = "Absent, MissingAssembly")]
[assembly: Ignore(typeof(Unrelated))]
public static class Outer {
    public sealed class Selected { public Selected() {} public Selected(int x) {} }
}
public sealed class ByProperty { public ByProperty() {} }
public sealed class ByField { public ByField() {} }
public sealed class StringParameter { public StringParameter() {} }
public sealed class Unrelated { public Unrelated() {} }
public static class Nested { public sealed class ByName { public ByName() {} }}
'@
Add-Project Sample @('First','Secondary','Tags','Facade') @'
using System;
using System.Reflection;
class Program {
    static void Main() {
#if SELECT
        Console.WriteLine(Read.One(typeof(Outer).Assembly) != null);
#elif MANY
        Console.WriteLine(Read.Many(typeof(Outer).Assembly).Length);
#elif KNOWN
        Console.WriteLine(typeof(Outer).Assembly.GetCustomAttribute<ChooseAttribute>() != null);
#elif META
        Console.WriteLine(Read.Probe(typeof(Outer).Assembly));
#elif DIRECT
        Console.WriteLine(new Outer.Selected().GetType().Name);
#elif MEMBER
        Console.WriteLine(Read.Member(typeof(Program)) != null);
#else
        Console.WriteLine(0);
#endif
    }
}
'@
'<linker><assembly fullname="First" preserve="nothing"><type fullname="Unrelated" preserve="nothing"><method name=".ctor" /></type></assembly></linker>' |
    Set-Content -LiteralPath "$Out/root.xml"

# Resolve definition tokens in each input with SRM. Never assume a compiler row order.
function Get-Constructors([string] $Assembly, [string] $Source) {
    $pe = [PEReader]::new([IO.File]::OpenRead("$Source/$Assembly.dll"))
    try {
        $reader = [PEReaderExtensions]::GetMetadataReader($pe)
        foreach ($typeHandle in $reader.TypeDefinitions) {
            $type = $reader.GetTypeDefinition($typeHandle)
            foreach ($methodHandle in $type.GetMethods()) {
                $method = $reader.GetMethodDefinition($methodHandle)
                if ($reader.GetString($method.Name) -cne '.ctor') { continue }
                $sig = $reader.GetBlobReader($method.Signature)
                $null = $sig.ReadSignatureHeader()
                $name = "$Assembly/$($reader.GetString($type.Name))/$($sig.ReadCompressedInteger())"
                $token = [MetadataTokens]::GetToken([EntityHandle]$methodHandle).ToString('x8')
                $ctors.Add("$Assembly/$token", $name)
            }
        }
    } finally { $pe.Dispose() }
}

$first = 'First/Selected/0','First/ByProperty/0','First/ByField/0','First/StringParameter/0','First/ByName/0','Secondary/Forwarded/0'
$all = $first + 'Secondary/Second/0','Secondary/ByName/0'
foreach ($mode in 'SELECT','MANY','KNOWN','META','DIRECT','MEMBER','NONE','ROOT') {
    $dir = "$Out/run-$mode"
    $inputDir = "$dir/managed"
    & dotnet build "$Out/Sample/Sample.csproj" -m:1 -p:NuGetAudit=false "-p:DefineConstants=$mode" -c Release -o $inputDir --nologo *> "$Out/$mode.log"
    if ($LASTEXITCODE) { throw "Build failed for $mode." }
    $ctors = @{}
    Get-Constructors First $inputDir
    Get-Constructors Secondary $inputDir
    $cliArgs = @("$inputDir/Sample.dll",'-o',"$dir/trim",'--token-map',"$dir/map.tsv")
    foreach ($ref in 'First','Secondary','Tags','Facade') { $cliArgs += '-r',"$inputDir/$ref.dll" }
    if ($mode -eq 'ROOT') { $cliArgs += '--link-xml',"$Out/root.xml" }
    & dotnet $Tool @cliArgs *> "$dir/trim.log"
    if ($LASTEXITCODE) { throw "Trim failed for $mode." }
    $expected = @(switch ($mode) {
        'SELECT' { $all }
        'MANY' { $all }
        'KNOWN' { $first }
        'DIRECT' { 'First/Selected/0' }
        'ROOT' { 'First/Unrelated/0' }
    })
    $seen = 0
    foreach ($row in (Import-Csv -LiteralPath "$dir/map.tsv" -Delimiter ([char]9))) {
        $name = $ctors["$($row.assembly)/$($row.inputToken)"]
        if (!$name) { continue }
        $seen++
        if (($row.action -ceq 'kept') -ne ($name -cin $expected) -or $row.action -ceq 'copied') {
            throw "Unexpected $mode $name action $($row.action)"
        }
    }
    if ($seen -ne $ctors.Count -or $seen -ne 10) { throw "Incomplete constructor map for $mode." }
    Write-Output "PASS $mode selected $($expected.Count) of $seen constructors"

    # ROOT exercises the standalone trimmer's descriptor, outside the Wind CLI.
    if (!$WindTool -or $mode -eq 'ROOT') { continue }
    foreach ($trim in 'default','untrimmed') {
        $report = "$dir/$trim"
        $argsList = @("$inputDir/Sample.dll",'--check','--closure','--report',$report,'--jobs','1')
        foreach ($ref in 'First','Secondary','Tags','Facade') { $argsList += '-r',"$inputDir/$ref.dll" }
        if ($trim -eq 'untrimmed') { $argsList += '--no-ildiet' }
        & dotnet $WindTool @argsList *> "$dir/$trim.log"
        if ($LASTEXITCODE) { throw "Static analysis failed for $mode $trim." }
        $closure = "$report/closure"
        $modules = @{}
        foreach ($row in (Import-Csv "$closure/modules.tsv" -Delimiter ([char]9))) {
            if ($row.assembly -in 'First','Secondary') { $modules[$row.id] = $row.assembly }
        }
        if ($modules.Count -ne 2) { throw 'Missing provider modules.' }
        $mapping = @{}
        if ($trim -eq 'default') {
            foreach ($line in [IO.File]::ReadLines("$closure/tokens.tsv")) {
                if ($line -cnotmatch '^(First|Secondary)\t') { continue }
                $r = $line.Split([char]9)
                if ($r[3] -eq 'MethodDef' -and $r[6] -ne 'removed') {
                    $mapping.Add("$($r[0])/$($r[5])", "$($r[0])/$($r[4])")
                }
            }
        }
        $actual = [Collections.Generic.HashSet[string]]::new()
        foreach ($row in (Import-Csv "$closure/methods.tsv" -Delimiter ([char]9))) {
            if ($row.reachable -ne '1' -or $row.name -ne '.ctor' -or !$modules.ContainsKey($row.module)) { continue }
            $key = "$($modules[$row.module])/$($row.token)"
            if ($trim -eq 'default') { $key = $mapping[$key] }
            if (!$key -or !$ctors.ContainsKey($key) -or $row.body -ne '1') { throw "Invalid constructor in $mode." }
            $null = $actual.Add($ctors[$key])
        }
        if (!$actual.SetEquals([string[]]$expected)) {
            throw "Unexpected executable constructors for $mode $trim ($($actual -join ', '))."
        }
        Write-Output "PASS $mode $trim activated $($actual.Count) constructors"
    }
}
