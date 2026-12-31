#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [Parameter(Mandatory)][string]$Out,
    [string]$RuntimeExport,
    [string]$ManagedFrom,
    [ValidateRange(1,16)][int]$Jobs = 2,
    [ValidateRange(1,64)][int]$Repeat = 3,
    [switch]$CompactTypeof,
    [switch]$NoILDiet,
    [switch]$PortableHttp,
    [ValidateSet('Desktop','Strict','Names','Only','Disabled','BothOff','LimitOff','Text')]
    [string]$Globalization,
    [string[]]$Cases = @('ExceptionSource','ExceptionEvents','LoadMessages','NumericFactories','NativeBitWidths','RuntimePlatform','Utf8Words','SpanWordWidths','VectorMasks','VectorConversions','Accessors','TypeOwners','PrivateBcl','AppContextStore','DynamicResources',
        'ArrayThunks','ArrayReadBoxes','ArrayArguments','PointerArrays','StringArrayMarshalling','NativeUnionMarshalling','MarshalDirectives','ReflectedSZ','ReflectedVariants','ReflectedFactories','FactoryArguments',
        'ArrayCursors','ArrayEnumerationStates','ArrayEnumeratorIdentity','ArrayListSemantics','ArrayCallbackIdentity','MethodSpecArrays',
        'SignedEnumeration','ForwardedMethods','ReceiverLookups','ProcessExitEvents','HttpCallback','HttpLoopback',
        'StringSearch','StringComparers','HashSeeds','OrdinalBlocks','ScalarCase','RuneCasing','ScalarConversions','SupplementaryCasing','CultureOrdering','InvariantCultures','InvariantErrors','NumberFormats','IntegerFormats','UserInterfaceCulture','CultureCalendars','WindowsDateData','WindowsCalendars','DateFormatProviders','CalendarFormats','DateConversions','DateChangeReach','ConvertObject','ConvertDispatch','BoxedDates','ConcatBoxes','DateParsing',
        'TaskContracts','DelayDispatch','AwaitInlining','BlockingPool','RegisteredWaits','ThreadIds','ExecutionFlow','CultureFlow','PoolCounters','RegistrationInterfaces','CancellationDisposeAsync','CancellationEvents','CancellationSend','CancellationSendRace','ThreadCallbacks','AsyncWaits','ValueTaskContexts','ValueTaskEquality',
        'ComWeakRcw',
        'SchedulerContexts','FactoryDefaults','NullablePromises','HandleSlots','ManagedWaits','ParallelBatch','InterfaceVersions','MethodVersions','DependencyAssets','ConsoleRouting','ConsoleWriters','ConnectionStrings',
        'FloatBoundaries','RoundDigits','FloatingFormats','FloatingSpanFormats','ConstantSpans','StackCopies','SpanCopyLengths',
        'LocaleIdentity','AlternateCulture','OffsetConstructors','PercentFormats','ReflectionInvokers','ReflectionCaches','ReflectionFlows','ConstructorFlow','TypeNameFlow','DependencyMethods','NameVisibility',
        'MethodAttributes','ConstructorAttributes','PropertyAttributes','AssemblyAttributes','AssemblySurface','BindingSignatures','MethodLookupBinder','DefinitionTokens','ObjectTypeHandles','TypeHandleTables','TypeGuids','FieldHandles','ExpressionMembers','ExpressionOperators','MethodHandleIdentity','InterpreterDelegates','PropertyExpressions',
        'AttributeEnums','NamedAttributes','OpenAttributes','ParameterOverrides','NamedOnly','AttributeReadRace','ProjectionContracts','DynamicConverters',
        'SharedThreadStatics','SharedTypeQueries','NullContext','SharedTypeSinks','ClosedDelegateEntries','SharedAsync','GenericConstruction',
        'ClosedConstruction','ReadOnlyDispatch','SpanCovariance','StreamGaps','StreamApm','RuntimeAsyncAwaiters','MetadataUpdates',
        'ConsoleEncoding','ConsoleDirect','ParameterDefaults','ParallelContracts','JsonReflection','GenericDispatch','GvmFactories','GvmCalls',
        'GenericOwners','ClosureCases','DispatchReachability','DispatchFamilies','InterfaceColdProbe','VirtualTables','SyntheticProbe','ObjectOverrides',
        'TypeGuards','PlatformRoots','DeadExceptionRegions','ReflectionBaseMethods','DeclaredOverrides','JsonCollections',
        'WindowsRuntime','WindowsApartments','WindowsInterop','WindowsPipes','WindowsOverlappedFiles','SocketEvents','AsyncFiles','SyncFileCancellation','ProcessTimes','FileWatch',
        'WindowsImagePaths','WindowsFilePaths','SafeHandleCalls','NamedMutexHandles','MappedFiles','MappedFilePortable','WindowsMarshalling','NativeTextFields','ComWrapperCalls','GeneratedComCalls','WindowsStringOwnership','WindowsHResults','UnalignedVariants','BitCastContracts','GeneratedIdentifiers'),
    [string]$RuntimePack
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'These contracts use Win32. Run from an x64 Visual Studio shell.' }
if ($PortableHttp -and $Cases -contains 'HttpCallback') {
    throw 'Managed HTTP callbacks require framework HTTP. Use -Cases HttpLoopback for portable HTTP.'
}
$Tool = (Resolve-Path -LiteralPath $Tool).ProviderPath
if ($ManagedFrom) {
    $ManagedFrom = (Resolve-Path -LiteralPath $ManagedFrom).ProviderPath
    $reference = Get-Content -LiteralPath "$ManagedFrom/contracts.json" -Raw | ConvertFrom-Json
}
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "Choose a new directory: $Out" }
$null = New-Item -ItemType Directory -Path $Out
if ($RuntimeExport) { $RuntimeExport = (Resolve-Path -LiteralPath $RuntimeExport).ProviderPath }
if ($RuntimePack) { $RuntimePack = (Resolve-Path -LiteralPath $RuntimePack).ProviderPath }

function Invoke-Build([string]$Log, [string]$Exe, [string[]]$Options) {
    & $Exe @Options *> $Log
    if ($LASTEXITCODE) {
        Get-Content $Log -Tail 12
        throw "$Log failed with exit code $LASTEXITCODE"
    }
}

function Test-GenericOutput([string]$Name, [string]$Dir) {
    $generated = "$Dir/project/generated"
    $header = "$generated/generated.h"
    $counts = [ordered]@{}
    # Inspect the actual emitted dictionary values. The logical class and
    # method names alone cannot catch a shifted start or a swapped slot.
    function Read-ContextEntries {
        $declarations = [IO.File]::ReadAllText($header)
        $blocks = @{}
        $pattern = '(?ms)^const void\* const (dn2cpp_(?:class|method)_contexts_\d+)\[(\d+)\] = \{\r?\n(.*?)^\};'
        foreach ($file in Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp') {
            $text = [IO.File]::ReadAllText($file.FullName)
            foreach ($table in [regex]::Matches($text, $pattern)) {
                $name = $table.Groups[1].Value
                $size = [int]$table.Groups[2].Value
                $rows = foreach ($line in $table.Groups[3].Value.TrimEnd() -split '\r?\n') {
                    if ($line -cnotmatch '^    \(const void\*\)\((.+)\),$') { throw "Missing context entry in $name." }
                    $Matches[1]
                }
                if ($size -lt 1 -or $size -gt 1024 -or @($rows).Count -ne $size -or
                    !$declarations.Contains("extern const void* const $name[$size];")) { throw "Invalid bounds of $name." }
                $blocks.Add($name, @($rows))
            }
        }
        $result = [Collections.Generic.Dictionary[string,string[]]]::new([StringComparer]::Ordinal)
        $layout = Import-Csv "$generated/closure/context-layout.tsv" -Delimiter ([char]9)
        foreach ($group in $layout | Group-Object table) {
            $rows = $blocks[$group.Name]
            $offset = 0
            foreach ($slice in $group.Group) {
                $end = $offset + [int]$slice.count
                if ([int]$slice.start -ne $offset -or $end -le $offset -or $end -gt $rows.Count) {
                    throw "Invalid dictionary slice for $($slice.symbol)."
                }
                $result.Add($slice.symbol, [string[]]$rows[$offset..($end - 1)])
                $offset = $end
            }
            if ($offset -ne $rows.Count) { throw "Unmapped slots in $($group.Name)." }
            $blocks.Remove($group.Name)
        }
        if ($blocks.Count -or !$result.Count) { throw 'Incomplete context layout.' }
        return $result
    }
    if ($Name -eq 'Accessors') {
        # Field aliases, ordinary interpolation and both string.Create overloads
        # must agree on a single handler representation across all units.
        if (!(Select-String -LiteralPath $header -SimpleMatch 'struct t_System_Runtime_CompilerServices_DefaultInterpolatedStringHandler' -Quiet) -or
            (Select-String -Path "$generated/generated.h","$generated/generated*.cpp" -Pattern '\bDn2CppISB\b|\bdn2cpp_isb_' -Quiet)) {
            throw 'Expected only the CoreLib interpolation handler layout.'
        }
        $counts.managedInterpolation = $true
    } elseif ($Name -eq 'ReceiverLookups') {
        $owners = @{}
        foreach ($type in Import-Csv "$generated/closure/types.tsv" -Delimiter ([char]9)) {
            if ($type.definition -like 'Receivers.*') { $owners[$type.id] = $type.definition }
        }
        $listed = foreach ($row in Import-Csv "$generated/closure/members.tsv" -Delimiter ([char]9)) {
            if (!$owners.ContainsKey($row.owner) -or $row.kind -ne 'method' -or
                $row.name -notin 'Read','TryRead','Other') { continue }
            if ($row.direct -ne '0' -or $row.invoke -ne '0') { throw 'Method discovery retained an executable target.' }
            "$($owners[$row.owner]).$($row.name)"
        }
        $expected = @('Receivers.Reader.Read','Receivers.Reader.TryRead','Receivers.Intermediate.Read',
            'Receivers.Inherited.TryRead','Receivers.Direct.Read')
        if (!$listed -or (Compare-Object $expected @($listed | Sort-Object -Unique) -CaseSensitive)) {
            throw "Unexpected receiver lookups $listed"
        }
        if (!(Select-String -LiteralPath "$generated/generated.cpp" -SimpleMatch 'dn2cpp_set_receiver_method_queries(' -Quiet)) {
            throw 'The empty receiver retained its entire member table.'
        }
        $counts.queries = $listed
    } elseif ($Name -eq 'BindingSignatures') {
        $definitions = 0
        $references = 0
        $instances = 0
        $statics = 0
        $staticSlots = 0
        $tls = 0
        $access = 0
        $nativeMethods = 0
        $returnTypes = [Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
        $handles = @{}
        foreach ($row in Import-Csv "$generated/closure/type-layout.tsv" -Delimiter ([char]9)) {
            $handles.Add("$($row.table)[$($row.row)]", $row.symbol)
        }
        $pairSlots = 0
        $offsets = 0
        $checkedStore = $false
        $checkedBlock = $false
        foreach ($unit in Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp') {
            $local = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            $code = [IO.File]::ReadAllText($unit.FullName)
            $instances += [regex]::Matches($code, '(?m)^static (?:Dn2CppObject\*|void) fld(?:get|set)_SharedFields_Slots_\w+_f_(?:Item|Count|Other)\(').Count
            $statics += [regex]::Matches($code, '(?m)^static (?:Dn2CppObject\*|void) fld(?:get|set)_SharedFields_Slots_\w+_f_Root\(').Count
            $staticSlots += [regex]::Matches($code, '\(const void\*\)\(&sf_SharedFields_Slots_\w+_Root\)').Count
            $tls += [regex]::Matches($code, '(?m)^static (?:Dn2CppObject\*|void) fld(?:get|set)_StaticStorage_State_\w+_f_Local\(').Count
            $access += [regex]::Matches($code, '&Dn2CppStaticReference<\w+\*>::access').Count
            $pairSlots += [regex]::Matches($code, '\(const void\*\)\(&sf_BindingSignatures_StaticStorage_Pair_(First|Second)\)').Count
            $offsets += [regex]::Matches($code, 'const size_t t\d+ = offsetof\(t_FieldOffsetCases_(First|Second), ').Count
            $pattern = '(?m)^    \{ md_name_pool \+ md_offset_\d+, &ti_BindingSignatures_MethodTableCases_Directory, &([^,]+), \{ md_native_\d+ \+ \d+ \}'
            foreach ($m in [regex]::Matches($code, $pattern)) {
                $symbol = $m.Groups[1].Value
                if ($handles.ContainsKey($symbol)) { $symbol = $handles[$symbol] }
                if ($symbol -cnotmatch '^ti_MethodTableCases_Tag_\w+$') { throw "Unknown return type $symbol." }
                $returnTypes[$symbol] = 1 + $returnTypes[$symbol]
                $nativeMethods++
            }
            $checkedStore = $checkedStore -or $code.Contains('Dn2CppSlotAccess<sizeof(Dn2CppObject*), sizeof(t_BindingSignatures_SlotWidths_Payload)>::copy(')
            $checkedBlock = $checkedBlock -or $code.Contains('dn2cpp_checked_slot_bytes(')
            foreach ($m in [regex]::Matches($code, 'static const Dn2CppBindingSignature (bindsig_\d+) =|&(bindsig_\d+)\b')) {
                if ($m.Groups[1].Success) {
                    $definitions++
                    if (!$local.Add($m.Groups[1].Value)) { throw "Duplicate signature in $($unit.Name)" }
                } else {
                    $references++
                    if (!$local.Contains($m.Groups[2].Value)) { throw "Unresolved local signature in $($unit.Name)" }
                }
            }
        }
        if (!$definitions -or $references -le $definitions) { throw 'Expected shared binding signatures.' }
        if ($instances -ne 6 -or $statics + 2*$staticSlots -ne 4 -or $tls -ne 4 -or !$checkedStore -or !$checkedBlock) {
            throw 'Expected shared instance fields, independent static fields and checked slot writes.'
        }
        if ($CompactTypeof -and ($staticSlots -ne 2 -or !$access)) { throw 'No shared static operations in the packed image.' }
        if ($pairSlots -ne 2 -or !$access -or $offsets -lt 2) { throw 'Missing static slots or distinct member offsets.' }
        $counts.pairSlots = $pairSlots
        $counts.explicitLayoutOffsets = $offsets
        if ($nativeMethods -ne $(if ($CompactTypeof) { 0 } else { 196 }) -or
            (!$CompactTypeof -and ($returnTypes.Count -ne 14 -or ($returnTypes.Values | Where-Object { $_ -ne 14 })))) {
            throw 'Unexpected representation for the closed method array.'
        }
        $counts.nativeMethods = $nativeMethods
        $counts.instanceFieldAccessors = $instances
        $counts.staticFieldAccessors = $statics
        $counts.staticReferenceSlots = $staticSlots
        $counts.threadStaticAccessors = $tls
        $counts.signatures = $definitions
        $counts.signatureUses = $references
    } elseif ($Name -eq 'MethodSpecArrays') {
        $types = @{}
        foreach ($type in Import-Csv "$generated/closure/types.tsv" -Delimiter ([char]9)) {
            if ($type.module -eq '0') { $types[$type.id] = $type.definition }
        }
        $methods = @(Import-Csv "$generated/closure/methods.tsv" -Delimiter ([char]9) |
            Where-Object { $types[$_.owner] -ceq 'Program' -and $_.reachable -eq '1' })
        foreach ($member in 'Empty','Allocate','Raw','New','EmptyRows','Rows') {
            $closed = @($methods | Where-Object { $_.name -ceq $member -and $_.canonical -eq '0' })
            $donors = @($methods | Where-Object { $_.name -ceq $member -and $_.canonical -eq '1' -and $_.body -eq '1' -and $_.rgctx -eq '1' })
            $nested = $member -in 'EmptyRows','Rows'
            if ($closed.Count -ne $(if ($nested) { 2 } else { 12 }) -or
                $donors.Count -ne $(if ($nested) { 1 } else { 4 }) -or
                @($closed | Where-Object { $_.sharedImpl -notin $donors.id }).Count) {
                throw "Unexpected array allocation sharing in $member."
            }
            $counts[$member] = @{ closed=$closed.Count; implementations=$donors.Count }
        }
    } elseif ($Name -eq 'TypeHandleTables') {
        $map = @(Import-Csv "$generated/closure/type-layout.tsv" -Delimiter ([char]9))
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $units = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $tables = @{}
        foreach ($file in Get-ChildItem -LiteralPath $generated -File -Filter 'generated_m*.cpp') {
            $text = [IO.File]::ReadAllText($file.FullName)
            $pattern = '(?ms)^const Dn2CppTypeInfo (dn2cpp_type_rows_\d+)\[(\d+)\] = \{\r?\n(.*?)^\};'
            foreach ($m in [regex]::Matches($text, $pattern)) {
                $symbol = $m.Groups[1].Value
                $rows = @($m.Groups[3].Value.TrimEnd() -split '\r?\n')
                $size = [int]$m.Groups[2].Value
                if ($rows.Count -ne $size -or $size -lt 1 -or $size -gt 512 -or
                    !(Select-String -LiteralPath $header -SimpleMatch "extern const Dn2CppTypeInfo $symbol[$size];" -Quiet)) {
                    throw "Incorrect row count for $symbol."
                }
                $tables.Add($symbol, $rows)
                $null = $units.Add($file.FullName)
            }
        }
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($entry in $map) {
            $rows = $tables[$entry.table]
            $i = [int]$entry.row
            $address = "&$($entry.table)[$i]"
            if (!$rows -or $i -lt 0 -or $i -ge $rows.Count -or !$names.Add($entry.symbol) -or !$seen.Add($address) -or
                !$rows[$i].Contains("Dn2CppTypeObjectSlot::baked($address)")) {
                throw "Duplicate or inconsistent type handle $address."
            }
        }
        if (@($map | Where-Object symbol -CLike 'ti_Cell_Ginst*').Count -ne 6 -or
            @($map | Where-Object symbol -CEQ 'ti_Cell_UnnestedReferenceArgumentWithLongName').Count -ne 1 -or
            ($tables.Values | ForEach-Object { $_.Count } | Measure-Object -Sum).Sum -ne $map.Count) {
            throw 'Missing closed class records.'
        }
        $finalizers = @(Select-String -LiteralPath $header -Pattern '^extern const Dn2CppTypeInfo ti_(Releasable|Derived)_Ginst')
        if ($finalizers.Count -ne 3 -or ($map | Where-Object symbol -CMatch '^ti_(Releasable|Derived)_Ginst')) {
            throw 'A finalizer could move the whole type table to startup initialization.'
        }
        $contexts = @(Import-Csv "$generated/closure/context-layout.tsv" -Delimiter ([char]9))
        $cells = @($contexts | Where-Object symbol -CLike 'rgctx_Cell_Ginst*')
        if ($cells.Count -ne 6 -or ($cells | Where-Object count -ne '2')) {
            throw 'Each Cell needs distinct dictionary entries for the field and array.'
        }
        foreach ($group in $contexts | Group-Object table) {
            $offset = 0
            foreach ($slice in $group.Group) {
                if ([int]$slice.start -ne $offset -or [int]$slice.count -le 0) {
                    throw 'Overlapping or incomplete class dictionary placement.'
                }
                $offset += [int]$slice.count
            }
            if ($offset -gt 1024 -or !(Select-String -LiteralPath $header -SimpleMatch "extern const void* const $($group.Name)[$offset];" -Quiet)) {
                throw 'Mismatched dictionary block size.'
            }
        }
        $counts.contexts = $contexts.Count
        $counts.rows = $map.Count
        $counts.tables = $tables.Count
        $counts.units = $units.Count
    } elseif ($Name -eq 'DefinitionTokens') {
        $definitions = @(Select-String -Path "$generated/generated*.cpp" -Pattern '^const Dn2CppTypeInfo ti_Subject_(Object|String) = ')
        if ($definitions.Count -ne 2) { throw 'Missing generic definitions for the token fixture.' }
        foreach ($line in $definitions) {
            $packed = $line.Line -cmatch 'Dn2CppMetadataHandle<Dn2CppTypeReflection>::from_raw\(md_record_'
            if ($packed -ne [bool]$CompactTypeof) { throw 'The selected reflection row format was not exercised.' }
        }
        $counts.packed = [bool]$CompactTypeof
    } elseif ($Name -eq 'GenericConstruction') {
        $rows = Import-Csv "$generated/closure/types.tsv" -Delimiter ([char]9)
        $cold = @($rows | Where-Object owner -CEQ '[GenericConstruction]Wrapper`1[[GenericConstruction]Second]')
        if ($cold.Count -ne 1 -or $cold[0].constructed -ne '0' -or $cold[0].typeInfo -ne '1') {
            throw 'The cold wrapper must retain its handle without becoming a virtual receiver.'
        }
        $methods = Import-Csv "$generated/closure/methods.tsv" -Delimiter ([char]9)
        if ($methods | Where-Object { $_.owner -eq $cold[0].id -and $_.reachable -eq '1' }) {
            throw 'The generic dictionary reached a method of the unconstructed wrapper.'
        }
        $indexers = @($methods | Where-Object {
            $_.module -eq '0' -and $_.canonical -eq '0' -and $_.reachable -eq '1' -and
            $_.name -ceq 'System.Collections.Generic.IList<T>.get_Item'
        })
        if (@($indexers.owner | Sort-Object -Unique).Count -ne 2) {
            throw 'Both compiler-created list implementations need their live indexer.'
        }
        $counts.listIndexers = $indexers.Count
        $factory = @(Import-Csv "$generated/closure/sharing.tsv" -Delimiter ([char]9) |
            Where-Object { $_.owner.StartsWith('[GenericConstruction]Factory`1[') })
        $expected = @{ Make=3; Rare=2; Relay=2; Left=1; Right=1; Mixed=0; Redirect=0; FromBranch=0; Choose=0 }
        foreach ($method in $expected.Keys) {
            $decision = @($factory | Where-Object name -CEQ $method)
            if ($decision.Count -ne 1 -or [int]$decision[0].bound -ne $expected[$method]) {
                throw "Incorrect allocation sharing for $method."
            }
        }
        $inactive = @(Import-Csv "$generated/closure/inactive-slots.tsv" -Delimiter ([char]9) |
            Where-Object { $_.module -eq '0' -and $_.kind -ceq 'ClassAlloc' })
        if ($inactive.Count -ne 2 -or ($inactive | Where-Object checkedMethods -ne '2') -or
            (Compare-Object @('Factory_Second','Factory_Third') $inactive.owner -CaseSensitive)) {
            throw 'The shared allocation slot must check both readers and same-receiver calls.'
        }
        $counts.inactive = $inactive.owner
        $counts.coldHandle = $cold[0].id
        $counts.sharedAllocations = [int]($factory | Where-Object name -CEQ 'Make').bound
    } elseif ($Name -in 'SpanCovariance','SharedTypeSinks','ClosedDelegateEntries') {
        $decisions = Import-Csv "$generated/closure/sharing.tsv" -Delimiter ([char]9)
        function Check-SharedRows([string]$Owner, [string]$Method, [int]$Users,
                                  [string]$Reason = 'shared', [int]$Candidates = 1) {
            $rows = @($decisions | Where-Object {
                ($_.owner -ceq $Owner -or $_.owner.StartsWith($Owner + '[',[StringComparison]::Ordinal)) -and
                $_.name -ceq $Method -and $_.reason -ceq $Reason -and [int]$_.users -ge 2
            })
            $bound = if ($Reason -eq 'shared') { $Users } else { 0 }
            if ($rows.Count -ne $Candidates -or ($rows | Measure-Object users -Sum).Sum -ne $Users -or
                ($rows | Measure-Object bound -Sum).Sum -ne $bound) {
                throw "Incorrect sharing decision for $Owner.$Method ($Reason)."
            }
            $counts["$Owner.$Method"] = @{ users=$Users; shared=$bound; candidates=$Candidates; reason=$Reason }
        }
        if ($Name -eq 'SpanCovariance') {
            foreach ($method in 'IsExact','IsDifferent','Verify') {
                Check-SharedRows '[SpanCovariance]Program' $method 4
            }
            Check-SharedRows '[System.Private.CoreLib]System.Span`1' '.ctor' 8 'shared' 2
        } elseif ($Name -eq 'SharedTypeSinks') {
            foreach ($method in '.ctor','Matches') {
                Check-SharedRows '[SharedTypeSinks]Target`1' $method 5 'shared' 2
            }
            foreach ($method in '.ctor','CanConvert') {
                Check-SharedRows '[System.Text.Json]System.Text.Json.Serialization.JsonConverter`1' $method 5 'shared' 2
            }
            foreach ($method in 'Read','Different') {
                Check-SharedRows '[SharedTypeSinks]Program' $method 5 'shared' 2
            }
            Check-SharedRows '[SharedTypeSinks]Program' Write 4 'shared' 2
            Check-SharedRows '[SharedTypeSinks]Program' ViaObject 5 'type-identity' 2
            Check-SharedRows '[SharedTypeSinks]Program' ViaArray 2 'type-identity'
        } else {
            foreach ($method in 'Bind','Cached','Run') {
                Check-SharedRows '[ClosedDelegateEntries]Owner`1' $method 2
            }
            Check-SharedRows '[ClosedDelegateEntries]Binder`1' Bind 2
            Check-SharedRows '[ClosedDelegateEntries]Sparse`1' Bind 2
            foreach ($method in 'Return','InitializeTlsBucketsAndTrimming') {
                Check-SharedRows '[System.Private.CoreLib]System.Buffers.SharedArrayPool`1' $method 4
            }
            $fallbacks = @($decisions | Where-Object {
                $_.module -eq '0' -and $_.bound -eq '0' -and $_.users -eq '1' -and
                $_.owner.StartsWith('[ClosedDelegateEntries]Fallback`1[') -and $_.name -in 'Virtual','Static' -and $_.reason -eq 'ldftn'
            })
            if ($fallbacks.Count -ne 2) { throw 'Expected separate virtual and static delegate bindings.' }
            $empty = @(Import-Csv "$generated/closure/inactive-slots.tsv" -Delimiter ([char]9) |
                Where-Object { $_.module -eq '0' -and $_.kind -ceq 'ClosedDelegateEntry' })
            if ($empty.Count -ne 1 -or $empty[0].owner -cne 'Sparse_Unused' -or $empty[0].checkedMethods -ne '1') {
                throw 'A cold binding must not pull in another callback.'
            }
            $counts.inactive = $empty[0].owner
            $pool = @(Import-Csv "$generated/closure/inactive-slots.tsv" -Delimiter ([char]9) |
                Where-Object { $_.owner -ceq 'System_Buffers_SharedArrayPool_Unused' -and $_.kind -ceq 'ClosedDelegateEntry' })
            if ($pool.Count -ne 1 -or $pool[0].checkedMethods -ne '2') {
                throw 'The unused pool must not prevent sharing of the nested pool callbacks.'
            }
            $counts.poolReaders = [int]$pool[0].checkedMethods
            $counts.fallbacks = $fallbacks.name
            $owners = @(Import-Csv "$generated/closure/types.tsv" -Delimiter ([char]9) |
                Where-Object { $_.module -eq '0' -and $_.definition -ceq 'Owner`1' -and $_.typeInfo -eq '1' })
            $kept = @(Import-Csv "$generated/closure/reflection-roots.tsv" -Delimiter ([char]9) |
                Where-Object { $_.type -in $owners.id -and $_.selectedOwner -eq '1' -and
                    $_.selectedOnlyMembers -eq '1' -and $_.selectedOnlyCtors -eq '1' -and $_.root -eq '0' })
            if ($kept.Count -ne 2) { throw 'Missing delegate-selected declaring types.' }
            $counts.delegateOwners = $kept.Count
            $layout = @(Import-Csv "$generated/closure/delegate-layout.tsv" -Delimiter ([char]9))
            $code = [IO.File]::ReadAllText("$generated/generated.cpp")
            $declarations = [IO.File]::ReadAllText($header)
            $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            $rows = @{}
            $pattern = '(?ms)^const Dn2CppDelegateMethodIdentity (dn2cpp_delegate_rows_\d+)\[(\d+)\] = \{\r?\n(.*?)^\};'
            foreach ($table in [regex]::Matches($code, $pattern)) {
                $symbol = $table.Groups[1].Value
                $size = [int]$table.Groups[2].Value
                $body = @($table.Groups[3].Value.TrimEnd() -split '\r?\n')
                if ($size -lt 1 -or $size -gt 512 -or $body.Count -ne $size -or
                    !$declarations.Contains("extern const Dn2CppDelegateMethodIdentity $symbol[$size];")) {
                    throw "Incorrect delegate table bounds for $symbol."
                }
                for ($index = 0; $index -lt $size; $index++) { $rows.Add("$symbol[$index]", $body[$index]) }
            }
            $extended = 0
            foreach ($item in $layout) {
                $key = "$($item.table)[$($item.row)]"
                if (!$names.Add($item.symbol) -or !$rows.ContainsKey($key)) { throw "Duplicate or missing delegate $key." }
                if ($rows[$key] -cmatch ', (dgdetail_\d+) \},$') {
                    if (!$code.Contains("static const Dn2CppDelegateMethodDetails $($Matches[1]) = ")) {
                        throw "Missing delegate binding at $key."
                    }
                    $extended++
                } elseif ($item.symbol.StartsWith('dgidv_') -or $rows[$key] -cnotmatch ', -?\d+ \},$') {
                    throw "Unexpected direct delegate binding at $key."
                }
                $rows.Remove($key)
            }
            if ($rows.Count -or $extended -lt 3 -or $extended -ge $layout.Count -or
                $declarations.Contains('extern const Dn2CppDelegateMethodIdentity dgid')) {
                throw 'Incomplete or uncompressed delegate tables.'
            }
            $counts.delegateRows = $layout.Count
            $counts.delegateDetails = $extended
        }
    } elseif ($Name -eq 'NullContext') {
        $decisions = @{}
        foreach ($row in Import-Csv "$generated/closure/sharing.tsv" -Delimiter ([char]9)) {
            if ($row.module -eq '0' -and $row.owner.StartsWith('[NullContext]Subject`1[')) {
                $decisions.Add($row.name, $row)
            }
        }
        foreach ($method in 'Primitive','Equal','ThreadCell','Empty','Relayed','ReadInHandler') {
            $row = $decisions[$method]
            if ($row.reason -cne 'null-receiver-context' -or $row.users -ne '2' -or $row.bound -ne '0') {
                throw "Expected precise null receiver timing in $method."
            }
        }
        if ($decisions.ReadFirst.bound -ne '2' -or $decisions.ReadFirst.reason -cne 'shared' -or
            $decisions.Relay.reason -cne 'cascade' -or $decisions.Relay.dependency -ne $decisions.Relayed.id) {
            throw 'Incorrect initial field check or fallback edge.'
        }
        $counts.checkedAtEntry = [int]$decisions.ReadFirst.bound
        $counts.cascadeTarget = $decisions.Relayed.name
    } elseif ($Name -in 'SharedThreadStatics','SharedTypeQueries') {
        $types = @{}
        foreach ($type in Import-Csv "$generated/closure/types.tsv" -Delimiter ([char]9)) {
            $types[$type.id] = $type.definition
        }
        $methods = @(Import-Csv "$generated/closure/methods.tsv" -Delimiter ([char]9) |
            Where-Object { $_.canonical -eq '0' -and $_.reachable -eq '1' })
        $expect = if ($Name -eq 'SharedThreadStatics') {
            @{
                'Local`1' = @{ Read=2; Write=2; Address=2; Buckets=2; SetBuckets=2; Exchange=0; Bind=0; Next=0 }
                'Program' = @{ ReadInitialized=2 }
            }
        } else {
            @{
                'Probe`1' = @{ Primitive=13; NotBoolean=13; IsInt=13; Enum=13; Same=5; Different=5;
                    Name=13; Namespace=13; FullName=13; Qualified=13; Identity=13; Flags=13 }
                'Program' = @{ UseRaw=13; Check=13 }
                'System.Buffers.SharedArrayPool`1' = @{ Rent=6 }
            }
        }
        foreach ($owner in $expect.Keys) {
            foreach ($member in $expect[$owner].Keys) {
                $entries = @($methods | Where-Object { $types[$_.owner] -ceq $owner -and $_.name -ceq $member })
                $shared = @($entries | Where-Object { $_.sharedImpl -ne '0' })
                $donors = @($shared.sharedImpl | Sort-Object -Unique)
                if (!$entries.Count -or $shared.Count -ne $expect[$owner][$member] -or
                    ($shared.Count -and $donors.Count -ge $shared.Count)) {
                    throw "Unexpected generic sharing for $owner.$member."
                }
                $counts["$owner.$member"] = @{ entries=$entries.Count; shared=$shared.Count; bodies=$donors.Count }
            }
        }
        $counts.descriptors = @(Select-String -LiteralPath $header -Pattern '^extern .* Dn2CppThreadStatics::\* const tlsm_').Count
        if (!$counts.descriptors -or (Select-String -LiteralPath $header -Pattern 'tlsm_.*_(counter|typed);' -Quiet)) {
            throw 'Expected thread-local member pointers only for fixed GC reference slots.'
        }
    } elseif ($Name -eq 'GvmFactories') {
        $owners = @{}
        foreach ($type in Import-Csv "$generated/closure/types.tsv" -Delimiter ([char]9)) {
            if ($type.module -eq '0' -and $type.definition -eq 'Frame`1+Builder') { $owners[$type.id] = $type.owner }
        }
        if ($owners.Count -ne 32) { throw 'Lost concrete factory types.' }
        $rows = @{}
        foreach ($row in Import-Csv "$generated/closure/members.tsv" -Delimiter ([char]9)) {
            if ($row.kind -eq 'method' -and $owners.ContainsKey($row.owner)) { $rows[$row.method] = $row.owner }
        }
        $bodies = @{}
        foreach ($row in Import-Csv "$generated/closure/bodies.tsv" -Delimiter ([char]9)) { $bodies[$row.method] = $true }
        $groups = @{ Make = @{}; ByOwner = @{}; Self = @{} }
        $entries = @{}
        foreach ($m in Import-Csv "$generated/closure/methods.tsv" -Delimiter ([char]9)) {
            if (!$owners.ContainsKey($m.owner) -or !$groups.ContainsKey($m.name) -or
                $m.reachable -ne '1' -or $m.canonical -ne '0') { continue }
            if ($rows[$m.id] -ne $m.owner -or !$bodies.ContainsKey($m.entry)) {
                throw 'A factory lost its reflection row or physical body.'
            }
            $group = $groups[$m.name]
            $group.Add("$($m.owner)/$($m.arguments)", $m.entry)
            $signature = "$($m.name)/$($m.arguments)"
            if ($entries.ContainsKey($m.entry) -and $entries[$m.entry] -ne $signature) {
                throw 'An entry merged distinct factory arguments.'
            }
            $entries[$m.entry] = $signature
        }
        foreach ($method in $groups.Keys) {
            $count = @($groups[$method].Values | Sort-Object -Unique).Count
            if ($groups[$method].Count -ne 1024 -or
                ($method -eq 'Make' -and $count -ne 63) -or ($method -ne 'Make' -and $count -ne 1024)) {
                throw "Unexpected physical entry count for $method ($count)"
            }
            $counts[$method] = $count
        }
        $counts.metadata = & "$PSScriptRoot/CheckMetadata.ps1" -Generated $generated -RequireMethodRuns
        $sources = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        $counts.assignmentLoops = @(Select-String -LiteralPath $sources -SimpleMatch 'for (size_t assignmentRow = 0;').Count
        $counts.assignmentMembers = @(Select-String -LiteralPath $sources -Pattern '^\s+&AssignmentOwner::f_[XY]\d+,$').Count
        if ($counts.assignmentLoops -ne 2 -or $counts.assignmentMembers -ne 63) {
            throw 'Expected two ordered initialization loops and a leading direct store for each.'
        }
    } elseif ($Name -eq 'SharedAsync') {
        $sharing = @(Import-Csv "$generated/closure/sharing.tsv" -Delimiter ([char]9) | Where-Object module -EQ '0')
        $steps = @($sharing | Where-Object { $_.name -ceq 'MoveNext' -and $_.reason -ceq 'shared' })
        $starts = @($sharing | Where-Object { $_.name -cin 'Read','ReadValue','Method','Echo' })
        $fallback = @($sharing | Where-Object { $_.owner.Contains('<Custom>') -and $_.name -ceq 'MoveNext' })
        if ($steps.Count -ne 4 -or $starts.Count -ne 4 -or $fallback.Count -ne 1 -or
            $fallback[0].bound -ne 0 -or $fallback[0].reason -cne 'async' -or
            (($starts + $steps) | Where-Object { $_.users -ne 4 -or $_.bound -ne 4 -or $_.hidden -ne 4 })) {
            throw 'The generic async drivers and continuations did not share as expected.'
        }
        # Sharing decisions and method descriptors have separate ID spaces.
        $methods = @(Import-Csv "$generated/closure/methods.tsv" -Delimiter ([char]9) |
            Where-Object { $_.module -eq '0' -and $_.name -ceq 'MoveNext' -and $_.token -in $steps.token })
        $donors = @($methods | Where-Object { $_.canonical -eq 1 -and $_.body -eq 1 -and $_.rgctx -eq 1 })
        $closed = @($methods | Where-Object { $_.sharedImpl -in $donors.id })
        if ($donors.Count -ne 4 -or $closed.Count -ne 16 -or ($closed | Where-Object {
            $_.body -ne 1 -or $_.entry -ne $_.id -or $_.canonical -ne 0 -or $_.rgctx -ne 0 })) {
            throw 'A closed state machine lost its one-argument entry point.'
        }
        $expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($body in Import-Csv "$generated/closure/bodies.tsv" -Delimiter ([char]9)) {
            if ($body.method -in $closed.id) { $null = $expected.Add($body.symbol) }
        }
        $contexts = Read-ContextEntries
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($slots in $contexts.Values) {
            foreach ($slot in $slots) {
                if ($slot -cmatch '^&dn2cpp_resume_state<t_\w+, &(\w+)>$' -and $expected.Contains($Matches[1])) {
                    if (!$seen.Add($Matches[1])) { throw 'A resume entry is duplicated across dictionary slots.' }
                }
            }
        }
        if ($seen.Count -ne 16) { throw 'Missing typed resume entry in a closed state-machine dictionary.' }
        $boxing = @(Select-String -Path "$generated/generated*.cpp" -SimpleMatch '__sm = dn2cpp_async_box_state(')
        if ($boxing.Count -lt 6 -or !(Select-String -LiteralPath $header -SimpleMatch 'State* dn2cpp_async_box_state(' -Quiet)) {
            throw 'The state-machine layouts did not use the shared boxing helper.'
        }
        $counts.boxingSites = $boxing.Count
        $counts.sharedSteps = $steps.Count
        $counts.sharedDrivers = $starts.Count
        $counts.closedEntries = $seen.Count
    } elseif ($Name -eq 'GvmCalls') {
        $decisions = @(Import-Csv "$generated/closure/sharing.tsv" -Delimiter ([char]9) | Where-Object module -EQ '0')
        foreach ($method in 'FixedInterface','FixedClass','ByInterface','ByClass','ByMethod','Echo') {
            $row = @($decisions | Where-Object name -CEQ $method)
            $bound = if ($method -eq 'Echo') { 0 } else { 2 }
            $hidden = if ($method.StartsWith('By')) { 2 } else { 0 }
            if ($row.Count -ne 1 -or $row[0].users -ne 2 -or $row[0].bound -ne $bound -or $row[0].hidden -ne $hidden) {
                throw "Unexpected shared GVM call in $method."
            }
            $counts[$method] = $row[0].reason
        }
        $contexts = Read-ContextEntries
        foreach ($arg in 'First','Second') {
            $class = $contexts["rgctx_Reader_$arg"]
            $keys = @($contexts.Keys | Where-Object { $_ -cmatch "^rgctx_Program_ByMethod_Tis${arg}_m\d+$" })
            $target = "^&dn2cpp_gvm_ISource_Read_Tis${arg}_m\d+$"
            if ($class.Count -ne 2 -or @($class -cmatch $target).Count -ne 1 -or
                @($class -cmatch "^&dn2cpp_gvm_Source_Read_Tis${arg}_m\d+$").Count -ne 1 -or
                $keys.Count -ne 1 -or $contexts[$keys[0]].Count -ne 1 -or $contexts[$keys[0]][0] -cnotmatch $target) {
                throw "A shared GVM call lost its closed dispatcher for $arg."
            }
        }
    } elseif ($Name -eq 'GenericDispatch') {
        $sources = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        # Count actual definitions, including bodies promoted into the header.
        $counts.readBodies = @(Select-String -LiteralPath (@($sources) + $header) -CaseSensitive -Pattern '^[^/\s][^;({]* Reader_1_Read_Tis\w+\([^;{}]*\)(?:\s*\{.*)?$').Count
        $counts.groupedReaders = @(Select-String -LiteralPath $header -CaseSensitive -Pattern '^    Reader_1_Read_Tis\w+[,;]$').Count
        if (!$counts.groupedReaders -or $counts.groupedReaders -gt $counts.readBodies) {
            throw 'Expected declarations sharing a function type, with separate method definitions.'
        }
        $counts.selectors = @(Select-String -LiteralPath $sources -SimpleMatch 'DN2CPP_NOINLINE int32_t dn2cpp_gvm_selector_').Count
        $counts.switches = @(Select-String -LiteralPath $sources -SimpleMatch 'switch (dn2cpp_gvm_selector_').Count
        # 32 receivers x 33 method arguments. Eight receiver layouts alone
        # would still require 264 bodies. Reference arguments outside the
        # signature must share even across distinct closed method identities.
        if ($counts.readBodies -le 0 -or $counts.readBodies -ge 264 -or
            $counts.selectors -le 0 -or $counts.selectors -ge $counts.switches) {
            throw 'Generic receiver code or the receiver selector was not shared.'
        }
    } elseif ($Name -eq 'StackCopies') {
        $methods = @{}
        $pattern = '(?ms)^[^/\s][^;({\n]* CopyProbe_(\w+)_m\d+\([^;{}\n]*\)\r?\n\{\r?\n(.*?)^\}'
        $files = @($header) + (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        foreach ($file in $files) {
            foreach ($match in [regex]::Matches([IO.File]::ReadAllText($file), $pattern)) {
                $methods.Add($match.Groups[1].Value, $match.Groups[2].Value.Trim())
            }
        }
        foreach ($name in 'Add','Mask') {
            if (!$methods.ContainsKey($name) -or $methods[$name] -match 't\d+ = a\d+;|DN2CPP_MAYBE_UNUSED' -or
                $methods[$name] -notmatch '\ba0\b' -or $methods[$name] -notmatch '\ba1\b') {
                throw "Unexpected spill of an immediately consumed integer in $name."
            }
        }
        if ($methods.Fixed -cne 'return 42;' -or $methods.Discard -cnotmatch 'CopyProbe_Next_' -or
            $methods.Discard -cnotmatch 'DN2CPP_MAYBE_UNUSED' -or $methods.BeforeChange -cnotmatch 't\d+ = a0;' -or
            $methods.LocalChange -cnotmatch 't\d+ = loc\d+;' -or $methods.Reassign -cnotmatch 't\d+ = a0;') {
            throw 'A mutable slot lost its snapshot or a discarded call lost its evaluation.'
        }
        $counts.checkedCopies = 7
    } elseif ($Name -eq 'ConstantSpans') {
        $sources = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        $spans = @(Select-String -LiteralPath $sources -Pattern '= (t_\w+)\{ .*dn2cpp_rva_span<' |
            ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique)
        if ($spans.Count -lt 4) { throw 'Expected distinct constant spans for char, ushort, uint and ulong.' }
        foreach ($type in $spans) {
            if (!(Select-String -LiteralPath $header -Pattern "^struct $type\s*$" -Quiet)) {
                throw "Missing full layout of $type for a span literal."
            }
        }
        $counts.constantSpanLayouts = $spans.Count
    } elseif ($Name -eq 'ArrayThunks') {
        $sources = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        $counts.contexts = @(Select-String -LiteralPath $sources -Pattern '^static const void\* const arrctx_(Cat|Dog|Alpha|Beta)\[\]').Count
        $counts.shared = @(Select-String -LiteralPath $sources -Pattern '^static .* arrthunk_shared_\d+\(.*IEnumerable__CnRef\* self\)').Count
        $counts.addressed = @(Select-String -LiteralPath $sources -Pattern '^static int32_t arrthunk_Cat_\d+_\d+\(.*IList.* t_Cat\* p0\)').Count
        if ($counts.contexts -ne 4 -or !$counts.shared -or !$counts.addressed -or
            (Select-String -LiteralPath $sources -SimpleMatch 'arrctx_Object[]' -Quiet)) {
            throw 'Expected shared SZArray enumerators, separate contexts, a concrete IndexOf and a concrete object fallback.'
        }
    } elseif ($Name -eq 'ArrayEnumeratorIdentity') {
        $sources = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        $counts.sharedCursors = @(Select-String -LiteralPath $sources -SimpleMatch 'static_cast<const Dn2CppArrayCursorFactory*>(__rgctx[').Count
        if (!$counts.sharedCursors) { throw 'The shared array enumerator did not read a closed cursor factory.' }
    } elseif ($Name -eq 'ReflectedVariants') {
        # Nested instantiations can share the same display name. Check the
        # actual closed enumerator owner stored in each generic dictionary.
        $contexts = Read-ContextEntries
        $types = @{}
        foreach ($row in Import-Csv "$generated/closure/type-layout.tsv" -Delimiter ([char]9)) {
            $types.Add("&$($row.table)[$($row.row)]", "&$($row.symbol)")
        }
        $found = foreach ($key in $contexts.Keys) {
            if (!$key.StartsWith('rgctx_SZArrayHelper_GetEnumerator_Tis')) { continue }
            foreach ($entry in $contexts[$key]) {
                $symbol = if ($types.ContainsKey($entry)) { $types[$entry] } else { $entry }
                if ($symbol -cmatch '^&ti_System_SZGenericArrayEnumerator_(\w+)$') { $Matches[1] }
            }
        }
        $owners = @($found | Sort-Object -Unique)
        if ($owners.Count -ne 5 -or 'IPet' -notin $owners -or 'IPetArr' -notin $owners -or $owners -match 'Stone') {
            throw "Unexpected reflected interface enumerator targets $owners"
        }
        $counts.interfaceEnumerators = $owners
    } elseif ($Name -in 'ReflectedSZ','ReflectedFactories') {
        $sources = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        $pattern = '^static Dn2CppObject\* inv_i__r_P_sz_SZArrayHelper_GetEnumerator_Tis(\w+)_m\d+\('
        $helpers = @(Select-String -LiteralPath $sources -Pattern $pattern |
            ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique)
        if ($Name -eq 'ReflectedFactories') {
            if (($helpers -join ',') -cne 'Empty,FromType,Known') {
                throw "Unexpected reflected factory enumerator targets $helpers"
            }
        } else {
            foreach ($target in 'Cat','Animal','Packet','String','Object','Flag','Int32') {
                if ($target -notin $helpers) { throw "Missing reflected array enumerator for $target" }
            }
            if ($helpers.Count -ne 9 -or 'MetadataOnly' -in $helpers) {
                throw "Unexpected reflected array enumerator targets $helpers"
            }
        }
        $counts.closedArrayEnumerators = $helpers
    } elseif ($Name -eq 'InterfaceColdProbe') {
        $sources = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        $counts.indexedMaps = @(Select-String -LiteralPath $sources -Pattern 'Dn2CppInterfaceTableWithMethods<\d+, uint32_t> itfspool_\d+ =').Count
        $counts.arrayMaps = @(Select-String -LiteralPath $sources -Pattern 'Dn2CppInterfaceMethodTarget arr_itf_methods_\w+\[\] =').Count
        $counts.bounds = @(Select-String -LiteralPath $sources -SimpleMatch 'dn2cpp_itf_bounds[] =').Count
        if (!$counts.indexedMaps -or !$counts.arrayMaps -or $counts.bounds -ne 1 -or
            (Select-String -LiteralPath $sources -SimpleMatch 'static const Dn2CppInterfaceMethodTarget itfmethods_' -Quiet)) {
            throw 'Expected indexed class identities and direct array metadata.'
        }
    } elseif ($Name -eq 'VirtualTables') {
        $code = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp' |
            ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join [Environment]::NewLine
        $tables = @{}
        $slots = @{}
        $ranges = @{}
        foreach ($type in 'Parent','First','Second','Third','Fourth','Changed') {
            $binding = [regex]::Matches($code, "const Dn2CppTypeInfo ti_$type = \{ [^\r\n]*?\b(vt_\d+),")
            if ($binding.Count -ne 1) { throw "Missing or ambiguous vtable for $type." }
            $table = $binding[0].Groups[1].Value
            $tables[$type] = $table
            $impl = [regex]::Matches($code, "static const void\* $table\[\] = \{ ([^\r\n]+) \};")
            $range = [regex]::Matches($code, "Dn2CppVirtualMethodRange \w+ = \{ $table, (\d+, \d+) \};")
            if ($impl.Count -ne 1 -or $range.Count -ne 1) { throw "Expected a unique table and range for $type." }
            $slots[$type] = $impl[0].Groups[1].Value
            $ranges[$type] = $range[0].Groups[1].Value
        }
        if ($tables.First -ne $tables.Parent -or $tables.Second -ne $tables.Parent -or
            $slots.Third -cne $slots.Parent -or $slots.Fourth -cne $slots.Parent -or
            $ranges.Third -eq $ranges.Fourth -or $ranges.Parent -in @($ranges.Third,$ranges.Fourth) -or
            $slots.Changed -ceq $slots.Parent -or $ranges.Changed -ne $ranges.Parent) {
            throw 'A shared vtable must match both slot functions and diagnostic owners.'
        }
        $counts.receiverTables = $tables
        $counts.diagnosticRanges = $ranges
    } elseif ($Name -eq 'SyntheticProbe') {
        $sources = (Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName
        # Six closed Stamp<T> types have identical layouts and field walks.
        # The unboxing guards must remain specific to the actual boxed type.
        $counts.walks = @(Select-String -LiteralPath (@($sources) + $header) -CaseSensitive -Pattern '^int32_t Stamp_1_\w+__vt(eq|hash)\([^;{}]*\)(?:\s*\{.*)?$').Count
        $counts.entries = @(Select-String -LiteralPath $sources -Pattern '^static int32_t (eq|gh)thunk_Stamp').Count
        if ($counts.walks -ne 2 -or $counts.entries -ne 12) {
            throw "Unexpected structural walks or boxed entries for Stamp<T>."
        }
        # A shared override row cannot name a private thunk in another unit.
        # Stamp<T> shares field walks, but keeps the exact unboxing guards.
        $bindings = @{}
        foreach ($source in $sources) {
            $localRows = @{}
            foreach ($line in [IO.File]::ReadLines($source)) {
                if ($line -cmatch '^static const Dn2CppObjectOverrides (objops_\d+) = \{ (.*) \};$') {
                    if ($Matches[2] -ceq 'nullptr, nullptr, nullptr') { throw 'Unexpected empty override row.' }
                    $localRows.Add($Matches[1], $Matches[2])
                } elseif ($line -cmatch '^const Dn2CppTypeInfo ti_(Key|Other|Stamp_\w+) = \{ (?:[^,]+, ){4}&(objops_\d+), ') {
                    $owner = $Matches[1]
                    $row = $Matches[2]
                    if (!$localRows.ContainsKey($row)) { throw "Missing local override row for $owner." }
                    if ($owner.StartsWith('Stamp_') -and
                        $localRows[$row] -cne "nullptr, &ghthunk_$owner, &eqthunk_$owner") {
                        throw "Incorrect boxed overrides for $owner."
                    }
                    $bindings.Add($owner, @{ unit=$source; symbol=$row; targets=$localRows[$row] })
                }
            }
        }
        if ($bindings.Count -ne 8 -or !$bindings.Key -or !$bindings.Other -or
            $bindings.Key.targets -cne $bindings.Other.targets -or
            ($bindings.Key.unit -eq $bindings.Other.unit -and $bindings.Key.symbol -cne $bindings.Other.symbol)) {
            throw 'Expected six Stamp<T> rows and shared inherited overrides within a unit.'
        }
        $counts.overrideOwners = $bindings.Count
    } elseif ($Name -eq 'ConstructorFlow') {
        $owners = @{}
        foreach ($row in Import-Csv "$generated/closure/types.tsv" -Delimiter ([char]9)) {
            if ($row.owner.StartsWith('[ConstructorFlow]')) { $owners[$row.id] = $row.definition }
        }
        $bodies = foreach ($row in Import-Csv "$generated/closure/methods.tsv" -Delimiter ([char]9)) {
            if ($owners.ContainsKey($row.owner) -and $row.name -eq '.ctor' -and $row.body -eq '1') {
                $owners[$row.owner]
            }
        }
        $expected = @('Item','Direct','Closed','Owner','Relayed','Invoked','GenericDelegate','Information',
            'Contract','Output','FieldOwner','PropertyOwner','Returned','RefOwner','OnlyDefault')
        if (!$bodies -or (Compare-Object $expected @($bodies) -CaseSensitive)) {
            throw "Unexpected constructor bodies for annotated type values. Observed $bodies."
        }
        $counts.annotatedConstructors = $bodies
    } elseif ($Name -eq 'ServiceActivation') {
        $owners = @{}
        $constructed = foreach ($row in Import-Csv "$generated/closure/types.tsv" -Delimiter ([char]9)) {
            if ($row.definition -notin 'Log`1','Writer`1','Pair`2','Report`1','Part`1',
                'Leaf`1','Tree`1','Tag`1','Topic`1','Lease`1','AliasService`1','AnotherService`1',
                'KeyedService`1','SelfService`1') { continue }
            $owners[$row.id] = $row.owner.Replace('[ServiceActivation]', '')
            if ($row.constructed -eq '1') { $owners[$row.id] }
        }
        $invoked = foreach ($row in Import-Csv "$generated/closure/members.tsv" -Delimiter ([char]9)) {
            if ($owners.ContainsKey($row.owner) -and $row.kind -eq 'constructor' -and $row.invoke -eq '1') {
                $owners[$row.owner]
            }
        }
        $expected = @('Log`1[Blue]', 'Log`1[Green]', 'Writer`1[Blue]', 'Pair`2[Red,Blue]',
            'Report`1[Lifetime]', 'Report`1[Host]', 'Part`1[Lifetime]', 'Part`1[Host]',
            'Tree`1[Red]', 'Leaf`1[Red]', 'Tag`1[Blue]', 'Topic`1[Red]', 'Lease`1[Green]',
            'Leaf`1[Created]', 'Leaf`1[Product]', 'Leaf`1[Resolved]', 'Leaf`1[Forwarded]',
            'Leaf`1[TypedProduct]', 'Leaf`1[Selected]', 'Leaf`1[Aliased]', 'Leaf`1[Through]',
            'AliasService`1[Blue]', 'AnotherService`1[Red]', 'KeyedService`1[Green]', 'SelfService`1[Red]')
        if (!$constructed -or !$invoked -or (Compare-Object $expected @($constructed) -CaseSensitive) -or
            (Compare-Object $expected @($invoked) -CaseSensitive)) {
            throw "Unexpected DI constructors. Constructed $constructed. Invokable $invoked."
        }
        $counts.services = $invoked
    } elseif ($Name -eq 'GenericOwners') {
        $contexts = Read-ContextEntries
        $expected = @{ Outer=12; Next=18; Argument=18; Second=18 }
        $sources = @((Get-ChildItem -LiteralPath $generated -File -Filter 'generated*.cpp').FullName) + $header
        $definitions = @(Select-String -LiteralPath $sources -CaseSensitive -Pattern '^[^/\s][^;({]* Builder_(Build|Next|Outer|Argument|Second)_Tis\w+\([^;{}]*\)(?:\s*\{.*)?$')
        $counts.Build = @($definitions | Where-Object { $_.Matches[0].Groups[1].Value -ceq 'Build' }).Count
        if ($counts.Build -le 0 -or $counts.Build -ge 12) { throw 'Missing context-free GVM sharing.' }
        foreach ($member in $expected.Keys | Sort-Object) {
            $entries = @($definitions | Where-Object { $_.Matches[0].Groups[1].Value -ceq $member })
            $bodies = @($entries | Where-Object { $_.Line.Contains('__rgctx') }).Count
            $tables = @($contexts.Keys | Where-Object { $_ -cmatch "^rgctx_Builder_$($member)_Tis\w+$" }).Count
            # Each dictionary is passed by an entry point with the original
            # signature. Unshared value receivers can still have direct bodies.
            if ($entries.Count - $bodies -ne $expected[$member] -or $bodies -le 0 -or $bodies -ge $tables) {
                throw "Unexpected entries or dictionaries for $member."
            }
            $counts[$member] = @{ entries=$entries.Count-$bodies; shared=$bodies; dictionaries=$tables }
        }
        # The two pointer-width branches can repeat a definition in one file.
        # All translation units must agree on the complete, untagged address.
        $labels = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        $records = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        $files = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        $pattern = 'static constexpr auto (\w+) = Dn2CppMetadataTable<\w+>::from_static\((md_record_\w+)(?: \+ (\d+))?\);$'
        foreach ($line in Select-String -LiteralPath $sources -CaseSensitive -Pattern 'Dn2CppMetadataTable<\w+>::from_static\(') {
            $alias = [regex]::Match($line.Line, $pattern)
            if (!$alias.Success) { throw "Unrecognized metadata alias at $($line.Path) line $($line.LineNumber)." }
            $table = $alias.Groups[1].Value
            $label = $alias.Groups[2].Value
            $offset = [int]$alias.Groups[3].Value
            $address = "$label+$offset"
            if (($offset -band 1) -or
                ($labels.ContainsKey($table) -and ($labels[$table] -cne $address -or $files[$table] -cne $line.Path)) -or
                ($records.ContainsKey($address) -and $records[$address] -cne $table)) {
                throw "Inconsistent metadata address for $table at $address."
            }
            $files[$table] = $line.Path
            $labels[$table] = $address
            $records[$address] = $table
        }
        # Ordinary packed rows are addressed directly. Verify those addresses
        # through each closed type, even when the image needs no typed aliases.
        $counts.metadataLabels = $records.Count
        $counts.metadata = & "$PSScriptRoot/CheckMetadata.ps1" -Generated $generated
    } else { return }
    $counts | ConvertTo-Json | Set-Content -LiteralPath "$Dir/generic-output.json" -Encoding utf8NoBOM
}

function Invoke-Probe([string]$Label, [string]$Image, [string[]]$Options, [int]$Expected,
                      [string]$ImageTestRoot = '', [switch]$Silent) {
    $proc = [Diagnostics.Process]::new()
    try {
        $start = $proc.StartInfo
        $start.FileName = $Image
        $start.WorkingDirectory = (Split-Path $PSScriptRoot)
        if ($ImageTestRoot) {
            $start.Environment['WIND_TEST_PATH'] = $ImageTestRoot
            $start.Environment['WIND_TEST_路径'] = $ImageTestRoot + ('α' * 256)
            $start.Environment['WIND_TEST_EMPTY'] = ''
            $null = $start.Environment.Remove('WIND_TEST_ABSENT')
        }
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
        $start.RedirectStandardOutput = $start.RedirectStandardError = $true
        # Keep a one-to-one byte mapping, including raw console data and
        # non-UTF-8 Windows code pages. Only normalize CRLF below.
        $start.StandardOutputEncoding = $start.StandardErrorEncoding = [Text.Encoding]::Latin1
        foreach ($option in $Options) { $start.ArgumentList.Add($option) }
        if (!$proc.Start()) { throw "Cannot start $Image" }
        $output = $proc.StandardOutput.ReadToEndAsync()
        $errors = $proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit(30000)) {
            $proc.Kill($true)
            $proc.WaitForExit()
            throw "Timeout in $Label"
        }
        # Windows Console.WriteLine and the generated printf can differ by CRLF.
        $stdout = $output.Result.Replace("`r`n","`n")
        $stderr = $errors.Result.Replace("`r`n","`n")
        [IO.File]::WriteAllBytes("$Label.out", [Text.Encoding]::Latin1.GetBytes($stdout))
        [IO.File]::WriteAllBytes("$Label.err", [Text.Encoding]::Latin1.GetBytes($stderr))
        if ($proc.ExitCode -ne $Expected) { throw "$Label returned $($proc.ExitCode), expected $Expected" }
        if ($Silent) {
            if ($stdout -or $stderr) { throw "Unexpected output in $Label" }
        } elseif (!$stdout -and !$stderr) { throw "No output in $Label" }
        return [ordered]@{
            exit = $proc.ExitCode
            stdout = (Get-FileHash -LiteralPath "$Label.out").Hash
            stderr = (Get-FileHash -LiteralPath "$Label.err").Hash
            lines = ($stdout + $stderr).Split("`n",[StringSplitOptions]::RemoveEmptyEntries).Length
        }
    } finally { $proc.Dispose() }
}

$results = foreach ($name in $Cases) {
    if ($name -notmatch '^[A-Za-z0-9]+$') { throw "Invalid project name $name" }
    $dir = (New-Item -ItemType Directory -Path "$Out/$name").FullName
    $dll = "$dir/managed/$name.dll"
    $exe = "$dir/native/bin/$name.exe"
    $probe = switch ($name) {
        'ThreadCallbacks' { 'ThreadProbe' }
        'ComWrapperCalls' { 'ComThreadProbe' }
        'ComWeakRcw' { 'ComWeakProbe' }
        'StringArrayMarshalling' { 'array_text' }
        'NativeUnionMarshalling' { 'native_union' }
    }
    if ($ManagedFrom) {
        $prior = @($reference.results | Where-Object { $_.case -ceq $name -and $_.mode -ceq 'default' })
        if ($prior.Count -ne 1) { throw "Expected a single baseline for $name." }
        $null = New-Item -ItemType Directory -Path "$dir/managed"
        $source = "$ManagedFrom/$name/managed"
        # Reuse the exact DLLs and launch settings. The native helper
        # is compiled separately below, as it is for a fresh managed build.
        foreach ($file in Get-ChildItem -LiteralPath $source -File) {
            if ($file.Name -notmatch '\.(dll|deps\.json|runtimeconfig\.json)$' -or
                ($probe -and $file.Name -eq "$probe.dll")) { continue }
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link $file." }
            $digest = (Get-FileHash -LiteralPath $file.FullName).Hash
            Copy-Item -LiteralPath $file.FullName -Destination "$dir/managed"
            if ((Get-FileHash -LiteralPath "$dir/managed/$($file.Name)").Hash -ne $digest) {
                throw "Input changed while copying $name."
            }
        }
    } else {
        Invoke-Build "$dir/dotnet.log" dotnet @('build',"$PSScriptRoot/$name",'-c','Release','-o',"$dir/managed",'-m:1','-p:NuGetAudit=false')
    }
    $managedFiles = [ordered]@{}
    foreach ($file in Get-ChildItem -LiteralPath "$dir/managed" -File | Sort-Object Name) {
        if ($file.Name -match '\.(dll|deps\.json|runtimeconfig\.json)$') {
            $managedFiles[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
        }
    }
    if ($ManagedFrom -and $prior[0].PSObject.Properties['managedFiles']) {
        $pinned = $prior[0].managedFiles.PSObject.Properties
        if (@($pinned).Count -ne $managedFiles.Count) { throw "Different file set for $name." }
        foreach ($file in $pinned) {
            if ($managedFiles[$file.Name] -ne $file.Value) { throw "Different managed input $($file.Name)." }
        }
    }
    if ($Globalization) {
        # Only edit the private copy. A reused baseline was verified above.
        # Each profile runs the identical managed entry through both compilers.
        $file = "$name.runtimeconfig.json"
        $path = "$dir/managed/$file"
        $settings = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
        if (!$settings.runtimeOptions.configProperties) { $settings.runtimeOptions.configProperties = @{} }
        $props = $settings.runtimeOptions.configProperties
        $invKey = 'System.Globalization.Invariant'
        $preKey = 'System.Globalization.PredefinedCulturesOnly'
        $null = $props.Remove($invKey)
        $null = $props.Remove($preKey)
        if ($Globalization -in 'Strict','Names','Disabled','BothOff') {
            $props[$invKey] = $Globalization -in 'Strict','Names'
        }
        if ($Globalization -in 'Strict','Names','Only','LimitOff','BothOff') {
            $props[$preKey] = $Globalization -in 'Strict','Only'
        }
        if ($Globalization -eq 'Text') {
            $props[$invKey] = " `tTRUE`n"
            $props[$preKey] = ' False '
        }
        $settings | ConvertTo-Json -Depth 32 | Set-Content -LiteralPath $path -Encoding utf8NoBOM
        $managedFiles[$file] = (Get-FileHash -LiteralPath $path).Hash
    }
    if ($name -eq 'NullContext') {
        # C# emits callvirt for an unchecked receiver. Exercise plain call on
        # a separate test assembly and give that exact image to both runtimes.
        $alt = (New-Item -ItemType Directory -Path "$dir/plain-call").FullName
        Copy-Item -Path "$dir/managed/*.json" -Destination $alt
        & "$PSScriptRoot/NullContext/Patch-Calls.ps1" -Original $dll -Destination "$alt/$name.dll"
        $dll = "$alt/$name.dll"
    }
    if ($name -eq 'TypeOwners') {
        # Make just the probe differ from CoreLib. A hard-coded current CLR
        # metadata version otherwise passes every modern SDK input.
        $alt = (New-Item -ItemType Directory -Path "$dir/metadata-test").FullName
        Copy-Item -Path "$dir/managed/*.json" -Destination $alt
        $bytes = [IO.File]::ReadAllBytes($dll)
        $pe = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes))
        try { $offset = $pe.PEHeaders.MetadataStartOffset } finally { $pe.Dispose() }
        if ([Text.Encoding]::ASCII.GetString($bytes,$offset,4) -ne 'BSJB' -or
            [Text.Encoding]::ASCII.GetString($bytes,$offset+16,10) -ne 'v4.0.30319') { throw 'Unexpected metadata root.' }
        [Text.Encoding]::ASCII.GetBytes('v2.0.50727').CopyTo($bytes,$offset+16)
        $dll = "$alt/$name.dll"
        [IO.File]::WriteAllBytes($dll,$bytes)
    }
    if ($ManagedFrom -and (Get-FileHash -LiteralPath $dll).Hash -ne $prior[0].input) {
        throw "The managed entry for $name no longer matches the baseline."
    }
    $conversion = @($Tool,$dll,'--platform','windows','--target','x64','--jobs',"$Jobs",'-o',"$dir/project")
    if ($RuntimePack) { $conversion += @('--runtime-pack', $RuntimePack) }
    if ($name -in 'MiddlewareDispatch','ServiceProjection','ServiceConstructors','ServiceSlices','ServiceReceivers') {
        # With a framework reference these implementations live outside the output directory.
        $shared = @(dotnet --list-runtimes | ForEach-Object {
            if ($_ -match '^Microsoft\.AspNetCore\.App (11\.0\.\d+) \[(.+)\]$') {
                [pscustomobject]@{ Version=[version]$Matches[1]; Path=(Join-Path $Matches[2] $Matches[1]) }
            }
        } | Sort-Object Version -Descending)
        if (!$shared) { throw "$name needs the ASP.NET Core 11.0 shared framework." }
        $conversion += @('-r', $shared[0].Path)
    }
    if ($name -in 'BindingSignatures','PropertyAttributes','InterfaceVersions','MethodVersions','NullablePromises','ManagedWaits','ParallelBatch','ExecutionFlow','SchedulerContexts','HandleSlots','CultureCalendars','WindowsDateData','WindowsCalendars','DateFormatProviders','CalendarFormats','ConvertDispatch','BoxedDates','DateParsing','CultureOrdering','IntegerFormats','FloatingFormats','FloatingSpanFormats','NumericFactories','WindowsStringOwnership','OpenAttributes','ReceiverLookups',
        'ComWrapperCalls','GeneratedComCalls','DynamicConverters',
        'InterpreterDelegates','PropertyExpressions','ReactiveAutoRefresh','ServiceActivation','PlatformRoots','ConstructorFlow',
        'GvmFactories','GvmCalls','GenericOwners','ReflectedVariants','SharedAsync',
        'MethodSpecArrays','SharedThreadStatics','SharedTypeQueries','NullContext',
        'SpanCovariance','SharedTypeSinks','ClosedDelegateEntries','GenericConstruction','TypeHandleTables') {
        $conversion += '--closure'
    }
    if ($name -eq 'TypeHandleTables') { $conversion += @('--cpp-unit-kib','128') }
    if ($CompactTypeof) { $conversion += '--compact-typeof' }
    if ($NoILDiet) { $conversion += '--no-ildiet' }
    if ($PortableHttp) { $conversion += '--portable-http' }
    if ($name -eq 'InvariantCultures') { $conversion += '--closure' }
    $priorSharedAssert = $env:DN2CPP_SHARED_ASSERT
    try {
        if ($name -in 'InterfaceVersions','MethodVersions') { $env:DN2CPP_SHARED_ASSERT = '1' }
        Invoke-Build "$dir/convert.log" dotnet $conversion
    } finally {
        if ($name -in 'InterfaceVersions','MethodVersions') { $env:DN2CPP_SHARED_ASSERT = $priorSharedAssert }
    }
    $manifest = Get-Content -LiteralPath "$dir/project/windaot.json" -Raw | ConvertFrom-Json
    if ([bool]$manifest.compactTypeof -ne [bool]$CompactTypeof) { throw 'Unexpected typeof metadata selection.' }
    if ($manifest.ilDiet -ne !$NoILDiet) { throw 'Unexpected ILDiet mode.' }
    if ($name -in 'HttpCallback','HttpLoopback') {
        $transport = if ($PortableHttp) { 'portable' } else { 'framework' }
        if ($manifest.httpTransport -cne $transport) { throw "Expected $transport HTTP." }
    }
    if ($Globalization -and ($manifest.invariantGlobalization -ne ($Globalization -in 'Strict','Names','Text') -or
        $manifest.predefinedCulturesOnly -ne ($Globalization -in 'Strict','Only'))) {
        throw "Incorrect settings for $Globalization"
    }
    if ($name -eq 'InvariantCultures') {
        $closure = "$dir/project/generated/closure"
        $owners = @{}
        Import-Csv -LiteralPath "$closure/types.tsv" -Delimiter ([char]9) | ForEach-Object { $owners[$_.id] = $_.definition }
        $bodies = @(Import-Csv -LiteralPath "$closure/methods.tsv" -Delimiter ([char]9) |
            Where-Object { $_.body -eq '1' } | ForEach-Object { "$($owners[$_.owner])::$($_.name)" })
        $icuSource = Test-Path "$dir/project/native/runtime/core/intrinsics/dn2cpp_icu_locale.cpp"
        if ($manifest.invariantGlobalization) {
            if ($icuSource -or ($bodies -match '::(Icu|Nls|GetLocaleInfoEx|GetCalendarInfoEx|CompareStringCore|GetHashCodeOfStringCore)')) {
                throw 'Invariant output kept a native locale service.'
            }
            $expected = @('CompareInfo::InvariantGetHashCode','InvariantModeCasing::ToUpper','InvariantModeCasing::ToLower')
            if (!$manifest.predefinedCulturesOnly) {
                $expected += 'CultureInfo::VerifyCultureName','CultureData::NormalizeCultureName'
            }
        } else {
            if (!$icuSource) { throw 'Missing desktop locale adapter.' }
            $expected = @('CompareInfo::CompareStringCore','CompareInfo::GetHashCodeOfStringCore')
        }
        foreach ($item in $expected) {
            if ("System.Globalization.$item" -notin $bodies) { throw "Missing globalization method $item." }
        }
    }
    Test-GenericOutput $name $dir
    if ($name -eq 'PropertyAttributes') {
        $closure = "$dir/project/generated/closure"
        $owners = @{}
        Import-Csv -LiteralPath "$closure/types.tsv" -Delimiter "`t" |
            Where-Object { $_.definition -in 'InspectAttribute','UnrelatedAttribute' } |
            ForEach-Object { $owners[$_.id] = $_.definition }
        $bodies = @(Import-Csv -LiteralPath "$closure/methods.tsv" -Delimiter "`t" |
            Where-Object { $_.body -eq '1' -and $owners.ContainsKey($_.owner) } |
            ForEach-Object { "$($owners[$_.owner])::$($_.name)" } | Sort-Object)
        if (($bodies -join ',') -ne 'InspectAttribute::.ctor,InspectAttribute::set_Extra') {
            throw "Unexpected descriptor attribute factories: $bodies"
        }
    }
    if ($name -eq 'DynamicConverters') {
        $closure = "$dir/project/generated/closure"
        $constructed = @(Import-Csv -LiteralPath "$closure/types.tsv" -Delimiter "`t" |
            Where-Object { $_.constructed -eq '1' } | ForEach-Object definition)
        if ('InkConverter' -notin $constructed -or 'CountConverter' -notin $constructed -or
            'UnrelatedConverter' -in $constructed) {
            throw 'Expected only the requested type converters to be constructed.'
        }
    }
    if ($name -eq 'PlatformRoots') {
        $modules = @{}
        Import-Csv -LiteralPath "$dir/project/generated/closure/modules.tsv" -Delimiter "`t" |
            ForEach-Object { $modules[$_.id] = $_.assembly }
        $live = @(Import-Csv -LiteralPath "$dir/project/generated/closure/methods.tsv" -Delimiter "`t" |
            Where-Object { $_.reachable -eq '1' } | ForEach-Object { "$($modules[$_.module])::$($_.name)" })
        if ('PlatformRoots::LoadWindows' -notin $live -or
            @($live | Where-Object { $_ -in 'PlatformRoots::LoadApple','PlatformRoots::LoadLinux','PlatformRoots::LoadBsd' }).Count -or
            'ShadowPlatform::IsWindows' -notin $live -or 'ShadowPlatform::IsLinux' -notin $live) {
            throw 'Expected only the Windows loader and both namesake methods in the application library.'
        }
    }
    if ($name -in 'ManagedWaits','ParallelBatch','ExecutionFlow','SchedulerContexts','HandleSlots','CultureCalendars','WindowsDateData','WindowsCalendars','DateFormatProviders','CalendarFormats','ConvertDispatch','BoxedDates','DateParsing','CultureOrdering','IntegerFormats','FloatingFormats','FloatingSpanFormats','NumericFactories','WindowsStringOwnership','ComWrapperCalls','GeneratedComCalls') {
        $closure = "$dir/project/generated/closure"
        $owners = @{}
        Import-Csv -LiteralPath "$closure/types.tsv" -Delimiter "`t" | ForEach-Object { $owners[$_.id] = $_.definition }
        $actual = @(Import-Csv -LiteralPath "$closure/methods.tsv" -Delimiter "`t" |
            Where-Object { $_.body -eq '1' -and $_.hasIL -eq '1' } |
            ForEach-Object { "$($owners[$_.owner])::$($_.name)" })
        $expected = @('System.Threading.SemaphoreSlim::WaitAsyncCore',
                      'System.Threading.SemaphoreSlim::WaitUntilCountOrTimeoutAsync')
        if ($name -eq 'ExecutionFlow') {
            $expected = @('Capture','RestoreInternal','RunInternal','GetLocalValue','SetLocalValue','OnValuesChanged','SuppressFlow') |
                ForEach-Object { "System.Threading.ExecutionContext::$_" }
        } elseif ($name -in 'ComWrapperCalls','GeneratedComCalls') {
            $expected = @('System.Runtime.InteropServices.ComWrappers::GetOrCreateComInterfaceForObject',
                'System.Runtime.InteropServices.ComWrappers::CreateManagedObjectWrapper',
                'System.Runtime.InteropServices.ComWrappers::CallICustomQueryInterface',
                'System.Runtime.InteropServices.ComWrappers+ComInterfaceDispatch::GetInstance',
                'System.Runtime.InteropServices.ComWrappers+ManagedObjectWrapper::AsRuntimeDefined',
                'System.Runtime.InteropServices.ComWrappers+ManagedObjectWrapper::AsUserDefined',
                'System.Runtime.InteropServices.ComWrappers+ManagedObjectWrapperReleaser::Finalize')
            if ($name -eq 'GeneratedComCalls') {
                $expected += 'System.Runtime.InteropServices.Marshalling.ComExposedClassAttribute`1::GetComInterfaceEntries',
                    'System.Runtime.InteropServices.Marshalling.IUnknownDerivedAttribute`2::get_Iid',
                    'System.Runtime.InteropServices.Marshalling.ComInterfaceMarshaller`1::ConvertToUnmanaged',
                    'System.Runtime.InteropServices.Marshalling.ComInterfaceMarshaller`1::ConvertToManaged',
                    'System.Runtime.InteropServices.DynamicInterfaceCastableHelpers::IsInterfaceImplemented',
                    'System.Runtime.InteropServices.DynamicInterfaceCastableHelpers::GetInterfaceImplementation',
                    'System.Runtime.InteropServices.Marshal::GetExceptionForHRInternal'
            }
        } elseif ($name -eq 'WindowsStringOwnership') {
            $expected = @('GetSystemMaxDBCSCharSize','AllocCoTaskMem','ReAllocCoTaskMem','FreeCoTaskMem',
                'AllocHGlobal','ReAllocHGlobal','FreeHGlobal','StringToHGlobalUni','StringToCoTaskMemUTF8',
                'ZeroFreeCoTaskMemUnicode') | ForEach-Object { "System.Runtime.InteropServices.Marshal::$_" }
        } elseif ($name -eq 'SchedulerContexts') {
            $expected = @(
                'System.Threading.Tasks.TaskScheduler::FromCurrentSynchronizationContext',
                'System.Threading.Tasks.SynchronizationContextTaskScheduler::.ctor',
                'System.Threading.Tasks.SynchronizationContextTaskScheduler::QueueTask',
                'System.Threading.Tasks.SynchronizationContextTaskScheduler::TryExecuteTaskInline',
                'System.Threading.Tasks.SynchronizationContextTaskScheduler::get_MaximumConcurrencyLevel')
        } elseif ($name -eq 'CultureOrdering') {
            $expected = @('System.String::Compare','System.String::CompareTo',
                'System.StringComparer::get_CurrentCulture','System.StringComparer::get_InvariantCulture',
                'System.Collections.Comparer::Compare','System.CultureAwareComparer::Compare',
                'System.Globalization.CompareInfo::Compare','System.Globalization.CompareInfo::GetHashCode')
            foreach ($function in 'dn2cpp_locale_compare','dn2cpp_locale_hash') {
                if (!(Select-String -Path "$dir/project/generated/generated*.cpp" -SimpleMatch -Quiet -Pattern "return $function(")) {
                    throw "Missing native comparison bridge $function."
                }
            }
        } elseif ($name -eq 'NumericFactories') {
            $modules = @{}
            Import-Csv -LiteralPath "$closure/modules.tsv" -Delimiter ([char]9) |
                ForEach-Object { $modules[$_.id] = $_.assembly }
            $helper = 'ThrowFormatException_BadFormatSpecifier'
            $expected = @("System.ThrowHelper::$helper")
            $origins = Import-Csv -LiteralPath "$closure/methods.tsv" -Delimiter ([char]9) |
                Where-Object { $_.body -eq '1' -and $_.hasIL -eq '1' -and $_.name -eq $helper -and
                    $owners[$_.owner] -eq 'System.ThrowHelper' } |
                ForEach-Object { $modules[$_.module] }
            foreach ($assembly in 'System.Private.CoreLib','System.Runtime.Numerics') {
                if ($assembly -notin $origins) { throw "Missing numeric format exception helper in $assembly." }
            }
        } elseif ($name -eq 'FloatingSpanFormats') {
            $expected = @('System.Number::TryFormatFloat')
            if (@($actual | Where-Object { $_ -eq 'System.Number::TryFormatFloat' }).Count -lt 4) {
                throw 'Missing a direct Single or Double UTF-16 or UTF-8 formatter.'
            }
        } elseif ($name -eq 'FloatingFormats') {
            $expected = @('System.ThrowHelper::ThrowFormatException_BadFormatSpecifier')
            if (@($actual | Where-Object { $_ -eq 'System.Number::FormatFloat' }).Count -lt 2) {
                throw 'Missing the CoreLib Single or Double formatting implementation.'
            }
        } elseif ($name -eq 'IntegerFormats') {
            $expected = @('System.ThrowHelper::ThrowFormatException_BadFormatSpecifier')
            foreach ($type in 'Int32','UInt32','Int64','UInt64') {
                $expected += "System.Number::Format$type"
                if (@($actual | Where-Object { $_ -eq "System.Number::TryFormat$type" }).Count -lt 2) {
                    throw "Missing CoreLib UTF-16 or UTF-8 formatter for $type."
                }
            }
        } elseif ($name -eq 'ConvertDispatch') {
            $expected = 'GetTypeCode','ChangeType','DefaultToType','ToInt32','ToUInt64','ToDecimal','ToDateTime' |
                ForEach-Object { "System.Convert::$_" }
            if (@($actual | Where-Object { $_ -eq 'System.Convert::ChangeType' }).Count -lt 4) {
                throw 'Expected CoreLib ChangeType with both targets and optional providers.'
            }
        } elseif ($name -eq 'CalendarFormats') {
            $expected = @('System.DateOnly::ToString', 'System.TimeOnly::ToString',
                'System.DateTimeOffset::ToString', 'System.DateTimeFormat::Format')
            $code = [IO.File]::ReadAllText("$dir/project/generated/generated.cpp")
            foreach ($kind in 'dateonly','timeonly','datetimeoffset') {
                if (!$code.Contains("dn2cpp_$($kind)_text =")) {
                    throw "Missing boxed $kind formatter."
                }
            }
        } elseif ($name -eq 'BoxedDates') {
            $expected = @('System.DateTime::ToString','System.Globalization.DateTimeFormatInfo::GetInstance')
            if (@($actual | Where-Object { $_ -eq 'System.DateTime::TryFormat' }).Count -lt 2) {
                throw 'Missing DateTime span implementations for boxed interface calls'
            }
        } elseif ($name -eq 'DateFormatProviders') {
            $expected = @('System.DateTimeFormat::Format', 'System.Globalization.DateTimeFormatInfo::GetInstance')
            foreach ($entry in 'System.DateTime::ToString','System.DateTime::TryFormat') {
                if (@($actual | Where-Object { $_ -eq $entry }).Count -lt 2) {
                    throw "Missing managed format-provider overloads of $entry"
                }
            }
        } elseif ($name -eq 'DateParsing') {
            $expected = @('System.DateTimeParse::DoStrictParse', 'System.DateTimeParse::MatchMonthName',
                'System.Globalization.DateTimeFormatInfo::GetInstance', 'System.Globalization.DateTimeFormatInfo::Tokenize',
                'System.Globalization.DateTimeFormatInfo::get_CompareInfo', 'System.Globalization.CompareInfo::GetCompareInfo')
            $overloads = @{ Parse = 5; TryParse = 6; ParseExact = 5; TryParseExact = 4 }
            foreach ($entry in $overloads.Keys) {
                if (@($actual | Where-Object { $_ -eq "System.DateTime::$entry" }).Count -ne $overloads[$entry]) {
                    throw "Missing managed overloads of DateTime.$entry"
                }
            }
        } elseif ($name -eq 'WindowsCalendars') {
            $expected = @('System.Globalization.CultureInfo::get_OptionalCalendars',
                'System.Globalization.CultureData::get_DefaultCalendar',
                'System.Globalization.CalendarData::GetTwoDigitYearMax')
            $nls = @('System.Globalization.CalendarData::NlsGetCalendars',
                'System.Globalization.CultureData::NlsGetLocaleInfo')
            if ($manifest.invariantGlobalization) {
                foreach ($entry in $nls) {
                    if ($entry -in $actual) { throw "Invariant calendar retained $entry" }
                }
            } else {
                $expected += $nls
                $expected += 'System.Globalization.CultureInfo::GetCalendarInstanceRare'
                $header = [IO.File]::ReadAllText("$dir/project/generated/generated.h")
                if (!$header.Contains('dn2cpp_calendar_nls_available()')) {
                    throw 'Missing Windows calendar availability check.'
                }
            }
        } elseif ($name -eq 'WindowsDateData') {
            $expected = @('System.Globalization.CultureData::GetCultureData', 'System.Globalization.CultureData::GetCalendar',
                'System.Globalization.CultureData::InitUserOverride', 'System.Globalization.CultureData::GetTimeFormatsCore',
                'System.Globalization.CultureInfo::GetUserDefaultLocaleName',
                'System.Globalization.CalendarData::NlsLoadCalendarDataFromSystem',
                'System.DateTime::ToLongDateString','System.DateTime::ToLongTimeString',
                'System.DateTime::ToShortDateString','System.DateTime::ToShortTimeString',
                'System.Globalization.DateTimeFormatInfo::get_DecimalSeparator')
            if ('System.Globalization.GlobalizationMode::LoadIcu' -in $actual) {
                throw 'Windows calendar data retained ICU startup.'
            }
            if (@($actual | Where-Object { $_ -eq 'System.DateTime::GetDateTimeFormats' }).Count -ne 4) {
                throw 'Missing managed overloads of DateTime.GetDateTimeFormats'
            }
        } elseif ($name -eq 'CultureCalendars') {
            $expected = @(
                'System.Globalization.CultureInfo::get_Calendar', 'System.Globalization.CultureInfo::get_DateTimeFormat',
                'System.Globalization.CultureInfo::set_DateTimeFormat', 'System.Globalization.CultureInfo::Clone',
                'System.Globalization.CultureInfo::ReadOnly', 'System.Globalization.CultureData::get_Invariant',
                'System.Globalization.CultureData::get_DefaultCalendar', 'System.Globalization.Calendar::GetWeekOfYear',
                'System.Globalization.GregorianCalendar::AddMonths', 'System.Globalization.DateTimeFormatInfo::Clone',
                'System.Globalization.DateTimeFormatInfo::ReadOnly', 'System.Globalization.DateTimeFormatInfo::get_Calendar',
                'System.Globalization.DateTimeFormatInfo::set_Calendar', 'System.Globalization.DateTimeFormatInfo::GetInstance')
        } elseif ($name -eq 'HandleSlots') {
            $expected = @('System.Runtime.DependentHandle::get_TargetAndDependent',
                'System.Runtime.InteropServices.GCHandle::Equals', 'System.Threading.Thread::AllocateDataSlot',
                'System.Threading.Thread::GetData', 'System.Threading.Thread::SetData',
                'System.Globalization.CultureInfo::get_OptionalCalendars')
        } elseif ($name -eq 'ManagedWaits') {
            $expected += 'System.Threading.CountdownEvent::get_WaitHandle','System.Threading.ManualResetEventSlim::get_WaitHandle'
        } else {
            $expected += 'System.Threading.Tasks.Parallel::ForEachAsync'
        }
        foreach ($method in $expected) {
            if ($method -notin $actual) { throw "Missing managed implementation of $method" }
        }
    }
    if ($name -in 'InterpreterDelegates','PropertyExpressions','ReactiveAutoRefresh') {
        $folder = "$dir/project/generated/closure"
        $owners = @{}
        $handlers = @{}
        Import-Csv -LiteralPath "$folder/types.tsv" -Delimiter "`t" | ForEach-Object {
            $owners[$_.id] = $_.definition
            if ($_.owner -ceq '[System.Private.CoreLib]System.Func`2[[System.Private.CoreLib]System.Object[],[System.Private.CoreLib]System.Object]' -and $_.typeInfo -eq '1') {
                $handlers[$_.id] = $true
            }
        }
        $live = @(Import-Csv -LiteralPath "$folder/methods.tsv" -Delimiter "`t" |
            Where-Object { $_.body -eq '1' -and $_.hasIL -eq '1' } |
            ForEach-Object { "$($owners[$_.owner])::$($_.name)" })
        foreach ($expected in 'System.Linq.Expressions.Expression`1::Compile',
            'System.Linq.Expressions.Interpreter.LightCompiler::CompileTop',
            'System.Linq.Expressions.Interpreter.LightLambda::MakeDelegate',
            'System.Linq.Expressions.Interpreter.LightLambda::Run',
            'System.Linq.Expressions.Interpreter.LightLambda::RunVoid',
            'System.Dynamic.Utils.DelegateHelpers::CreateObjectArrayDelegate') {
            if ($expected -notin $live) { throw "Missing managed expression interpreter method $expected" }
        }
        if ('System.Linq.Expressions.Compiler.LambdaCompiler::Compile' -in $live -or
            'System.Dynamic.Utils.DelegateHelpers::CreateObjectArrayDelegateRefEmit' -in $live) {
            throw 'The expression compiler requires dynamic code'
        }
        if (!(Import-Csv -LiteralPath "$folder/members.tsv" -Delimiter "`t" | Where-Object {
            $handlers.ContainsKey($_.owner) -and $_.name -eq 'Invoke' -and $_.direct -eq '1' -and $_.invoke -eq '1'
        })) { throw 'Missing the interpreter handler invocation row' }
        if ($name -eq 'InterpreterDelegates') {
            $expectedMethods = @{ Forwarded='1'; ListedOnly='0'; Unrelated='0' }
            foreach ($row in Import-Csv -LiteralPath "$folder/members.tsv" -Delimiter ([char]9)) {
                if ($owners[$row.owner] -cne 'CallTargets' -or $row.kind -ne 'method' -or
                    $row.name -notin 'Forwarded','ListedOnly','Unrelated') { continue }
                $expectedFlag = $expectedMethods[$row.name]
                if ($null -eq $expectedFlag -or $row.direct -ne $expectedFlag -or $row.invoke -ne $expectedFlag) {
                    throw "Unexpected expression target retention for $($row.name)."
                }
                $expectedMethods.Remove($row.name)
            }
            if ($expectedMethods.Count) { throw 'Missing expression test members.' }
        }
    }
    if ($name -eq 'OpenAttributes') {
        $folder = "$dir/project/generated/closure"
        $owners = @{}
        Import-Csv -LiteralPath "$folder/types.tsv" -Delimiter "`t" | ForEach-Object { $owners[$_.id] = $_.definition }
        $live = @(Import-Csv -LiteralPath "$folder/methods.tsv" -Delimiter "`t" |
            Where-Object { $_.reachable -eq '1' } |
            ForEach-Object { "$($owners[$_.owner])::$($_.name)" })
        if ('Entries::GetComInterfaceEntries' -notin $live -or 'InterfaceInfo::get_Iid' -notin $live -or
            @($live | Where-Object { $_ -match '^(MetadataOnlyAttribute|UnrelatedAttribute).*::\.ctor$' }).Count) {
            throw 'Unexpected generic attribute constructor or missing static interface implementation'
        }
    }
    if ($name -eq 'NullablePromises') {
        $closure = "$dir/project/generated/closure"
        $types = @(Import-Csv -LiteralPath "$closure/types.tsv" -Delimiter "`t" |
            Where-Object { $_.definition -eq 'System.Threading.Tasks.TaskCompletionSource`1' -and
                $_.owner.Contains('System.Nullable`1') })
        $layout = @($types | Where-Object { $_.owner.Contains('[<width>]') })
        if (!$layout.Count -or '1' -in $layout.typeInfo) { throw 'Expected a layout-only nullable promise.' }
        foreach ($arg in '[NullablePromises]First','[NullablePromises]Second','[System.Private.CoreLib]System.Int32',
                          '[System.Private.CoreLib]System.Int64','[System.Private.CoreLib]System.Double') {
            if (!($types | Where-Object { $_.owner.Contains($arg) -and $_.typeInfo -eq '1' })) {
                throw "Missing exact nullable promise type for $arg"
            }
        }
    }
    if ($name -eq 'MethodVersions') {
        $closure = "$dir/project/generated/closure"
        $methods = @(Import-Csv -LiteralPath "$closure/methods.tsv" -Delimiter "`t")
        $missing = @(Import-Csv -LiteralPath "$closure/missing-methods.tsv" -Delimiter "`t")
        $records = @($methods | Where-Object { $_.id -in $missing.id })
        if (($records.name | Sort-Object -Unique) -join ',' -ne 'Bind,Changed,Removed' -or
            @($missing | Where-Object { [int]$_.ilOffset -le 0 -or $_.signature -notlike '* Writer.*' }).Count) {
            throw 'Expected the displaced calls and delegate but no unreachable method.'
        }
        $types = @(Import-Csv -LiteralPath "$closure/missing-types.tsv" -Delimiter "`t")
        $uses = @($methods | Where-Object { $_.id -in $types.id })
        if (($uses.name | Sort-Object -Unique) -join ',' -ne 'Deleted,TypeOnly' -or
            @($types | Where-Object { $_.assembly -cne 'MethodContracts' -or $_.type -cne 'Retired' }).Count) {
            throw 'Expected the deleted type in the dictionary and type token.'
        }
    }
    if ($name -eq 'InterfaceVersions') {
        $closure = "$dir/project/generated/closure"
        $missing = @(Import-Csv -LiteralPath "$closure/missing-methods.tsv" -Delimiter "`t")
        $records = @(Import-Csv -LiteralPath "$closure/methods.tsv" -Delimiter "`t" |
            Where-Object { $_.id -in $missing.id })
        if ($missing.Count -ne 3 -or ($records.name | Sort-Object) -join ',' -ne 'Bind,Incompatible,Moved' -or
            @($missing | Where-Object { [int]$_.ilOffset -le 0 }).Count -or
            @($missing | Where-Object { $_.signature -like '*ITransfer.Send(*Nullable*' }).Count -ne 2 -or
            @($missing | Where-Object { $_.signature -ceq 'System.Int32 ITransfer.Move(System.Int32)' }).Count -ne 1) {
            throw 'Expected the displaced overload and moved interface method at their original IL offsets.'
        }
        $fields = @(Import-Csv -LiteralPath "$closure/missing-fields.tsv" -Delimiter "`t")
        $fieldCalls = @(Import-Csv -LiteralPath "$closure/methods.tsv" -Delimiter "`t" |
            Where-Object { $_.id -in $fields.id })
        if (($fieldCalls.name | Sort-Object -Unique) -join ',' -ne 'AddressChanged,ReadChanged,WriteChanged' -or
            @($fields | Where-Object { [int]$_.ilOffset -le 0 -or $_.signature -cne 'System.Int32 Slots`1.Changed' -or
                $_.replacement -cne 'System.UInt32' }).Count) {
            throw 'Expected the displaced field signature and IL offset for all three instance instructions.'
        }
    }
    if ($name -eq 'ConcatBoxes' -and !(Select-String -LiteralPath "$dir/project/generated/generated.cpp" -Quiet `
            -SimpleMatch 'dn2cpp_date_to_string =')) {
        throw 'String.Concat(object) did not retain the CoreLib date formatter.'
    }
    if ($name -eq 'DateChangeReach') {
        $code = [IO.File]::ReadAllText("$dir/project/generated/generated.cpp")
        if (!$code.Contains('dn2cpp_date_to_string =') -or !$code.Contains('dn2cpp_set_format_provider_dispatch(')) {
            throw 'ChangeType did not retain the date formatter and format provider slot.'
        }
    }
    $config = @('-S',"$dir/project",'-B',"$dir/native",'-G','Ninja','-DCMAKE_BUILD_TYPE=Release')
    if ($RuntimeExport) { $config += "-DDN2CPP_RUNTIME_EXPORT=$RuntimeExport" }
    Invoke-Build "$dir/configure.log" cmake $config
    Invoke-Build "$dir/build.log" cmake @('--build',"$dir/native",'--target','app','--parallel',"$Jobs")
    if ($probe) {
        # CoreCLR and the generated program must load the same helper DLL.
        $helper = "$dir/managed/$probe.dll"
        $compile = @('/nologo','/EHsc','/O2','/LD',"/Fe$helper",
            "/Fo$dir/native/CMakeFiles/$probe.obj","$PSScriptRoot/$name/$probe.cpp",
            '/link','/INCREMENTAL:NO',"/IMPLIB:$dir/native/CMakeFiles/$probe.lib")
        if ($name -eq 'StringArrayMarshalling') {
            # Source contains UTF-16 literals. Out strings use the COM task allocator.
            $compile = @('/utf-8') + $compile + 'ole32.lib'
        }
        if ($name -eq 'ComWeakRcw') {
            $compile += @('ole32.lib', 'runtimeobject.lib')
        }
        Invoke-Build "$dir/helper.log" cl.exe $compile
        Copy-Item -LiteralPath $helper -Destination "$dir/native/bin"
    }
    $modes = @('default')
    if ($name -eq 'ReceiverLookups') {
        $null = Invoke-Probe "$dir/check-trimming" $exe @('--check-trimming') 0
    }
    if ($name -eq 'NameVisibility') {
        $unlisted = @('Called','Dead','PublicDead','Unreached')
        $null = Invoke-Probe "$dir/check-names" $exe $unlisted 0
        $rows = [IO.File]::ReadAllLines("$dir/check-names.out")
        foreach ($type in $unlisted) {
            if ("$type missing" -cnotin $rows) { throw "Unexpected name for $type" }
        }
    }
    if ($name -eq 'HttpLoopback' -and $PortableHttp) {
        $null = Invoke-Probe "$dir/portable" $exe @('--portable-contract') 0
        if ([IO.File]::ReadAllText("$dir/portable.err") -or
            [IO.File]::ReadAllText("$dir/portable.out") -cne "stream callbacks rejected before connecting`n") {
            throw 'Unexpected portable callback result.'
        }
    }
    if ($name -eq 'WindowsOverlappedFiles') {
        $scratch = (New-Item -ItemType Directory -Path "$dir/file tests").FullName
    }
    $imageRoot = ''
    if ($name -eq 'WindowsImagePaths') {
        $imageRoot = (New-Item -ItemType Directory -Path "$dir/路径 & Ω 🌿").FullName
        $copy = Join-Path $imageRoot '示例 程序.exe'
        Copy-Item -LiteralPath $exe -Destination $copy
        $exe = $copy
        [IO.File]::WriteAllBytes("$imageRoot/数据.bin", [byte[]](42, 37, 193, 255))
    }
    if ($name -eq 'ComWrapperCalls') { $modes += 'foreign' }
    if ($name -eq 'GeneratedComCalls') { $modes += 'instances' }
    if ($name -eq 'WindowsRuntime') { $modes += 'exit' }
    if ($name -eq 'ObjectOverrides') { $modes += 'sparse' }
    if ($name -eq 'ServiceReceivers') { $modes += 'reverse' }
    if ($name -eq 'OpenAttributes') { $modes += 'typed' }
    if ($name -eq 'MethodHandleIdentity') { $modes += 'strict' }
    if ($name -eq 'FieldHandles') { $modes += 'invalid' }
    if ($name -eq 'RoundDigits') { $modes += 'messages' }
    if ($name -eq 'ThreadCallbacks') {
        # Only WindAOT diagnoses waits with no remaining source of progress.
        $null = Invoke-Probe "$dir/empty" $exe @('--empty') 0
        $empty = [IO.File]::ReadAllText("$dir/empty.err")
        if ([IO.File]::ReadAllText("$dir/empty.out").Trim() -cne 'empty waits detected' -or
            [regex]::Matches($empty, 'dn2cpp: async: deadlock').Count -ne 9) {
            throw "Unexpected diagnostics for empty waits. See $dir"
        }
    }
    if ($name -in 'ReflectionCaches','ReflectionFlows') { $modes += 'alternate' }
    foreach ($mode in $modes) {
        $options = @()
        $status = 0
        if ($mode -eq 'exit') { $options += $mode; $status = 23 }
        if ($mode -eq 'sparse') { $options += '--sparse' }
        if ($mode -eq 'typed') { $options += '--typed' }
        if ($mode -eq 'strict') { $options += '--strict' }
        if ($mode -eq 'invalid') { $options += '--invalid' }
        if ($mode -eq 'messages') { $options += '--messages' }
        if ($mode -eq 'foreign') { $options += '--foreign' }
        if ($mode -eq 'instances') { $options += '--instances' }
        if ($mode -in 'alternate','reverse') { $options += $mode }
        if ($name -eq 'DependencyMethods') { $options += 'Operations' }
        if ($name -eq 'NameVisibility') {
            $options += 'TokenOnly','TokenOnly, NameVisibility','TokenOnly, WrongAssembly','ByLiteral',
                'Parent','Parent+Nested','Child','Base','Box`1','Box`1[[Argument, NameVisibility]], NameVisibility',
                'Argument','ByDependency','Program'
        }
        if ($name -eq 'WindowsOverlappedFiles') { $options += $scratch }
        $managedOptions = @($dll) + $options
        if ($name -eq 'AppContextStore') {
            # The two processes start from the same working directory but
            # each base must be the actual entry image's parent.
            $managedOptions += [IO.Path]::GetDirectoryName($dll) + [IO.Path]::DirectorySeparatorChar
            $options += [IO.Path]::GetDirectoryName($exe) + [IO.Path]::DirectorySeparatorChar
        }
        if ($name -eq 'WindowsImagePaths') {
            $managedOptions += (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
            $managedOptions += [IO.Path]::GetDirectoryName($dll)
            $managedOptions += $imageRoot
            $options += $exe, $imageRoot, $imageRoot
        }
        # Console would introduce unrelated formatting roots into these probes.
        $silent = $name -in 'ConcatBoxes','DateChangeReach'
        $expected = Invoke-Probe "$dir/$mode-managed" dotnet $managedOptions $status $imageRoot -Silent:$silent
        for ($i=1; $i -le $Repeat; ++$i) {
            $observed = Invoke-Probe "$dir/$mode-native-$i" $exe $options $status $imageRoot -Silent:$silent
            if ($expected.stdout -ne $observed.stdout -or $expected.stderr -ne $observed.stderr) {
                throw "Output mismatch in $name ($mode, run $i). See $dir"
            }
        }
        if ($name -eq 'WindowsOverlappedFiles' -and (Get-ChildItem -LiteralPath $scratch -Force)) {
            throw 'An overlapped file test left data in the test directory.'
        }
        Write-Host "PASS $name $mode $($expected.lines) lines, $Repeat native runs"
        [ordered]@{ case=$name; mode=$mode; repeat=$Repeat; expected=$expected; httpTransport=$manifest.httpTransport
            input=(Get-FileHash $dll).Hash; managedFiles=$managedFiles; image=(Get-FileHash $exe).Hash }
    }
}
[ordered]@{ tool=(Get-FileHash $Tool).Hash; compactTypeof=[bool]$CompactTypeof; ilDiet=!$NoILDiet; globalization=$Globalization; results=@($results) } |
    ConvertTo-Json -Depth 7 | Set-Content -LiteralPath "$Out/contracts.json" -Encoding utf8NoBOM
