#requires -Version 7.2
using namespace System.Reflection.Metadata
using namespace System.Reflection.Metadata.Ecma335
using namespace System.Reflection.PortableExecutable

# Run against a built ILDiet.dll. Only writes to the new scratch directory.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Tool, [Parameter(Mandatory)][string] $Out)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Choose an unused output path.' }
New-Item -ItemType Directory -Path "$Out/input" | Out-Null
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath "$Out/input/Probe.csproj"
@'
using System;
class Dropped {
    public int Field;
    public int Item => Field;
    public Dropped(int value) => Field = value;
    public event Action Changed { add {} remove {} }
    public class Nested<T> { public static T Copy(T value) => value; }
}
class Container {
    class Unused<T> { public static T Copy(T value) => value; }
    public class Value<T> {
        public T Field;
        public T Item { get => Field; set => Field = value; }
        public event Action Updated { add {} remove {} }
        public static T Get(T value) => value;
        public static int Get(int value) => value + 1;
    }
}
class Listed {
    public static int Inspect(int value) => value + 3;
    public static int Inspect(string value) => value.Length;
}
class Program {
    static void Main() {
        var item = new Container.Value<string> { Item = "test" };
        item.Updated += Done;
        item.Updated -= Done;
        Console.WriteLine(Container.Value<string>.Get(item.Item));
        Console.WriteLine(Container.Value<string>.Get(4));
        Console.WriteLine(typeof(Listed).GetMethods().Length);
    }
    static void Done() {}
}
'@ | Set-Content -LiteralPath "$Out/input/Program.cs"
& dotnet build "$Out/input" -c Release -o "$Out/managed" -m:1 -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Cannot build token fixture.' }
$dll = "$Out/managed/Probe.dll"

# Cross-check actual input/output rows and stub IL independently of Cecil.
function Read-Rows([string] $Path) {
    $pe = [PEReader]::new([IO.File]::OpenRead($Path))
    try {
        $r = [PEReaderExtensions]::GetMetadataReader($pe)
        $rows = @{}
        function Add-Row($Handle, $Kind, $Name, $Stub = $false) {
            $id = [MetadataTokens]::GetToken([EntityHandle]$Handle).ToString('x8')
            $rows.Add($id, @{ Kind=$Kind; Name="$owner/$Name"; Stub=$Stub })
        }
        foreach ($h in $r.TypeDefinitions) {
            $type = $r.GetTypeDefinition($h)
            $owner = $r.GetString($type.Name)
            Add-Row $h TypeDef ''
            foreach ($x in $type.GetFields()) { Add-Row $x Field $r.GetString($r.GetFieldDefinition($x).Name) }
            foreach ($x in $type.GetEvents()) { Add-Row $x Event $r.GetString($r.GetEventDefinition($x).Name) }
            foreach ($x in $type.GetProperties()) { Add-Row $x Property $r.GetString($r.GetPropertyDefinition($x).Name) }
            foreach ($x in $type.GetMethods()) {
                $m = $r.GetMethodDefinition($x)
                $name = $r.GetString($m.Name)
                # Overload signatures here only mention primitives and generic parameters.
                if ($name -in 'Inspect','Get') { $name += [Convert]::ToHexString($r.GetBlobBytes($m.Signature)) }
                $il = [PEReaderExtensions]::GetMethodBody($pe, $m.RelativeVirtualAddress).GetILBytes()
                Add-Row $x MethodDef $name ([Convert]::ToHexString($il) -eq '2054444C4926147A')
            }
        }
        return @{ Rows=$rows; Mvid=$r.GetGuid($r.GetModuleDefinition().Mvid).ToString('D') }
    } finally { $pe.Dispose() }
}

function Test-Map([string] $Folder, [switch] $Copied) {
    [xml]$manifest = Get-Content -Raw -LiteralPath "$Out/$Folder/ildiet-result.xml"
    $inputRows = Read-Rows $dll
    $outputRows = Read-Rows $manifest.ildietResult.input
    $changed = @{}
    $removed = @{}
    $stubs = 0
    foreach ($row in (Import-Csv -LiteralPath "$Out/$Folder.tsv" -Delimiter ([char]9))) {
        $from = $inputRows.Rows[$row.inputToken]
        if (!$from -or $row.assembly -cne 'Probe' -or $row.inputMvid -cne $inputRows.Mvid -or
            $row.outputMvid -cne $outputRows.Mvid -or $row.kind -cne $from.Kind) { throw 'Wrong source row.' }
        $inputRows.Rows.Remove($row.inputToken)
        if (!$Copied -and $row.action -ceq 'removed' -and $row.outputToken -ceq '00000000') {
            $removed[$from.Kind] = 1
            continue
        }
        $to = $outputRows.Rows[$row.outputToken]
        $expected = if ($Copied) { 'copied' } elseif ($to.Stub) { $stubs++; 'stub' } else { 'kept' }
        if (!$to -or $from.Name -cne $to.Name -or $from.Kind -cne $to.Kind -or $row.action -cne $expected) {
            throw "Wrong target for $($from.Name)"
        }
        $outputRows.Rows.Remove($row.outputToken)
        if ($row.inputToken -cne $row.outputToken) { $changed[$from.Kind] = 1 }
    }
    if ($inputRows.Rows.Count -or $outputRows.Rows.Count) { throw 'Incomplete token coverage.' }
    if ($Copied) {
        if ($changed.Count -or $inputRows.Mvid -cne $outputRows.Mvid) { throw 'Unexpected copy remap.' }
    } elseif ($changed.Count -ne 5 -or $removed.Count -ne 5 -or $stubs -lt 2 -or
              $stubs -ne [int]$manifest.ildietResult.counters.'methods.stub') { throw 'Insufficient test coverage.' }
}

& dotnet $Tool $dll -o "$Out/plain"
if ($LASTEXITCODE) { throw 'Baseline failed.' }
& dotnet $Tool $dll -o "$Out/direct" --token-map "$Out/direct.tsv"
if ($LASTEXITCODE) { throw 'Direct mode failed.' }
Test-Map direct
[xml]$plain = Get-Content -Raw -LiteralPath "$Out/plain/ildiet-result.xml"
[xml]$direct = Get-Content -Raw -LiteralPath "$Out/direct/ildiet-result.xml"
if ((Get-FileHash -LiteralPath $plain.ildietResult.input).Hash -ne
    (Get-FileHash -LiteralPath $direct.ildietResult.input).Hash) { throw 'Diagnostics changed the output.' }

$inputName = [Security.SecurityElement]::Escape($dll)
$resultName = [Security.SecurityElement]::Escape("$Out/copy")
"<ildiet version=""2"" input=""$inputName"" output=""$resultName"" copyAll=""true"" />" |
    Set-Content -LiteralPath "$Out/request.xml"
& dotnet $Tool --request "$Out/request.xml" --token-map "$Out/copy.tsv" --result "$Out/result.xml"
if ($LASTEXITCODE) { throw 'Request mode failed.' }
Test-Map copy -Copied

foreach ($invalid in "$Out/direct.tsv","$Out/direct/invalid.tsv","$Out/input/Probe.csproj") {
    & dotnet $Tool $dll -o "$Out/direct" --token-map $invalid *> $null
    if (!$LASTEXITCODE) { throw 'Unsafe token map path accepted.' }
}
Test-Map direct
Write-Output 'PASS rewritten, stubbed, removed and copied definitions with a verified token map.'
