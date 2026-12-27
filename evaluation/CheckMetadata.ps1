#requires -Version 7.2
# Inspect the GenericOwners or GvmFactories fixture. The native run checks the method
# identities and values. These assertions also catch an unintentional return
# to repeated per-slot pointers or a range that reads past the backing array.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Generated, [switch]$RequireMethodRuns)
$ErrorActionPreference = 'Stop'
$files = Get-ChildItem -LiteralPath $Generated -File -Filter 'generated*.cpp'
$code = ($files | ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join "`n"
if (Select-String -LiteralPath "$Generated/generated.h" -Pattern 'constexpr auto parmpool_\d+ = .*::from_static\(' -Quiet) {
    throw 'Packed parameters should only publish their raw array declarations.'
}

# Nonnegative Int32 offsets index the pooled bytes. Negative values belong
# to the separate literal list.
$registry = [regex]::Match($code, '(?m)^const Dn2CppTypeRegEntry dn2cpp_type_registry\[\] = (.*);')
$header = [IO.File]::ReadAllText("$Generated/generated.h")
$pool = [regex]::Match($header, 'extern const char md_name_pool\[(\d+)\];')
$poolSize = [int]$pool.Groups[1].Value
$nameIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($label in [regex]::Matches($header, 'static constexpr int32_t (md_offset_\d+) = (\d+);')) {
    if (!$nameIds.Add($label.Groups[1].Value) -or [int]$label.Groups[2].Value -ge $poolSize) {
        throw 'Invalid or duplicate name offset.'
    }
}
$typed = 0
foreach ($ref in [regex]::Matches($registry.Groups[1].Value, '\bmd_offset_\d+\b')) {
    if (!$nameIds.Contains($ref.Value)) { throw 'Registry references an unknown name offset.' }
    $typed++
}
if (!$registry.Success -or !$typed -or $registry.Value.Contains('md_name_pool')) { throw 'Unbounded registry name offsets.' }

function Read-VirtualArray([string]$Name) {
    $match = [regex]::Matches($code, "(?s)\bdn2cpp_virtual_method_$Name\[\] = \{\r?\n(.*?)\r?\n\};")
    if ($match.Count -ne 1) { throw "Expected one virtual method $Name array." }
    return $match[0].Groups[1].Value
}

$owners = @( (Read-VirtualArray 'owners') -split '\r?\n' )
$descriptions = @( (Read-VirtualArray 'descriptions') -split '\r?\n' )
function Get-MethodIndexCount([string]$Symbol, [string]$Values, [int]$OwnerCount, [int]$DescriptionCount) {
    $packed = $code.Contains("extern const uint32_t $Symbol[] = {")
    $shape = if ($packed) { '(\d+)u,' } else { '\{(\d+),(\d+)\},' }
    if (($Values -creplace $shape,'').Trim()) { throw "Malformed method index in $Symbol" }
    $pairs = [regex]::Matches($Values, $shape)
    foreach ($pair in $pairs) {
        if ($packed) {
            $bits = [uint32]$pair.Groups[1].Value
            $owner = $bits -band 65535
            $description = $bits -shr 16
        } else {
            $owner = [uint32]$pair.Groups[1].Value
            $description = [uint32]$pair.Groups[2].Value
        }
        if ($owner -ge $OwnerCount -or $description -ge $DescriptionCount) {
            throw "Invalid method indices in $Symbol ($owner, $description)"
        }
    }
    if ($code.Contains('dn2cpp_virtual_method_index = ')) {
        $expected = if ($packed) { "{ $Symbol, nullptr }" } else { "{ nullptr, $Symbol }" }
        if (!$code.Contains($expected)) { throw "Unmatched row representation for $Symbol" }
    }
    return $pairs.Count
}
$rowCount = Get-MethodIndexCount dn2cpp_virtual_method_rows (Read-VirtualArray 'rows') $owners.Count $descriptions.Count
$pattern = 'extern const Dn2CppVirtualMethodRange (\w+) = \{ (\w+), (\d+), (\d+) \};'
$definitions = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$tables = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$total = 0
foreach ($range in [regex]::Matches($code, $pattern)) {
    $first = [int]$range.Groups[3].Value
    $count = [int]$range.Groups[4].Value
    if ($count -lt 1 -or $first + $count -gt $rowCount -or
        !$definitions.Add($range.Groups[1].Value) -or !$tables.Add($range.Groups[2].Value)) {
        throw "Invalid virtual method range $($range.Value)."
    }
    $total += $count
}
foreach ($symbol in [regex]::Matches((Read-VirtualArray 'ranges'), '&(\w+),')) {
    if (!$definitions.Remove($symbol.Groups[1].Value)) { throw 'Invalid diagnostic range reference.' }
}
if ($definitions.Count -or $rowCount -eq 0 -or $rowCount -ge $total) {
    throw 'Expected referenced, shared diagnostic rows.'
}

$pools = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$used = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($match in [regex]::Matches($code, '(?m)^extern const void\* const (md_ptr_\d+)\[\] =')) {
    if (!$pools.Add($match.Groups[1].Value)) { throw 'Duplicate pointer pool.' }
}
$blocks = [regex]::Matches($code, '(?m)^    (md_ptr_\d+),\r?$')
foreach ($match in $blocks) { $null = $used.Add($match.Groups[1].Value) }
if (!$pools.Count -or !$pools.SetEquals($used) -or $pools.Count -ge $blocks.Count -or
    (Select-String -LiteralPath "$Generated/generated.h" -Pattern '\bmd_ptr_\d+\b' -Quiet)) {
    throw 'Expected complete translation-unit pointer pools with private declarations.'
}

function Read-ImageArray([string]$Name) {
    $array = [regex]::Matches($code, "(?s)\b$Name\[\] = \{\r?\n(.*?)\r?\n\};")
    if ($array.Count -ne 1) { throw "Expected one $Name array." }
    return $array[0].Groups[1].Value
}

$interfaceCount = 0
if ($code.Contains("dn2cpp_itf_rows[] = {")) {
    $iOwners = @((Read-ImageArray dn2cpp_itf_owners) -split '\r?\n')
    $iMethods = @((Read-ImageArray dn2cpp_itf_methods) -split '\r?\n')
    $interfaceCount = Get-MethodIndexCount dn2cpp_itf_rows (Read-ImageArray dn2cpp_itf_rows) $iOwners.Count $iMethods.Count
    $bounds = [uint32[]]((Read-ImageArray dn2cpp_itf_bounds).Trim().TrimEnd(',') -split ',\s*')
    if ($iOwners[0].Trim() -ne 'nullptr,' -or $bounds[0] -ne 0 -or $bounds[-1] -ne $interfaceCount) {
        throw 'Missing interface sentinel or incorrect row extent.'
    }
    for ($i=1; $i -lt $bounds.Length; $i++) {
        if ($bounds[$i] -lt $bounds[$i - 1]) { throw 'Decreasing interface row bounds.' }
    }
}

function Read-MetadataUnsigned([byte[]]$Data, [ref]$Position, [int]$End) {
    [uint64]$value = 0
    for ($shift=0; $shift -lt 64; $shift+=7) {
        if ($Position.Value -ge $End) { throw 'Truncated metadata ULEB128.' }
        $b = $Data[$Position.Value]
        $Position.Value++
        if ($shift -eq 63 -and $b -gt 1) { throw 'Overflow in metadata ULEB128.' }
        $value = $value -bor ([uint64]($b -band 127) -shl $shift)
        if ($b -lt 128) {
            if ($shift -and !$b) { throw 'Nonminimal metadata ULEB128.' }
            return $value
        }
    }
    throw 'Unterminated metadata ULEB128.'
}

# The image initializer selects the mask representation. Other changes to the
# runtime can bump the ABI version independently of this encoding.
$image = [regex]::Matches($code, '(?m)^const Dn2CppMetadataImage dn2cpp_metadata_image = \{ (.*) \};\r?$')
if ($image.Count -ne 1) { throw 'Expected one metadata image.' }
$fields = $image[0].Groups[1].Value -split ',\s*'
if ($fields.Count -notin 3,5,6 -or $fields[1] -cne 'md_extent_groups' -or $fields[2] -cne 'md_extents') {
    throw 'Invalid image extent directory.'
}
$indexed = $fields.Count -ge 5
$runLayout = $fields.Count -eq 6
$masks = @()
if ($indexed) {
    $masks = @((Read-ImageArray 'md_presence_masks') -split '\r?\n' | ForEach-Object {
        if ($_ -cnotmatch '^\s*(\d+)ULL,$') { throw 'Invalid presence mask value.' }
        [uint64]$Matches[1]
    })
    if ($fields[3] -cne 'md_presence_masks' -or !$masks.Count -or $masks.Count -ne [int]$fields[4]) {
        throw 'Invalid presence mask directory.'
    }
} elseif ($code.Contains('md_presence_masks')) { throw 'Unexpected presence indices in raw-mask image.' }

# Check the live root against the exported runtime, or the matching checkout
# for raw emitter tests. A version number alone cannot validate the contract.
$runtime = "$Generated/../native/runtime/core/dn2cpp_metadata.h"
if (!(Test-Path -LiteralPath $runtime)) { $runtime = "$PSScriptRoot/../runtime/core/dn2cpp_metadata.h" }
$schema = [IO.File]::ReadAllText($runtime)
$marker = [regex]::Match($schema, 'extern const uint8_t (dn2cpp_metadata_row_layout_\w+);')
$root = [regex]::Match($code, '(?m)^extern const void\* const md_ptr_0\[\] = .*&(dn2cpp_metadata_row_layout_\w+) \};\r?$')
if (!$marker.Success -or !$root.Success -or $marker.Groups[1].Value -cne $root.Groups[1].Value) {
    throw 'Missing or stale metadata ABI marker in the image root.'
}
if ($indexed -ne ($schema -cmatch '\bpresenceMasks\s*;')) { throw 'Image and runtime disagree on presence masks.' }

if ($runLayout -ne ($schema -cmatch '\bmethodRuns\s*;')) { throw 'Method run layout mismatch.' }

$groups = [regex]::Matches((Read-ImageArray 'md_extent_groups'), '\{ (\d+)u, (\d+)u \},')
$extents = [regex]::Matches((Read-ImageArray 'md_extents'), '\{ (md_record_\w+), (\d+) \},')
$blockCount = [regex]::Match($code, 'dn2cpp_metadata_block_count = (\d+);')
if ([int]$blockCount.Groups[1].Value -ne $blocks.Count -or $groups.Count -ne [Math]::Ceiling($blocks.Count/16.0)) {
    throw 'Wrong block or extent group count.'
}
$ranges = @{}
$next = 0
for ($g=0; $g -lt $groups.Count; $g++) {
    if ([int]$groups[$g].Groups[1].Value -ne $next) { throw 'Wrong extent group base.' }
    $bits = [uint32]$groups[$g].Groups[2].Value
    for ($bit=0; $bit -lt 32; $bit++) {
        if (!(($bits -shr $bit) -band 1)) { continue }
        $block = 16*$g + ($bit -shr 1)
        if ($block -ge $blocks.Count -or $next -ge $extents.Count) { throw 'Missing extent or block.' }
        $symbol = $extents[$next].Groups[1].Value
        if ($ranges.ContainsKey($symbol)) { throw "Duplicate extent $symbol." }
        $ranges[$symbol] = @{ block=$block; size=[int]$extents[$next].Groups[2].Value; ctor=$bit -band 1 }
        $next++
    }
}
if ($next -ne $extents.Count) { throw 'Unreferenced member extent.' }

# A constexpr handle needs a visible array bound. In particular, MSVC treats
# an incomplete extern array as size zero during constant evaluation.
$declared = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($decl in [regex]::Matches($header + $code, 'extern const uint8_t (md_record_\w+)\[(\d*)\];')) {
    $symbol = $decl.Groups[1].Value
    if (!$ranges.ContainsKey($symbol)) { continue }
    if ([int]$decl.Groups[2].Value -ne $ranges[$symbol].size) { throw "Wrong member array bound for $symbol." }
    $null = $declared.Add($symbol)
}
if ($declared.Count -ne $ranges.Count) { throw 'Missing member array declaration.' }

$slots = @{}
foreach ($pool in [regex]::Matches($code, '(?m)^extern const void\* const (md_ptr_\d+)\[\] = \{ (.*) \};\r?$')) {
    $values = $pool.Groups[2].Value -creplace '^\(const void\*\)\(','' -creplace '\)$',''
    $slots[$pool.Groups[1].Value] = $values -csplit '\), \(const void\*\)\('
}
$runs = @()
if ($runLayout -and $fields[5] -cne 'nullptr') {
    $directory = [regex]::Match($code, 'md_method_run_directory = \{ md_method_runs, (\d+), md_method_run_items, (\d+) \};')
    if ($fields[5] -cne '&md_method_run_directory' -or !$directory.Success) { throw 'Invalid method run directory.' }
    $shapeCount = [regex]::Matches((Read-ImageArray 'md_method_shapes'), '(?m)^\s*\{ ').Count
    $items = @((Read-ImageArray 'md_method_run_items') -split '\r?\n' | ForEach-Object {
        if ($_ -cnotmatch '^\s*\{ (\d+), (\d+), (\d+) \},$') { throw 'Malformed method run item.' }
        ,@([int]$Matches[1], [int]$Matches[2], [int]$Matches[3])
    })
    if ($items.Count -ne [int]$directory.Groups[2].Value) { throw 'Wrong method item count.' }
    $runs = @((Read-ImageArray 'md_method_runs') -split '\r?\n' | ForEach-Object {
        if ($_ -cnotmatch '^\s*\{ (md_record_\w+) \+ (\d+), ((?:\d+, ){12}\d+) \},$') { throw 'Malformed method run.' }
        $key = $Matches[1]
        $offset = [int]$Matches[2]
        $v = [int[]]($Matches[3] -split ', ')
        $range = $ranges[$key]
        $first = $v[1]
        $count = $v[3]
        $limit = $v[12]
        if (!$range -or $range.ctor -or $range.block -ne $v[0] -or ($offset -band 1) -or
            !$count -or $count -gt 65535 -or $offset+4*$count -gt $range.size -or
            $first -gt $items.Count-$count -or $v[4] -ge $shapeCount -or !$v[2] -or !$v[11] -or
            $limit -gt 65535 -or $limit -gt $slots[$blocks[$v[0]].Groups[1].Value].Count) {
            throw 'Invalid method run bounds.'
        }
        foreach ($slot in $v[5..9]) {
            if (!$slot -or $slot -gt $limit) { throw 'Invalid shared method pointer.' }
        }
        @{ symbol=$key; offset=$offset; owner=$v[5]; count=$count; first=$first; limit=$limit; seen=0 }
    })
    if ($runs.Count -ne [int]$directory.Groups[1].Value) { throw 'Wrong method run count.' }
} elseif ($code.Contains('md_method_run_directory')) { throw 'Unregistered method runs.' }
$members = @{}
$nextRow = @{}
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($array in [regex]::Matches($code, 'alignas\(2\) extern const uint8_t (md_record_\w+)\[\] = \{([\d,\s]+)\};')) {
    $symbol = $array.Groups[1].Value
    if (!$ranges.ContainsKey($symbol)) { continue }
    $range = $ranges[$symbol]
    $bytes = [byte[]]($array.Groups[2].Value.Trim().TrimEnd(',') -split ',\s*')
    if (!$seen.Add($symbol) -or $bytes.Length -ne $range.size) { throw "Invalid backing array for $symbol." }
    $pointers = $slots[$blocks[$range.block].Groups[1].Value]
    $pos = 0
    while ($pos -lt $bytes.Length) {
        $start = $pos
        $owner = Read-MetadataUnsigned $bytes ([ref]$pos) $bytes.Length
        $length = Read-MetadataUnsigned $bytes ([ref]$pos) $bytes.Length
        if ($owner -ne $range.block -or $length -lt 4 -or ($length -band 1) -or $length -gt ($bytes.Length-$start)) {
            throw "Invalid member header in $symbol at $start."
        }
        $end = $start + [int]$length
        $mask = Read-MetadataUnsigned $bytes ([ref]$pos) $end
        if ($indexed) {
            if ($mask -ge $masks.Count) { throw 'Presence index outside the image table.' }
            $mask = $masks[[int]$mask]
        }
        if ($mask -shr 63) {
            $runIndex = $mask -band [uint64]4294967295
            if (($mask -shr 32) -ne [uint64]2147483648 -or $runIndex -ge $runs.Count -or $length -ne 4) {
                throw 'Unknown compact method record.'
            }
            $run = $runs[[int]$runIndex]
            if ($run.symbol -cne $symbol -or $run.seen -ge $run.count -or $start -ne $run.offset+4*$run.seen) {
                throw 'Method run crossed a table boundary.'
            }
            foreach ($slot in $items[$run.first+$run.seen]) {
                if (!$slot -or $slot -gt $run.limit) { throw 'Invalid method run pointer.' }
            }
            $members["$symbol+$start"] = $pointers[$run.owner-1]
            $run.seen++
            # Use the usual tail check after accounting for the compact record.
            $mask = 0
        }
        # Dn2CppMethodInfo has 36 columns. Column 1 is the declaring type.
        if (!$members.ContainsKey("$symbol+$start") -and (($mask -shr 36) -or !($mask -band 2))) {
            throw 'Invalid method presence mask.'
        }
        for ($field=0; $mask; $field++) {
            if ($mask -band 1) {
                $value = Read-MetadataUnsigned $bytes ([ref]$pos) $end
                if ($field -eq 1) {
                    if (!$value -or $value -gt $pointers.Count) { throw 'Invalid declaring type index.' }
                    $members["$symbol+$start"] = $pointers[[int]$value-1]
                }
            }
            $mask = $mask -shr 1
        }
        if ($end-$pos -gt 1 -or ($pos -lt $end -and $bytes[$pos])) { throw 'Invalid member padding.' }
        $nextRow["$symbol+$start"] = $end
        $pos = $end
    }
}
if ($seen.Count -ne $ranges.Count) { throw 'Missing member backing array.' }
foreach ($run in $runs) {
    if ($run.seen -ne $run.count) { throw 'Incomplete method run.' }
}

$references = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($address in [regex]::Matches($code, '\b(md_record_\w+) \+ (\d+) \+ 1\b')) {
    $symbol = $address.Groups[1].Value
    if (!$ranges.ContainsKey($symbol)) { continue }
    $key = "$symbol+" + $address.Groups[2].Value
    if (!$members.ContainsKey($key)) { throw "Handle outside a row boundary at $key." }
    $null = $references.Add($key)
}

# Resolve the actual type -> reflection data -> constructor table chain. A
# stale alias or a reference to a different valid row must not pass this test.
function Test-ConstructorRecords {
    if (($header + $code) -cmatch '\b(?:ctortab|methtab|fldtab|proptab|eventtab)_Scope_Builder_\w+ = Dn2CppMetadataTable') {
        throw 'An ordinary packed table still publishes an unused alias.'
    }
    $pattern = '(?m)^const Dn2CppTypeInfo (ti_Scope_Builder_\w+) = \{ [^\r\n]*?Dn2CppMetadataHandle<Dn2CppTypeReflection>::from_raw\((md_record_\w+) \+ (\d+) \+ 1\)'
    $builders = [regex]::Matches($code, $pattern)
    $interior = 0
    $owners = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($builder in $builders) {
        $name = $builder.Groups[1].Value
        $record = $builder.Groups[2].Value
        $start = [int]$builder.Groups[3].Value
        $array = [regex]::Matches($code, "alignas\(2\) static const uint8_t $record\[\] = \{([\d,\s]+)\};")
        if ($array.Count -ne 1 -or ($start -band 1)) { throw "Bad reflection record for $name." }
        $data = [byte[]]($array[0].Groups[1].Value.Trim().TrimEnd(',') -split ',\s*')
        $pos = $start
        $block = Read-MetadataUnsigned $data ([ref]$pos) $data.Length
        $length = Read-MetadataUnsigned $data ([ref]$pos) $data.Length
        if ($block -ge $blocks.Count -or $length -lt 4 -or ($length -band 1) -or $length -gt $data.Length-$start) {
            throw "Invalid reflection record extent for $name."
        }
        $end = $start + [int]$length
        $mask = Read-MetadataUnsigned $data ([ref]$pos) $end
        if ($indexed) {
            if ($mask -ge $masks.Count) { throw 'Bad reflection presence index.' }
            $mask = $masks[[int]$mask]
        }
        if ($mask -shr 28) { throw 'Unknown type reflection column.' }
        $columns = [uint64[]]::new(28)
        for ($i=0; $mask; $i++) {
            if ($mask -band 1) { $columns[$i] = Read-MetadataUnsigned $data ([ref]$pos) $end }
            $mask = $mask -shr 1
        }
        if ($end-$pos -gt 1 -or ($pos -lt $end -and $data[$pos])) { throw 'Invalid reflection padding.' }
        # Dn2CppTypeReflection.ctors and .ctorCount are a one-based pointer and a signed count.
        $pointers = $slots[$blocks[[int]$block].Groups[1].Value]
        if (!$columns[4] -or $columns[4] -gt $pointers.Count -or ($columns[5] -band 1) -or
            !$columns[5] -or $columns[5] -gt 2*$members.Count -or !$owners.Add($name)) {
            throw "Invalid constructor pointer or count for $name."
        }
        $pointer = $pointers[[int]$columns[4]-1]
        if ($pointer -cnotmatch '^(md_record_\w+) \+ (\d+) \+ 1$') { throw "Invalid constructor handle $pointer." }
        $symbol = $Matches[1]
        $offset = [int]$Matches[2]
        if (!$ranges[$symbol].ctor -or !$references.Contains("$symbol+$offset")) {
            throw "Missing constructor extent for $name."
        }
        if ($offset) { $interior++ }
        for ($i=0; $i -lt ($columns[5] -shr 1); $i++) {
            $key = "$symbol+$offset"
            if ($members[$key] -cne "&$name") { throw "Wrong closed constructor record at $key." }
            $offset = $nextRow[$key]
        }
        if ($members["$symbol+$offset"] -ceq "&$name") { throw "Short constructor count for $name." }
    }
    if ($owners.Count -ne 6 -or !$interior) { throw 'Expected six closed builders with shared constructor storage.' }
    return $interior
}
$interior = 0
if ($RequireMethodRuns) {
    $templates = [Collections.Generic.HashSet[int]]::new()
    $creators = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($run in $runs) {
        $name = $members["$($run.symbol)+$($run.offset)"]
        if ($name -cnotmatch '^&ti_MethodRuns_Creator_T\d\d$') { continue }
        if ($run.count -ne 32 -or !$creators.Add($name)) { throw "Bad method group for $name." }
        $null = $templates.Add($run.first)
    }
    if ($creators.Count -lt 2 -or $templates.Count -ge $creators.Count) {
        throw 'Expected distinct closed method tables backed by a shared vector.'
    }
} else {
    $interior = Test-ConstructorRecords
}
[ordered]@{ tables=$tables.Count; entries=$total; rows=$rowCount; descriptions=$descriptions.Count; interfaceRows=$interfaceCount
    owners=$owners.Count; blocks=$blocks.Count; pools=$pools.Count; extents=$extents.Count
    methodRuns=$runs.Count; memberRows=$members.Count; interiorConstructors=$interior; presenceMasks=$masks.Count; registryOffsets=$typed }
