#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tool,
    [Parameter(Mandatory)][string] $Out,
    [string] $RuntimeExport,
    [switch] $BuildNative
)
$ErrorActionPreference = 'Stop'
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Choose a new output directory: $Out" }
$null = New-Item -ItemType Directory -Path $Out

function Invoke-WindCheck([string] $Name, [string[]] $Arguments, [int] $Code = 0) {
    $log = Join-Path $Out "$Name.log"
    & dotnet $Tool @Arguments *> $log
    if ($LASTEXITCODE -ne $Code) {
        Get-Content -LiteralPath $log -Tail 12
        throw "$Name expected exit $Code, observed $LASTEXITCODE"
    }
    if (Select-String -LiteralPath $log -SimpleMatch '.windaot-') { throw "$Name printed a private staging path." }
}

& dotnet run --project "$PSScriptRoot/ILDecoding" -c Release -p:NuGetAudit=false *> "$Out/il-decoding.log"
if ($LASTEXITCODE) {
    Get-Content -LiteralPath "$Out/il-decoding.log" -Tail 10
    throw 'IL decoding checks failed.'
}
Get-Content -LiteralPath "$Out/il-decoding.log" -Tail 1

foreach ($project in 'Portability','UnmanagedReturn','AccessorMismatch','NativeTextMismatch','ExplicitLayoutMismatch','DispatchReachability','DispatchFamilies','GenericOwners',
    'ReflectionCaches','ReflectionFlows','MethodAttributes','ReflectedSZ','ReflectedVariants','FactoryArguments','ArrayArguments',
    'TypeGuards','ObjectTypeHandles','DeadExceptionRegions','TaskContracts','ValueTaskContexts','AppContextStore',
    'NamedAttributes','ReadOnlyDispatch','ForwardedMethods','DependencyAssets') {
    & dotnet build "$PSScriptRoot/$project" -c Release -m:1 -p:NuGetAudit=false -o "$Out/$project" *> "$Out/$project.log"
    if ($LASTEXITCODE) { throw "Cannot build $project." }
}
$dll = "$Out/Portability/Portability.dll"
$bad = "$Out/UnmanagedReturn/UnmanagedReturn.dll"
$before = (Get-FileHash -LiteralPath $dll).Hash
Invoke-WindCheck 'check' @($dll,'--check','--report',"$Out/check")
foreach ($size in '0','-1','2097152','abc') {
    Invoke-WindCheck "unit-invalid-$size" @($dll,'--cpp-unit-kib',$size,'-o',"$Out/bad-unit") 2
}
if (Test-Path -LiteralPath "$Out/bad-unit") { throw 'Invalid unit size created a project.' }
Invoke-WindCheck 'reject' @($bad,'--check','--report',"$Out/rejected") 1
$success = Get-Content -Raw -LiteralPath "$Out/check/summary.json" | ConvertFrom-Json
$failure = Get-Content -Raw -LiteralPath "$Out/rejected/summary.json" | ConvertFrom-Json
if (!$success.passedStaticAnalysis -or $failure.passedStaticAnalysis -ne $false -or
    $success.inputs[0].sha256 -ne $before -or
    ($success.modules | Measure-Object -Property successfulBodies -Sum).Sum -ne [int]$success.measurement.successfulBodyCount) {
    throw 'Inspection summary does not match the input or body census.'
}
if (!(Test-Path "$Out/check/s0-bodies.tsv") -or
    !(Select-String -Path "$Out/rejected/s0-gaps.tsv" -SimpleMatch 'GetObject')) { throw 'Missing report evidence.' }
Invoke-WindCheck 'no-output' @($bad,'--check') 1
Invoke-WindCheck 'signature' @("$Out/AccessorMismatch/AccessorMismatch.dll",'--check','--report',"$Out/signature") 1
foreach ($part in 'WrongResult','WrongArgument','WrongStatic','WrongConstructor','WrongField','WrongOwner',
        'CopyReceiver','WrongValueField','ByRefClass') {
    if (!(Select-String -LiteralPath "$Out/signature/s0-gaps.tsv" -SimpleMatch -Pattern $part)) { throw "Missed $part" }
}
$missingOverride = "$Out/MissingOverride"
& dotnet build "$PSScriptRoot/ILStack/MissingOverride" -c Release -m:1 -p:NuGetAudit=false -o $missingOverride *> "$Out/missing-override.log"
if ($LASTEXITCODE) { throw 'Cannot build the external override probe.' }
Invoke-WindCheck 'missing-body' @("$missingOverride/MissingOverride.dll",'--check','--report',"$Out/missing-body") 1
if (!(Select-String -LiteralPath "$Out/missing-body/s0-gaps.tsv" -SimpleMatch 'ExternalValue.ToString() has no managed body' -Quiet)) {
    throw 'Constrained calls must diagnose a missing ToString override.'
}
foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/native-fields-$mode"
    $flags = @("$Out/NativeTextMismatch/NativeTextMismatch.dll",'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "native-fields-$mode" $flags 1
    $errors = @(Select-String -LiteralPath "$report/s0-gaps.tsv" -SimpleMatch 'Unsupported native field layout')
    foreach ($method in 'WriteNested','ReadNested','DestroyNested','ArrayField','Explicit','DifferentAllocator','Generic') {
        if (!($errors | Where-Object { $_.Line.Contains("Program.$method") })) { throw "Missing layout diagnostic for $method." }
    }
}
Write-Output 'PASS incompatible native structure diagnostics'
foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/explicit-fields-$mode"
    $flags = @("$Out/ExplicitLayoutMismatch/ExplicitLayoutMismatch.dll",'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "explicit-fields-$mode" $flags 1
    foreach ($shape in 'NumericSlot','PartialSlot','UnalignedSlot') {
        if (!(Select-String -LiteralPath "$report/s0-gaps.tsv" -Pattern "^layout\t.*$shape\." -Quiet)) {
            throw "Missing explicit GC layout diagnostic for $shape."
        }
    }
}
Write-Output 'PASS incompatible explicit reference layouts'
Invoke-WindCheck 'invalid' @($dll,'--jobs','0') 2
Invoke-WindCheck 'trim-invalid' @($dll,'--reflection-trim-level','automatic') 2
Invoke-WindCheck 'overwrite' @($dll,'-o',$dll) 2
Invoke-WindCheck 'nesting' @($dll,'--content',"$Out/Portability",'-o',"$Out/Portability/recursive") 2
if ((Get-FileHash -LiteralPath $dll).Hash -ne $before) { throw 'Input changed.' }
Write-Output 'PASS static analysis, diagnostic status, report location and output protection'

# Exercise manifest-only discovery while excluding unrelated files, targeting
# assemblies, native libraries, runtime packs and the inactive target.
$assets = "$Out/DependencyAssets"
$entry = "$assets/DependencyAssets.dll"
$deps = "$assets/DependencyAssets.deps.json"
$selection = Get-Content -Raw -LiteralPath $deps | ConvertFrom-Json -AsHashtable
$target = $selection.targets[$selection.runtimeTarget.name]
$target['Other/1.0.0'] = @{ compile = @{ 'ref/Decoy.dll' = @{} }; native = @{ 'Decoy.dll' = @{} } }
$target['Pack/1.0.0'] = @{ runtime = @{ 'lib/Pack.dll' = @{} } }
$selection.libraries['Other/1.0.0'] = @{ type = 'package' }
$selection.libraries['Pack/1.0.0'] = @{ type = 'runtimepack' }
$selection.targets['other'] = @{ 'Other/1.0.0' = @{ runtime = @{ 'lib/Decoy.dll' = @{} } } }
foreach ($item in 'Decoy','Pack','Neighbor') {
    [IO.File]::WriteAllText("$assets/$item.dll", 'Not an assembly')
}
$selection | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath $deps -Encoding utf8NoBOM
Invoke-WindCheck 'assets' @($entry,'--check','--report',"$Out/assets")
$loaded = (Get-Content -Raw -LiteralPath "$Out/assets/summary.json" | ConvertFrom-Json).inputs
if ($loaded.Count -ne 2 -or $loaded[1].name -ne 'RuntimeProvider' -or
    $loaded[1].sha256 -ne (Get-FileHash -LiteralPath "$assets/RuntimeProvider.dll").Hash) {
    throw 'Unexpected runtime assets.'
}
$target['Other/1.0.0'].runtime = @{ '../Decoy.dll' = @{} }
$selection | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath $deps -Encoding utf8NoBOM
Invoke-WindCheck 'invalid-asset' @($entry,'--check') 2
if (!(Select-String -LiteralPath "$Out/invalid-asset.log" -SimpleMatch 'Invalid runtime asset' -Quiet)) {
    throw 'Expected a diagnostic for a malformed runtime asset.'
}
Write-Output 'PASS application runtime assets'

$dispatch = "$Out/DispatchReachability/DispatchReachability.dll"
foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/dispatch-$mode"
    $flags = @($dispatch,'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "dispatch-$mode" $flags
    $graph = (Get-Content -LiteralPath "$report/summary.json" -Raw | ConvertFrom-Json).dependencies
    if (!$graph -or $graph.activeSlots -le 0 -or $graph.genericVirtualCases -lt 3 -or
        $graph.genericVirtualCandidates -ge $graph.genericVirtualDensePairs) {
        throw "Unexpected dispatch graph in $mode"
    }
    $bodies = @(Import-Csv -LiteralPath "$report/s0-bodies.tsv" -Delimiter "`t" |
        Where-Object assembly -eq 'DispatchReachability' | ForEach-Object { "$($_.type).$($_.method)" })
    foreach ($required in 'Boot.Initialize','Boot.Callback','First.Number','Later.Add','Names.Pick','ValueReader.Read') {
        if ($required -notin $bodies) { throw "Missing $required in $mode" }
    }
    if ($bodies -match '^(MetadataOnly|Sentinels)\.' -or 'Reader.Uncalled' -in $bodies) {
        throw "An unused slot or metadata-only receiver acquired a body in $mode"
    }
}
Write-Output 'PASS receiver and slot reachability, module initializer and native callback roots'

foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/guards-$mode"
    $flags = @("$Out/TypeGuards/TypeGuards.dll",'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "guards-$mode" $flags
    $bodies = @(Import-Csv -LiteralPath "$report/s0-bodies.tsv" -Delimiter "`t" |
        Where-Object assembly -eq 'TypeGuards' | ForEach-Object { "$($_.type).$($_.method)" })
    foreach ($required in 'Hit.Value','Hit.Reference','Program.Filter','Program.Guarded','Program.Spill','Program.Merge') {
        if ($required -notin $bodies) { throw "Missing reachable type guard target $required in $mode" }
    }
    if ($bodies -match '^Never\.') { throw "An unreachable type guard acquired a body in $mode" }
}
Write-Output 'PASS type guards, local spills, control-flow merges and exception regions'

$handleInput = "$Out/ObjectTypeHandles/ObjectTypeHandles.dll"
foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/object-handles-$mode"
    $flags = @($handleInput,'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "object-handles-$mode" $flags
    $handles = @(Import-Csv -LiteralPath "$report/s0-bodies.tsv" -Delimiter ([char]9) |
        Where-Object { $_.assembly -eq 'System.Private.CoreLib' -and $_.type -eq 'System.Type' -and
            $_.method -eq 'GetTypeHandle' -and $_.hasIL -eq '1' })
    if ($handles.Count -ne 1) { throw "Missing Type.GetTypeHandle CoreLib body in $mode." }
}
& "$PSScriptRoot/ObjectTypeHandles/New-Mismatches.ps1" -Original $handleInput -Destination "$Out/object-references"
foreach ($kind in 'Parameter','Return') {
    $report = "$Out/object-handles-$kind"
    Invoke-WindCheck "object-handles-$kind" @("$Out/object-references/$kind.dll",'--no-ildiet','--check','--report',$report) 1
    if (!(Select-String -LiteralPath "$report/s0-gaps.tsv" -Quiet -SimpleMatch 'Type.GetTypeHandle requires its exact CoreLib reference')) {
        throw "Accepted a mismatched Type.GetTypeHandle reference ($kind)."
    }
}
Write-Output 'PASS Type.GetTypeHandle managed body and exact signature'

foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/exception-regions-$mode"
    $flags = @("$Out/DeadExceptionRegions/DeadExceptionRegions.dll",'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "exception-regions-$mode" $flags
    $methods = @(Import-Csv "$report/s0-bodies.tsv" -Delimiter ([char]9) |
        Where-Object assembly -eq 'DeadExceptionRegions' | ForEach-Object method)
    foreach ($dead in 'DeadBody','DeadFilter','DeadFinally') {
        if ($dead -in $methods) { throw "$mode unexpectedly compiled $dead in a dead exception region." }
    }
    foreach ($kept in 'MixedBody','LiveFilter','MoveNext') {
        if ($kept -notin $methods) { throw "$mode lost $kept in the live exception controls." }
    }
}
Write-Output 'PASS dead exception regions and live cleanup paths'

Invoke-WindCheck 'named' @("$Out/NamedAttributes/NamedAttributes.dll",'--check','--report',"$Out/named")
$named = @(Import-Csv -LiteralPath "$Out/named/s0-bodies.tsv" -Delimiter "`t" |
    Where-Object assembly -eq 'NamedAttributes')
if ($named.type -contains 'DataAttribute' -or $named.type -contains 'ParentAttribute' -or
    !($named | Where-Object { $_.type -eq 'OverrideData' -and $_.method -eq 'get_NamedArguments' })) {
    throw 'A metadata-only read activated the attribute or lost its managed override.'
}
Invoke-WindCheck 'readonly' @("$Out/ReadOnlyDispatch/ReadOnlyDispatch.dll",'--check','--report',"$Out/readonly")
$dispatch = @(Import-Csv -LiteralPath "$Out/readonly/s0-bodies.tsv" -Delimiter "`t" |
    Where-Object assembly -eq 'ReadOnlyDispatch')
$receivers = @($dispatch | Where-Object method -eq 'Measure' | ForEach-Object type | Sort-Object)
if (($receivers -join ',') -ne 'Square,Triangle' -or
    !($dispatch | Where-Object { $_.type -eq 'Unmeasured' -and $_.method -eq '.ctor' })) {
    throw 'The constrained dispatch did not distinguish called slots from constructed types.'
}
Write-Output 'PASS named metadata and constrained receiver precision'

foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/forwarded-$mode"
    $flags = @("$Out/ForwardedMethods/ForwardedMethods.dll",'--check','--report',$report,'--closure')
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "forwarded-$mode" $flags
    $bodies = @(Import-Csv -LiteralPath "$report/s0-bodies.tsv" -Delimiter "`t" |
        Where-Object assembly -eq 'ForwardedMethods' | ForEach-Object method)
    foreach ($called in 'ViaInvoke','ViaDelegate','Optional','Read','CalledThroughType','AddClosed','ReadClosed','ScaleClosed') {
        if ($called -notin $bodies) { throw "Missing forwarded method $called in $mode." }
    }
    if ('MetadataOnly' -in $bodies -or 'Unused' -in $bodies) {
        throw "Reading a name or a declaring type alone retained a method body in $mode."
    }
    foreach ($called in 'get_ReadOnlyPath','set_WriteOnlyPath','get_CachedValue','get_InitializedValue','get_CapturedValue') {
        if ($called -notin $bodies) { throw "Missing forwarded property accessor $called in $mode." }
    }
    foreach ($unused in 'set_ReadOnlyPath','get_WriteOnlyPath','get_OnlyNamed','get_Unrelated') {
        if ($unused -in $bodies) { throw "A property argument kept an unused accessor $unused in $mode." }
    }
    foreach ($called in 'get_GetPath','set_SetPath','get_ForwardPath','get_PublicPath','get_HiddenPath',
        'FromMethod','FromInitializer') {
        if ($called -notin $bodies) { throw "Missing projected or cached method $called in $mode." }
    }
    foreach ($unused in 'set_GetPath','get_SetPath','set_HiddenPath','get_InvisiblePath','set_InvisiblePath',
        'get_NamedPath','NeverCalled') {
        if ($unused -in $bodies) { throw "A method projection kept an unused body $unused in $mode." }
    }
    $unknown = '^Execution\tForwardedMethods\tForwardedAccessors::Call\(.*MethodInfo comes from parameter 1'
    if (!(Select-String -LiteralPath "$report/reflection-unrecognized.tsv" -Quiet -Pattern $unknown)) {
        throw "A MethodInfo parameter lost its unknown-source diagnostic in $mode."
    }
    $owners = @{}
    foreach ($row in (Import-Csv "$report/closure/types.tsv" -Delimiter ([char]9))) {
        if ($row.module -eq '0' -and $row.definition -eq 'Program+Cache`1') { $owners[$row.id] = $row.owner }
    }
    $calls = @(Import-Csv "$report/closure/methods.tsv" -Delimiter ([char]9) |
        Where-Object { $_.reachable -eq '1' -and $_.canonical -eq '0' -and $owners.ContainsKey($_.owner) } |
        ForEach-Object { "$($owners[$_.owner]).$($_.name)" })
    $expected = @('[ForwardedMethods]Program+Cache`1[[System.Private.CoreLib]System.String].AddClosed',
                  '[ForwardedMethods]Program+Cache`1[[System.Private.CoreLib]System.String].ReadClosed',
                  '[ForwardedMethods]Program+Cache`1[[ForwardedMethods]Counter].AddClosed',
                  '[ForwardedMethods]Program+Cache`1[[ForwardedMethods]Counter].ScaleClosed')
    if ($calls.Count -ne $expected.Count -or (Compare-Object $expected $calls -CaseSensitive)) {
        throw "Forwarding a reflected generic method selected the wrong owner in $mode."
    }
}
Write-Output 'PASS forwarded methods, property accessors and metadata-only reads'

Invoke-WindCheck 'scheduling' @("$Out/ValueTaskContexts/ValueTaskContexts.dll",'--check','--report',"$Out/scheduling")
$owner = 'System.Threading.Tasks.Sources.ManualResetValueTaskSourceCoreShared'
$retained = Import-Csv -LiteralPath "$Out/scheduling/s0-bodies.tsv" -Delimiter "`t" |
    Where-Object { $_.assembly -eq 'System.Private.CoreLib' -and $_.type -eq $owner -and
        $_.method -eq 'ScheduleCapturedContext' -and $_.hasIL -eq '1' }
$skipped = Import-Csv -LiteralPath "$Out/scheduling/s0-boundaries.tsv" -Delimiter "`t" |
    Where-Object { $_.kind -eq 'bounded-default' -and $_.owner -eq $owner -and
        $_.member.StartsWith('ScheduleCapturedContext(') }
if (!$retained -or $skipped) { throw 'The captured scheduling context cannot use a silent fallback.' }
Write-Output 'PASS original CoreLib scheduling helper'

Invoke-WindCheck 'pool-identity' @("$Out/TaskContracts/TaskContracts.dll",'--check','--report',"$Out/pool-identity")
$poolGetter = Import-Csv -LiteralPath "$Out/pool-identity/s0-bodies.tsv" -Delimiter "`t" |
    Where-Object { $_.assembly -eq 'System.Private.CoreLib' -and $_.type -eq 'System.Threading.Thread' -and
        $_.method -eq 'get_IsThreadPoolThread' -and $_.hasIL -eq '1' }
if (!$poolGetter) { throw 'Missing CoreLib thread pool identity getter.' }
Write-Output 'PASS thread pool identity uses the CoreLib getter'

Invoke-WindCheck 'appcontext' @("$Out/AppContextStore/AppContextStore.dll",'--check','--report',"$Out/appcontext")
$contextMethods = @(Import-Csv -LiteralPath "$Out/appcontext/s0-bodies.tsv" -Delimiter "`t" |
    Where-Object { $_.assembly -eq 'System.Private.CoreLib' -and $_.type -eq 'System.AppContext' -and $_.hasIL -eq '1' } |
    ForEach-Object method)
foreach ($required in 'get_BaseDirectory','GetData','SetData') {
    if ($required -notin $contextMethods) { throw "Missing AppContext.$required IL." }
}
if ('GetBaseDirectoryCore' -in $contextMethods) { throw 'Host path lookup must use the native image.' }
Write-Output 'PASS managed AppContext policy and native image lookup'

$cache = "$Out/ReflectionCaches/ReflectionCaches.dll"
foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/cache-$mode"
    $flags = @($cache,'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "cache-$mode" $flags
    $bodies = @(Import-Csv -LiteralPath "$report/s0-bodies.tsv" -Delimiter "`t" |
        Where-Object assembly -eq 'ReflectionCaches' | ForEach-Object { "$($_.type).$($_.method)" })
    foreach ($required in 'Entry.Number','Entry..ctor','Entry.get_Total','StaticState..cctor','First.Get','Last.Get','Other.Get') {
        if ($required -notin $bodies) { throw "Missing cached reflection target $required in $mode" }
    }
    if ('Entry.Unused' -in $bodies) { throw "A cache lookup kept unrelated code in $mode" }
    $warnings = @(Get-Content -LiteralPath "$report/reflection-unrecognized.tsv" |
        Where-Object { $_ -match '^\w+\tReflectionCaches\t' })
    if (($warnings -notmatch '\tDynamic::Run\(') -or !($warnings -match 'Dynamic::mutable\b') -or
        !($warnings -match 'Dynamic::indirect\b') -or !($warnings -match '^Execution\t.*Dynamic::annotated\b.*member mask') -or
        !($warnings -match '^Execution\t.*Dynamic::copied\b.*no method body retained')) {
        throw "Wrong reflection cache or field annotation diagnostics in $mode"
    }
}
Write-Output 'PASS static reflection caches, recursive initialization and unknown stores'

foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/flows-$mode"
    $flags = @("$Out/ReflectionFlows/ReflectionFlows.dll",'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "flows-$mode" $flags
    $bodies = @(Import-Csv -LiteralPath "$report/s0-bodies.tsv" -Delimiter "`t" |
        Where-Object { $_.assembly -eq 'ReflectionFlows' -and $_.hasIL -eq '1' } |
        ForEach-Object { "$($_.type).$($_.method)" })
    foreach ($required in 'Recursive','Left','Right','Known','Replacement','Returned','Stored','Live','Independent') {
        if ("$required.Read" -notin $bodies) { throw "Missing forwarded $required.Read in $mode" }
    }
    if (@($bodies -eq 'Constructed..ctor').Count -ne 1 -or !($bodies -match '^Cell.*\.Read$') -or
        $bodies -match '^(Overwritten|Escaped|Opaque|Dead|VirtualOnly)\.Read$' -or 'Recursive.Unused' -in $bodies) {
        throw "Incorrect reflection parameter flow in $mode"
    }
    if (@($bodies -eq 'Jagged.Read').Count -ne 1 -or 'Grid.Read' -notin $bodies -or
        'Grid.Unused' -in $bodies -or 'Cell_String.Inspect' -notin $bodies -or
        'Cell_Object.Inspect' -notin $bodies -or 'Cell_Int32.Inspect' -in $bodies) {
        throw "Incorrect DynamicDependency element or generic definition in $mode"
    }
    $warnings = @(Get-Content -LiteralPath "$report/reflection-unrecognized.tsv" |
        Where-Object { $_ -match '^Execution\tReflectionFlows\t' })
    if (!($warnings -match 'Program::Read\(System\.Type\).*DynamicallyAccessedMembers\(PublicMethods\)') -or
        !($warnings -match 'Program::Make\(System\.Type\).*parameter 1')) {
        throw "Unknown reflection callers lost their diagnostics in $mode"
    }
}
Write-Output 'PASS reflection parameter contracts, cycles and unresolved calls'

foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/attributes-$mode"
    $flags = @("$Out/MethodAttributes/MethodAttributes.dll",'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "attributes-$mode" $flags
    $bodies = @(Import-Csv -LiteralPath "$report/s0-bodies.tsv" -Delimiter "`t" |
        Where-Object { $_.assembly -eq 'MethodAttributes' -and $_.hasIL -eq '1' } |
        ForEach-Object { "$($_.type).$($_.method)" })
    if (@($bodies -eq 'SelectedAttribute..ctor').Count -ne 1 -or
        'SelectedAttribute.set_Extra' -notin $bodies -or 'GroupAttribute..ctor' -notin $bodies -or
        @($bodies -eq 'ProviderAttribute..ctor').Count -ne 1 -or 'ProviderAttribute.set_Extra' -notin $bodies -or
        'DefinitionAttribute..ctor' -notin $bodies -or 'DefinitionAttribute.set_Extra' -notin $bodies -or
        $bodies -match '^(Local|Declared|Other|Hidden|Dynamic|Data)Attribute\.\.ctor$') {
        throw "Wrong custom attribute factories in $mode"
    }
    $unknown = '^AttributeInstances\tMethodAttributes\tProgram::Unresolved\(.*GetCustomAttributes\('
    if (!(Select-String -LiteralPath "$report/reflection-unrecognized.tsv" -Quiet -Pattern $unknown)) {
        throw "The unresolved provider lost its diagnostic in $mode"
    }
}
Write-Output 'PASS method attributes, inheritance, metadata reads and unknown providers'

foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/factory-$mode"
    $flags = @("$Out/FactoryArguments/FactoryArguments.dll",'--check','--report',$report,'--closure')
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "factory-$mode" $flags
    $owners = @{}
    foreach ($row in (Import-Csv "$report/closure/types.tsv" -Delimiter ([char]9))) {
        if ($row.module -eq '0' -and $row.definition -in 'ArrayFactory`1','SequenceFactory`1','UnusedFactory`1') {
            $owners[$row.id] = $row.owner
        }
    }
    $created = @(Import-Csv "$report/closure/methods.tsv" -Delimiter ([char]9) |
        Where-Object { $_.name -eq '.ctor' -and $_.reachable -eq '1' -and $_.canonical -eq '0' -and $owners.ContainsKey($_.owner) } |
        ForEach-Object { $owners[$_.owner] })
    $expected = @('String','Int32','Int16','Int64' | ForEach-Object { '[FactoryArguments]ArrayFactory`1[[System.Private.CoreLib]System.' + $_ + ']' })
    $expected += @('Byte','UInt16' | ForEach-Object { '[FactoryArguments]SequenceFactory`1[[System.Private.CoreLib]System.' + $_ + ']' })
    if ($created.Count -ne $expected.Count -or (Compare-Object $expected $created -CaseSensitive)) {
        throw "Incorrect factory argument or overload selection in $mode"
    }
}
Write-Output 'PASS generic factory arguments through calls, interfaces and delegate targets'

foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/array-helper-$mode"
    $flags = @("$Out/ReflectedSZ/ReflectedSZ.dll",'--check','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "array-helper-$mode" $flags
    $helpers = @(Import-Csv -LiteralPath "$report/s0-bodies.tsv" -Delimiter "`t" |
        Where-Object { $_.assembly -eq 'System.Private.CoreLib' -and $_.type -eq 'System.SZArrayHelper' -and
            $_.method -eq 'GetEnumerator' -and $_.hasIL -eq '1' } | ForEach-Object symbol)
    if (!($helpers -match '_TisAnimal_m\d+$') -or !($helpers -match '_TisCat_m\d+$') -or
        $helpers -match '_TisMetadataOnly_m\d+$') {
        throw "Incorrect closed CoreLib array enumeration helpers in $mode"
    }
}
Write-Output 'PASS reflected array enumerators use CoreLib IL for constructed receivers'

# Keep this subset free of unknown source arrays. A read through an unknown
# Array or a reflection factory legitimately includes more candidates.
& dotnet build "$PSScriptRoot/ArrayReadBoxes" -c Release -m:1 -p:NuGetAudit=false -p:PreciseArraysOnly=true `
    -o "$Out/array-boxes" *> "$Out/array-boxes.log"
if ($LASTEXITCODE) { throw 'Cannot build ArrayReadBoxes.' }
foreach ($mode in 'trimmed','untrimmed') {
    $report = "$Out/array-reads-$mode"
    $flags = @("$Out/array-boxes/ArrayReadBoxes.dll",'--check','--closure','--report',$report)
    if ($mode -eq 'untrimmed') { $flags += '--no-ildiet' }
    Invoke-WindCheck "array-reads-$mode" $flags
    $types = @(Import-Csv "$report/closure/types.tsv" -Delimiter ([char]9) |
        Where-Object { $_.module -eq '0' })
    $values = @($types | Where-Object { $_.definition -eq 'Dn2Cpp.Evaluation.Payload`1' -and $_.constructed -eq '1' })
    $negative = @($types | Where-Object { $_.definition -eq 'Dn2Cpp.Evaluation.Unboxed' })
    if ($values.Count -ne 7 -or $negative.Count -ne 1 -or $negative[0].constructed -ne '0') {
        throw "Unexpected implicit box receivers in $mode."
    }
    $slots = @(Import-Csv "$report/closure/methods.tsv" -Delimiter ([char]9) |
        Where-Object { $_.owner -in $values.id -and $_.name -eq 'Read' -and $_.reachable -eq '1' })
    if ($slots.Count -ne $values.Count) { throw "Missing boxed interface method in $mode." }
}
Write-Output 'PASS array reads and copies retain the boxed value implementations'

Invoke-WindCheck 'families' @("$Out/DispatchFamilies/DispatchFamilies.dll",'--check','--report',"$Out/families")
$families = Import-Csv -LiteralPath "$Out/families/s0-dispatch.tsv" -Delimiter "`t"
if ($families | Where-Object { [long]$_.indexedPairs -gt [long]$_.definitionPairs }) {
    throw 'Overlapping receiver sets counted a dispatch pair twice.'
}
foreach ($type in 'Reader','IInvariant','IFactory','IConsumer','System.Collections.Generic.IList',
    'System.Collections.Generic.ICollection','System.Collections.Generic.IEnumerable','System.Collections.Generic.IEnumerator') {
    $assembly = if ($type.StartsWith('System.')) { 'System.Private.CoreLib' } else { 'DispatchFamilies' }
    $rows = @($families | Where-Object { $_.assembly -eq $assembly -and $_.type -eq $type -and $_.kind -eq 'virtual' })
    if ($type -eq 'IInvariant') {
        $gvm = @($families | Where-Object { $_.assembly -eq $assembly -and $_.type -eq $type -and $_.kind -eq 'gvm' })
        if (!$gvm.Count) { throw 'Missing generic virtual method dispatch.' }
        $rows += $gvm
    }
    if (!$rows.Count -or ($rows | Where-Object {
        [long]$_.indexedPairs -eq 0 -or [long]$_.indexedPairs -ge [long]$_.definitionPairs
    })) { throw "Unfiltered closed dispatch family $type." }
}
Write-Output 'PASS closed generic receiver indexing'

Invoke-WindCheck 'array-arguments' @("$Out/ArrayArguments/ArrayArguments.dll",'--check','--report',"$Out/array-arguments")
$families = @(Import-Csv -LiteralPath "$Out/array-arguments/s0-dispatch.tsv" -Delimiter ([char]9) |
    Where-Object { $_.assembly -eq 'ArrayArguments' -and $_.type -eq 'ISource' })
# Seven actual receivers implement an array-valued ISource<T>. Every array
# kind remains eligible until the final rank, variance or element-size check.
foreach ($kind in 'virtual','gvm') {
    $row = @($families | Where-Object kind -eq $kind)
    if ($row.Count -ne 1 -or [long]$row[0].slots -lt 1 -or
        [long]$row[0].indexedPairs -ne 7 * [long]$row[0].slots -or
        [long]$row[0].indexedPairs -ge [long]$row[0].definitionPairs) {
        throw "Unexpected candidates for $kind with array arguments."
    }
}
Write-Output 'PASS array argument dispatch candidates'

Invoke-WindCheck 'owners' @("$Out/GenericOwners/GenericOwners.dll",'--check','--report',"$Out/owners")
$ownerGraph = (Get-Content -LiteralPath "$Out/owners/summary.json" -Raw | ConvertFrom-Json).dependencies
if ($ownerGraph.scanRoots -le 0 -or $ownerGraph.scanDependencies -le 0 -or $ownerGraph.sharedScans -lt 1 -or
    ($ownerGraph.importedBodies + $ownerGraph.sharedScans) -lt $ownerGraph.scannedMethods) {
    throw 'Missing IL roots, static edges or context-independent scans.'
}
Write-Output 'PASS static IL dependencies and shared scans'

Invoke-WindCheck 'owners-packed' @("$Out/GenericOwners/GenericOwners.dll",'--compact-typeof','--check','--report',"$Out/owners-packed")
$packed = Get-Content -LiteralPath "$Out/owners-packed/summary.json" -Raw | ConvertFrom-Json
if (!$packed.compactTypeof -or $success.compactTypeof) { throw 'Unexpected typeof metadata option.' }
foreach ($name in 's0-bodies.tsv','s0-dependencies.tsv','s0-boundaries.tsv','reflection-unrecognized.tsv') {
    if ((Get-FileHash "$Out/owners/$name").Hash -ne (Get-FileHash "$Out/owners-packed/$name").Hash) {
        throw "Packing typeof metadata changed the analysis in $name."
    }
}
Write-Output 'PASS optional typeof metadata storage and unchanged dependencies'

$projectDir = [IO.Path]::GetFullPath("$Out/export")
$asset = "$Out/input data"
$null = New-Item -ItemType Directory -Path $asset
[IO.File]::WriteAllBytes("$asset/data.bin",[byte[]]@(0,1,2,255))
if ($IsWindows) {
    # Check the actual writer. A regular console can already require these
    # signature types independently of the Delegate.Method catalog.
    Invoke-WindCheck 'delegate' @("$Out/ReflectedVariants/ReflectedVariants.dll",
        '--compact-console','--windows-project',"$Out/delegate.zip",'--target','x64')
    $zip = [IO.Compression.ZipFile]::OpenRead("$Out/delegate.zip")
    try {
        $tables = $declarations = $definitions = $references = 0
        foreach ($file in $zip.Entries) {
            if ($file.FullName -notmatch '^generated/generated(?:\.h|[^/]*\.cpp)$') { continue }
            $reader = [IO.StreamReader]::new($file.Open())
            try { $code = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $tables += [regex]::Matches($code,'(?m)^static const Dn2CppDelegateMethodCatalog delegate_method_catalog\[').Count
            $declarations += [regex]::Matches($code,'(?m)^extern const Dn2CppTypeInfo ti_arr_String;').Count
            $definitions += [regex]::Matches($code,'(?m)^const Dn2CppTypeInfo ti_arr_String =').Count
            $references += [regex]::Matches($code,'&ti_arr_String\b').Count
        }
        if ($tables -ne 1 -or $declarations -ne 1 -or $definitions -ne 1 -or !$references) {
            throw "Unexpected delegate catalog or String[] identity ($tables, $declarations, $definitions, $references)."
        }
    } finally { $zip.Dispose() }
    Write-Output 'PASS Delegate.Method catalog signature types'

    $fileCase = 'WindowsOverlappedFiles'
    & dotnet build "$PSScriptRoot/$fileCase" -c Release -m:1 -p:NuGetAudit=false -o "$Out/$fileCase" *> "$Out/$fileCase.log"
    if ($LASTEXITCODE) { throw "Cannot build $fileCase." }
    Invoke-WindCheck 'overlapped' @("$Out/$fileCase/$fileCase.dll",'--check','--report',"$Out/overlapped")
    $ioBodies = @(Import-Csv -LiteralPath "$Out/overlapped/s0-bodies.tsv" -Delimiter "`t" |
        Where-Object { $_.assembly -eq 'System.Private.CoreLib' -and $_.hasIL -eq '1' } |
        ForEach-Object { "$($_.type).$($_.method)" })
    $silent = @(Import-Csv -LiteralPath "$Out/overlapped/s0-boundaries.tsv" -Delimiter "`t" |
        Where-Object kind -eq 'bounded-default' | ForEach-Object { $_.owner + '.' + $_.member.Split('(')[0] })
    foreach ($required in 'System.IO.RandomAccess.GetNativeOverlappedForAsyncHandle',
        'System.IO.RandomAccess.ReadSyncUsingAsyncHandle','System.IO.RandomAccess.WriteSyncUsingAsyncHandle',
        'OverlappedValueTaskSource.Complete','OverlappedValueTaskSource.RegisterForCancellation') {
        if ($required -notin $ioBodies -or $required -in $silent) {
            throw "Missing CoreLib implementation for $required."
        }
    }
    Write-Output 'PASS overlapped file reads, writes and completion helpers'
    & dotnet run --project "$PSScriptRoot/OutputStaging" -c Release -p:NuGetAudit=false *> "$Out/staging.log"
    if ($LASTEXITCODE) {
        Get-Content -LiteralPath "$Out/staging.log" -Tail 12
        throw 'Output staging checks failed.'
    }
    Invoke-WindCheck 'compact' @($dll,'--compact-console','--reflection-trim-level','conservative','--check','--report',"$Out/compact")
    $compact = Get-Content -LiteralPath "$Out/compact/summary.json" -Raw | ConvertFrom-Json
    if (!$compact.compactConsole -or $compact.reflectionTrimLevel -ne 'conservative' -or $success.compactConsole) {
        throw 'Console or metadata options did not propagate.'
    }
    foreach ($name in 'first','repeat') {
        Invoke-WindCheck $name @($dll,'--windows-project',"$Out/$name.zip",'--content',$asset,'--target','x64','--cpp-unit-kib','128')
    }
    if ((Get-FileHash "$Out/first.zip").Hash -ne (Get-FileHash "$Out/repeat.zip").Hash) { throw 'Non-deterministic archive.' }
    [IO.Compression.ZipFile]::ExtractToDirectory("$Out/first.zip",$projectDir)
} else {
    Invoke-WindCheck 'export' @($dll,'--content',$asset,'-o',$projectDir,'--cpp-unit-kib','128')
}
$project = Get-Content -Raw "$projectDir/windaot.json" | ConvertFrom-Json
if ($project.interpreter -or $project.standard -ne 'c++11' -or $project.assemblies[0].Sha256 -ne $before) { throw 'Unexpected project metadata.' }
$units = @(Get-ChildItem -LiteralPath "$projectDir/generated" -File -Filter 'generated*.cpp')
if ($project.cppUnitKiB -ne 128 -or $project.translationUnits -ne $units.Count -or
    (Select-String -LiteralPath $units.FullName -SimpleMatch 'DN2CPP_WEB_GC_LIVENESS(' -Quiet)) {
    throw 'Unexpected native translation units or Web-only stack markers.'
}
$listed = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($line in Get-Content "$projectDir/SHA256SUMS") {
    if ($line -notmatch '^([a-f0-9]{64})  (.+)$') { throw "Malformed checksum $line" }
    $path = [IO.Path]::GetFullPath($Matches[2],$projectDir)
    $root = $projectDir + [IO.Path]::DirectorySeparatorChar
    if (!$path.StartsWith($root,[StringComparison]::Ordinal) -or !$listed.Add($path) -or
        (Get-FileHash -LiteralPath $path).Hash -ne $Matches[1]) { throw "Bad file $line" }
}
$files = Get-ChildItem -LiteralPath $projectDir -Recurse -Force -File
if ($files.Count -ne ($listed.Count + 1) -or ($files | Where-Object Name -Match 'dn2cpp_interp|\.(dll|exe)$')) {
    throw 'Unexpected file in AOT project.'
}
Write-Output "PASS native source package with $($listed.Count) checksums"
if (!$BuildNative) { return }

$build = "$Out/native"
$cmake = @('-S',$projectDir,'-B',$build,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release')
if ($RuntimeExport) { $cmake += "-DDN2CPP_RUNTIME_EXPORT=$((Resolve-Path -LiteralPath $RuntimeExport).ProviderPath)" }
& cmake @cmake *> "$Out/configure.log"
if ($LASTEXITCODE) { throw 'CMake configuration failed.' }
& cmake --build $build --target app --parallel 2 *> "$Out/build.log"
if ($LASTEXITCODE) { throw 'Native compilation failed.' }
$image = if ($IsWindows) { "$build/bin/Portability.exe" } else { "$build/bin/Portability" }
if (Select-String -LiteralPath "$build/compile_commands.json" -SimpleMatch -Pattern 'dn2cpp_interp.cpp') { throw 'Interpreter compiled.' }
if ((Get-FileHash "$build/bin/input data/data.bin").Hash -ne (Get-FileHash "$asset/data.bin").Hash) { throw 'Content changed.' }
& dotnet $dll > "$Out/dotnet.txt"
if ($LASTEXITCODE) { throw 'Managed probe failed.' }
& $image > "$Out/actual.txt"
if ($LASTEXITCODE -or (Compare-Object (Get-Content "$Out/dotnet.txt") (Get-Content "$Out/actual.txt") -SyncWindow 0)) {
    throw 'Portability output mismatch.'
}
Write-Output 'PASS native execution and content'
