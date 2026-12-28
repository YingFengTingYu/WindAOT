#requires -Version 7.2
using namespace System.Reflection.Metadata
using namespace System.Reflection.Metadata.Ecma335
using namespace System.Reflection.PortableExecutable

# Exercise the original application, extra backend roots and replay of the same
# graph. Only the replay is compiled natively. -ExportOnly skips the C++ tools.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][string] $IlcScanner,
    [Parameter(Mandatory)][string] $Out,
    [string] $RuntimeExport,
    [ValidateRange(1,32)][int] $Jobs = 2,
    [switch] $ExportOnly
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version Latest
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Run this test from a Windows x64 PowerShell.'
}
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$IlcScanner = (Resolve-Path -LiteralPath $IlcScanner).ProviderPath
if ($RuntimeExport) { $RuntimeExport = (Resolve-Path -LiteralPath $RuntimeExport).ProviderPath }
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Choose a fresh output directory.' }
$null = New-Item -ItemType Directory -Path $Out

function Invoke-Stage([string] $Name, [string] $File, [string[]] $Options, [switch] $ExpectFailure) {
    $log = "$Out/$Name.log"
    & $File @Options *> $log
    if ($ExpectFailure) {
        if ($LASTEXITCODE -ne 2) { throw "$Name did not reject the invalid input. See $log" }
    } elseif ($LASTEXITCODE) {
        Get-Content -LiteralPath $log -Tail 8 | ForEach-Object { Write-Host $_ }
        throw "$Name exited with $LASTEXITCODE. See $log"
    }
}

function Get-Digest([string] $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Read-Json([string] $Path) { Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json }
function Read-Table([string] $Path) { Import-Csv -LiteralPath $Path -Delimiter ([char]9) }
function Assert-Set([string] $What, [string[]] $Expected, [string[]] $Actual) {
    $left = [Collections.Generic.HashSet[string]]::new([string[]]@($Expected), [StringComparer]::Ordinal)
    $right = [Collections.Generic.HashSet[string]]::new([string[]]@($Actual), [StringComparer]::Ordinal)
    if (!$left.SetEquals($right)) {
        $onlyLeft = @($left | Where-Object { !$right.Contains($_) })
        $onlyRight = @($right | Where-Object { !$left.Contains($_) })
        throw "$What differs. Missing [$($onlyLeft -join ', ')] extra [$($onlyRight -join ', ')]"
    }
}

# Read definition tokens from the actual input. No RID is stable across rebuilds.
function Get-Fixture([string] $Path) {
    $pe = [PEReader]::new([IO.File]::OpenRead($Path))
    try {
        $r = [PEReaderExtensions]::GetMetadataReader($pe)
        $name = $r.GetString($r.GetAssemblyDefinition().Name)
        if ($name -cne 'ClosureCases') { throw 'Unexpected fixture identity.' }
        $ids = @{}
        $methods = @{}
        foreach ($h in $r.TypeDefinitions) {
            $t = $r.GetTypeDefinition($h)
            $type = $r.GetString($t.Name)
            $ids.Add($type, [MetadataTokens]::GetToken([EntityHandle] $h).ToString('x8'))
            foreach ($handle in $t.GetMethods()) {
                $m = $r.GetMethodDefinition($handle)
                $token = [MetadataTokens]::GetToken([EntityHandle] $handle).ToString('x8')
                $method = $r.GetString($m.Name)
                $methods.Add($token, $method)
                $key = "$type.$method"
                if ($key -ceq 'Samples.Select') {
                    # The three overloads take one primitive argument.
                    $sig = $r.GetBlobReader($m.Signature)
                    $null = $sig.ReadSignatureHeader()
                    if ($sig.ReadCompressedInteger() -ne 1) { throw 'Unexpected Select signature.' }
                    $null = $sig.ReadSignatureTypeCode()
                    $key += '.' + $sig.ReadSignatureTypeCode().ToString()
                }
                $ids.Add($key, $token)
            }
        }
        foreach ($key in 'Catalog.Listed','Service.InvokeOnly','Program.Main','Samples.Select.Int64',
                'Visitor.Visit','Inner`1.Visit','Dormant','Dormant..ctor','Dormant.Visit','NameOnly.Unused',
                'Unreachable','Unreachable.Never') {
            if (!$ids.ContainsKey($key)) { throw "Fixture is missing $key" }
        }
        return @{ Name=$name; Mvid=$r.GetGuid($r.GetModuleDefinition().Mvid).ToString('D')
                  Hash=Get-Digest $Path; Ids=$ids; Methods=$methods }
    } finally { $pe.Dispose() }
}

function Write-BackendRoots($Fixture, [string] $Path) {
    $columns = 'assembly','mvid','sha256','token','role','reason'
    $ids = $Fixture.Ids
    $requests = @(
        @($ids['Unreachable.Never'], 'body', 'CppHelper'),
        @($ids['Dormant'], 'constructed', 'CppLayout'),
        @($ids['NameOnly.Unused'], 'reflectable-method', 'CppReflection'),
        @($ids['Unreachable'], 'reflectable-type', 'CppReflection'),
        @($ids['Dormant..ctor'], 'reflectable-method', 'CppActivation')
    )
    $lines = @($columns -join [char]9)
    foreach ($entry in $requests) {
        $lines += (@($Fixture.Name, $Fixture.Mvid, $Fixture.Hash) + $entry) -join [char]9
    }
    [IO.File]::WriteAllLines($Path, $lines, [Text.UTF8Encoding]::new($false))
}

# Only materialize the sample's rows. Framework rows come from a different
# NativeAOT pack and their MethodDef tokens cannot index the backend's CoreLib.
function Select-Rows([string] $Path, [string] $Match) {
    $first = [IO.File]::ReadLines($Path) | Select-Object -First 1
    @($first) + @(Select-String -LiteralPath $Path -SimpleMatch -CaseSensitive -Pattern $Match |
        ForEach-Object Line) | ConvertFrom-Csv -Delimiter ([char]9)
}

function Read-Scan([string] $Path, $Fixture, [string] $Roots) {
    $scan = Read-Json "$Path/scan.json"
    if ($scan.schema -ne 1 -or $scan.stage -cne 'scan' -or $scan.targetOS -ne 'Windows' -or
        $scan.targetArchitecture -ne 'X64' -or $scan.features.'System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported') {
        throw "Unexpected scanner profile in $Path"
    }
    foreach ($leaf in 'scan.inputs.tsv','scan.ids.tsv','scan.edges.tsv','scan.roots.tsv') {
        if ((Get-Digest "$Path/$leaf") -cne $scan.files.$leaf.sha256) { throw "Stale $leaf" }
    }
    $image = @(Read-Table "$Path/scan.inputs.tsv" | Where-Object role -eq input)
    if ($image.Count -ne 1 -or $image[0].assembly -cne $Fixture.Name -or
        $image[0].mvid -cne $Fixture.Mvid -or $image[0].sha256 -cne $Fixture.Hash) {
        throw 'The scanner did not read the original fixture.'
    }
    $nodes = @{}
    $items = @(Select-Rows "$Path/scan.ids.tsv" ("{0}{1}{0}" -f [char]9, $Fixture.Name))
    foreach ($item in $items) {
        if ($item.mvid -cne $Fixture.Mvid) { throw "Unexpected MVID on scanner node $($item.id)" }
        if (!$item.token) { continue }
        if ($item.token.StartsWith('06') -and $Fixture.Methods[$item.token] -cne $item.name) {
            throw "Unexpected method at input token $($item.token)"
        }
        $nodes.Add($item.id, $item)
    }
    $hash = if ($scan.PSObject.Properties['backendRootsSha256']) { $scan.backendRootsSha256 }
    if ($Roots) {
        if ($hash -cne (Get-Digest $Roots)) { throw 'Scanner ignored the extra root file.' }
        $reasons = @{}
        foreach ($entry in Read-Table "$Path/scan.roots.tsv") { $reasons[$entry.reason] = $entry.id }
        $edges = @(Select-Rows "$Path/scan.edges.tsv" 'WindAOT Cpp')
        foreach ($entry in Read-Table $Roots) {
            $reason = "WindAOT $($entry.reason) $($entry.role) $($entry.assembly)!$($entry.token)"
            $hit = @($edges | Where-Object {
                $_.source -eq $reasons[$reason] -and !$_.source2 -and $_.reason -ceq $reason -and
                $nodes[$_.target].token -ceq $entry.token -and $nodes[$_.target].role -ceq $entry.role
            })
            if ($hit.Count -ne 1) { throw "Missing scanner edge for $reason" }
        }
    } elseif ($hash) { throw 'Unexpected baseline backend roots.' }

    $ids = $Fixture.Ids
    $targets = @($ids['Catalog.Listed'], $ids['Service.InvokeOnly'], $ids['Program.Main'])
    if ($Roots) { $targets += @($ids['NameOnly.Unused'], $ids['Dormant..ctor']) }
    $reflected = @($nodes.Values | Where-Object role -eq 'reflectable-method')
    Assert-Set 'ILC reflection roots' $targets $reflected.token
    $body = @($nodes.Values | Where-Object role -eq 'body')
    if ($ids['Samples.Select.Int64'] -in $body.token -or
        [bool]$Roots -ne ($ids['Unreachable.Never'] -in $body.token) -or
        [bool]$Roots -ne ($ids['Dormant.Visit'] -in $body.token)) { throw 'Unexpected ILC body selection.' }
    $receivers = @($nodes.Values | Where-Object {
        $_.role -eq 'constructed' -and $_.token -in $ids['Inner`1'], $ids['Dormant'] -and !$_.owner.Contains('__Canon')
    })
    $gvms = @($nodes.Values | Where-Object role -eq 'gvm-implementation')
    if ($receivers.Count -ne (4 + [int][bool]$Roots) -or $gvms.Count -ne (6 + 2 * [int][bool]$Roots)) {
        throw 'The scan did not exercise reference sharing and distinct value-type slots.'
    }
    return @{
        Scan = $scan; BackendHash = $hash; Nodes = $nodes; Reflection = $targets; Receivers = $receivers.owner
        Bodies = @($body | ForEach-Object { "$($_.token)|$($_.owner)|$($_.arguments)" })
        Implementations = @($gvms | ForEach-Object { "$($_.token)|$($_.owner)|$($_.arguments)" })
    }
}

function Read-Project([string] $Path, $Fixture, $Graph) {
    $outcome = Read-Json "$Path/windaot.json"
    $dir = "$Path/generated/closure"
    $report = Read-Json "$dir/ilc.json"
    $images = @(Read-Table "$dir/modules.tsv")
    $module = $images[0]
    if ($outcome.frontend -cne 'ilc' -or $outcome.reflectionTrimLevel -cne 'ilc' -or
        $outcome.ilDiet -or $outcome.interpreter -or $outcome.standard -cne 'c++11' -or
        $outcome.platform -cne 'windows' -or $outcome.target -cne 'x64' -or
        $outcome.assemblies.Count -ne 1 -or $outcome.assemblies[0].Sha256 -ne $Fixture.Hash -or
        $outcome.assemblies[0].Mvid -ne $Fixture.Mvid -or $module.assembly -cne $Fixture.Name -or
        $module.mvid -cne $Fixture.Mvid -or $module.sha256 -ne $Fixture.Hash -or
        @( $images | Where-Object diet -ne '0' ).Count -or (Test-Path -LiteralPath "$dir/tokens.tsv")) {
        throw "Expected the original application and no ILDiet rewrite in $Path"
    }
    if (!$report.originalTokens -or $report.ilDiet -or $report.applicationModules -ne 1 -or
        $report.runtime -ne $Graph.Scan.runtime -or $report.tracking -ne $Graph.Scan.tracking -or
        $report.backendRootsSha256 -ne $Graph.BackendHash -or
        $report.nodeCount -ne $Graph.Scan.files.'scan.ids.tsv'.rows -or
        $report.rootCount -ne $Graph.Scan.files.'scan.roots.tsv'.rows -or
        $report.edgeCount -ne $Graph.Scan.files.'scan.edges.tsv'.rows -or
        $report.reflectionMethods -ne $Graph.Reflection.Count) {
        throw "Wrong ILC summary in $Path"
    }

    $types = @{}
    $methods = @{}
    foreach ($t in Read-Table "$dir/types.tsv") {
        if ($t.module -eq $module.id) { $types.Add($t.id, $t) }
    }
    foreach ($m in Read-Table "$dir/methods.tsv") {
        if ($m.module -eq $module.id) { $methods.Add($m.id, $m) }
    }
    $entries = @{}
    foreach ($b in Read-Table "$dir/bodies.tsv") { $entries[$b.method] = $b.symbol }
    $logical = @{}
    $projections = @{}
    foreach ($m in $methods.Values) {
        # A closed body can forward to a canonical entry. The backend's own
        # width placeholders are not additional source methods.
        if ($m.hasIL -ne '1' -or $m.reachable -ne '1' -or $m.synthetic -ne '0' -or $m.canonical -ne '0') { continue }
        if (!$entries.ContainsKey($m.entry) -or $Fixture.Methods[$m.token] -cne $m.name) {
            throw "Missing native body or invalid original token for $($m.name)"
        }
        $owner = $types[$m.owner]
        $logical.Add($m.id, "$($m.token)|$($owner.owner)|$($m.arguments)")
        $projections.Add($m.id, "$($m.token)|$($owner.projectedOwner)|$($m.projectedArguments)")
    }
    Assert-Set 'Application projections' $Graph.Bodies $projections.Values

    $decisions = @(Read-Table "$dir/ilc-methods.tsv")
    $counts = @{ exact=0; canonical=0; backend=0 }
    $audit = foreach ($row in $decisions) {
        if ($row.module -ne $module.id -or $row.mvid -cne $Fixture.Mvid -or !$counts.ContainsKey($row.role)) {
            throw "Invalid application admission for $($row.method)"
        }
        $counts[$row.role]++
        $node = $Graph.Nodes[$row.node]
        if ($row.role -eq 'backend') {
            # The explicit backend demands in this fixture pass through ILC;
            # they must have a real graph node after the second scan.
            throw "Unaccounted backend admission $($row.method) via $($row.origin)"
        }
        if (!$node -or $node.token -cne $row.token -or
            ($node.role -notin 'body','gvm-implementation' -and !($node.role -eq 'shadow' -and $node.flags -eq 'concrete'))) {
            throw "Wrong scanner authorization for $($row.method)"
        }
        $shared = $node.owner.Contains('System.__Canon') -or $node.arguments.Contains('System.__Canon')
        if ($shared -ne ($row.role -eq 'canonical')) { throw "Wrong generic authorization for $($row.method)" }
        "$($row.token)|$($row.method)|$($row.role)|$($row.node)"
    }
    if (!$counts.exact -or !$counts.canonical -or $report.exact -ne $counts.exact -or
        $report.canonical -ne $counts.canonical -or $report.backend -ne $counts.backend -or
        $decisions.Count -ne $logical.Count) { throw 'Inconsistent ILC admission ledger.' }

    $invokable = foreach ($row in Read-Table "$dir/members.tsv") {
        if ($row.module -eq $module.id -and $row.token -in $Graph.Reflection -and
            $row.direct -eq '1' -and $row.invoke -eq '1' -and $row.flags -ne 'diagnostic' -and
            $logical.ContainsKey($row.method) -and $methods[$row.method].token -ceq $row.token) { $row.token }
    }
    Assert-Set 'Callable reflection entries' $Graph.Reflection $invokable
    if (@($types.Values | Where-Object { $_.token -eq $Fixture.Ids['NameOnly'] -and $_.constructed -eq '1' }).Count) {
        throw 'Type metadata alone must not imply an allocation.'
    }

    $gvm = @{}
    foreach ($call in Read-Table "$dir/dispatch.tsv") {
        if ($call.kind -ne 'gvm-class' -or !$methods.ContainsKey($call.slot)) { continue }
        $slot = $methods[$call.slot]
        if ($slot.token -ne $Fixture.Ids['Visitor.Visit']) { continue }
        $target = $methods[$call.target]
        $receiver = $types[$call.receiver]
        if (!$logical.ContainsKey($call.target) -or $receiver.constructed -ne '1' -or
            $target.owner -cne $call.receiver -or $target.arguments -cne $slot.arguments) {
            throw "Invalid GVM target at slot $($call.slot), receiver $($call.receiver)"
        }
        $gvm.Add("$($receiver.owner)|$($slot.arguments)", $projections[$call.target])
    }
    # Four concrete owners, plus Dormant after the constructor root. String
    # and Object share an ILC projection while their runtime identities differ.
    $pairs = foreach ($receiver in $Graph.Receivers) {
        foreach ($type in [int],[string],[object]) { "$receiver|[$($type.Assembly.GetName().Name)]$($type.FullName)" }
    }
    Assert-Set 'Concrete GVM dispatch' $pairs $gvm.Keys
    Assert-Set 'Canonical GVM bodies' $Graph.Implementations $gvm.Values
    return @{
        Logical=$logical.Values; Audit=$audit; Dispatch=$gvm.Keys
        Summary=[ordered]@{ exact=$counts.exact; canonical=$counts.canonical; backend=$counts.backend
            concreteMethods=$logical.Count; projections=$Graph.Bodies.Count; invocationRoots=$Graph.Reflection.Count
            dispatchPairs=$gvm.Count; gvmProjections=$Graph.Implementations.Count }
    }
}

$null = New-Item -ItemType Directory -Path "$Out/source"
foreach ($leaf in 'ClosureCases.csproj','Program.cs') {
    Copy-Item -LiteralPath "$PSScriptRoot/ClosureCases/$leaf" -Destination "$Out/source/$leaf"
}
Invoke-Stage build dotnet @('build',"$Out/source/ClosureCases.csproj",'-c','Release','-m:1','-nr:false',
    '-p:NuGetAudit=false','-p:UseSharedCompilation=false',"-p:ArtifactsPath=$Out/artifacts",'-o',"$Out/managed")
$dll = "$Out/managed/ClosureCases.dll"
$fixture = Get-Fixture $dll
Invoke-Stage managed dotnet @($dll)
$roots = "$Out/backend.tsv"
Write-BackendRoots $fixture $roots

$options = @($Tool,$dll,'--platform','windows','--target','x64','--jobs',"$Jobs",'--closure')
$scanOptions = @('--ilc-scanner',$IlcScanner,'--save-ilc-graph')
Invoke-Stage baseline dotnet ($options + $scanOptions + @("$Out/base-graph",'-o',"$Out/base"))
$ordinary = Read-Scan "$Out/base-graph" $fixture ''
$base = Read-Project "$Out/base" $fixture $ordinary
Invoke-Stage expanded dotnet ($options + $scanOptions + @("$Out/graph",'--ilc-backend-roots',$roots,'-o',"$Out/expanded"))
$graph = Read-Scan "$Out/graph" $fixture $roots
$expanded = Read-Project "$Out/expanded" $fixture $graph

# Append one byte outside the metadata of a separate copy. Its MVID and
# definition tokens are unchanged. A verifier checking only those would pass.
$null = New-Item -ItemType Directory -Path "$Out/changed"
$changed = "$Out/changed/ClosureCases.dll"
Copy-Item -LiteralPath $dll -Destination $changed
$stream = [IO.File]::Open($changed, [IO.FileMode]::Append, [IO.FileAccess]::Write)
try { $stream.WriteByte(0) } finally { $stream.Dispose() }
$stale = Get-Fixture $changed
if ($stale.Mvid -ne $fixture.Mvid -or $stale.Hash -eq $fixture.Hash) { throw 'Invalid mismatch control.' }
Invoke-Stage mismatch dotnet @($Tool,$changed,'--platform','windows','--target','x64','--ilc-graph',"$Out/graph",
    '--check','--report',"$Out/rejected") -ExpectFailure
if ((Test-Path -LiteralPath "$Out/rejected") -or
    !(Select-String -LiteralPath "$Out/mismatch.log" -SimpleMatch 'Unmatched or duplicate application input' -Quiet)) {
    throw 'Expected an ILC input hash rejection before publication.'
}
if ((Get-Digest $dll) -ne $fixture.Hash) { throw 'The managed fixture changed.' }

Invoke-Stage replay dotnet ($options + @('--ilc-graph',"$Out/graph",'-o',"$Out/replay"))
$replay = Read-Project "$Out/replay" $fixture $graph
foreach ($key in 'Logical','Audit','Dispatch') {
    Assert-Set "Replay $key" $expanded[$key] $replay[$key]
}

if (!$ExportOnly) {
    $cmakeArgs = @('-S',"$Out/replay",'-B',"$Out/native",'-G','Ninja','-DCMAKE_BUILD_TYPE=Release',
        '-DCMAKE_CXX_STANDARD=11','-DFETCHCONTENT_FULLY_DISCONNECTED=ON')
    if ($RuntimeExport) { $cmakeArgs += "-DDN2CPP_RUNTIME_EXPORT=$RuntimeExport" }
    Invoke-Stage configure cmake $cmakeArgs
    Invoke-Stage compile cmake @('--build',"$Out/native",'--target','app','--parallel',"$Jobs")
    Invoke-Stage run "$Out/native/bin/ClosureCases.exe" @()
    $expected = [IO.File]::ReadAllLines("$Out/managed.log")
    if (!$expected.Count -or ($expected -join [char]10) -cne ([IO.File]::ReadAllLines("$Out/run.log") -join [char]10)) {
        throw 'Replay output differs from CoreCLR.'
    }
}
[ordered]@{
    schema=1; assembly=$fixture.Name; mvid=$fixture.Mvid; sha256=$fixture.Hash; runtime=$graph.Scan.runtime
    baseline=$base.Summary; expanded=$expanded.Summary; replay=$replay.Summary
    mismatchedImageRejected=$true; nativeCompared=!$ExportOnly
} | ConvertTo-Json -Depth 4 | Out-File -LiteralPath "$Out/ilc-validation.json" -Encoding utf8NoBOM -NoClobber
Write-Host "PASS ILC scan and replay. Native output compared: $(!$ExportOnly)"
