#requires -Version 7.2
# Inspect the small GenericOwners fixture. The native run checks the method
# identities and values. These assertions also catch an unintentional return
# to repeated per-slot pointers or a range that reads past the backing array.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Generated)
$ErrorActionPreference = 'Stop'
$files = Get-ChildItem -LiteralPath $Generated -File -Filter 'generated*.cpp'
$code = ($files | ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join "`n"
if (Select-String -LiteralPath "$Generated/generated.h" -Pattern 'constexpr auto parmpool_\d+ = .*::from_static\(' -Quiet) {
    throw 'Packed parameters should only publish their raw array declarations.'
}

# nameRef stores a signed byte offset. MSVC would otherwise narrow ptrdiff_t
# for every pooled name when building an x64 application.
$registry = [regex]::Match($code, '(?m)^const Dn2CppTypeRegEntry dn2cpp_type_registry\[\] = (.*);')
$offsets = [regex]::Matches($registry.Groups[1].Value, 'md_name_\d+ - md_name_pool').Count
$typed = [regex]::Matches($registry.Groups[1].Value, 'static_cast<int32_t>\(md_name_\d+ - md_name_pool\)').Count
if (!$registry.Success -or !$offsets -or $typed -ne $offsets) { throw 'Unbounded registry name offsets.' }

function Read-VirtualArray([string]$Name) {
    $match = [regex]::Matches($code, "(?s)\bdn2cpp_virtual_method_$Name\[\] = \{\r?\n(.*?)\r?\n\};")
    if ($match.Count -ne 1) { throw "Expected one virtual method $Name array." }
    return $match[0].Groups[1].Value
}

$owners = @( (Read-VirtualArray 'owners') -split '\r?\n' )
$descriptions = @( (Read-VirtualArray 'descriptions') -split '\r?\n' )
$rows = [regex]::Matches((Read-VirtualArray 'rows'), '\{(\d+),(\d+)\},')
foreach ($row in $rows) {
    if ([int]$row.Groups[1].Value -ge $owners.Count -or [int]$row.Groups[2].Value -ge $descriptions.Count) {
        throw "Invalid virtual method indices $($row.Value)."
    }
}
$pattern = 'extern const Dn2CppVirtualMethodRange (\w+) = \{ (\w+), (\d+), (\d+) \};'
$definitions = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$tables = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$total = 0
foreach ($range in [regex]::Matches($code, $pattern)) {
    $first = [int]$range.Groups[3].Value
    $count = [int]$range.Groups[4].Value
    if ($count -lt 1 -or $first + $count -gt $rows.Count -or
        !$definitions.Add($range.Groups[1].Value) -or !$tables.Add($range.Groups[2].Value)) {
        throw "Invalid virtual method range $($range.Value)."
    }
    $total += $count
}
foreach ($symbol in [regex]::Matches((Read-VirtualArray 'ranges'), '&(\w+),')) {
    if (!$definitions.Remove($symbol.Groups[1].Value)) { throw 'Invalid diagnostic range reference.' }
}
if ($definitions.Count -or $rows.Count -eq 0 -or $rows.Count -ge $total) {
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
if ($fields.Count -notin 3,5 -or $fields[1] -cne 'md_extent_groups' -or $fields[2] -cne 'md_extents') {
    throw 'Invalid image extent directory.'
}
$indexed = $fields.Count -eq 5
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
$header = [IO.File]::ReadAllText("$Generated/generated.h")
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
$members = @{}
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
        # Dn2CppMethodInfo has 36 columns. Column 1 is the declaring type.
        if (($mask -shr 36) -or !($mask -band 2)) { throw 'Invalid method presence mask.' }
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
        $pos = $end
    }
}
if ($seen.Count -ne $ranges.Count) { throw 'Missing member backing array.' }

$references = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($address in [regex]::Matches($code, '\b(md_record_\w+) \+ (\d+) \+ 1\b')) {
    $symbol = $address.Groups[1].Value
    if (!$ranges.ContainsKey($symbol)) { continue }
    $key = "$symbol+" + $address.Groups[2].Value
    if (!$members.ContainsKey($key)) { throw "Handle outside a row boundary at $key." }
    $null = $references.Add($key)
}
# A genuine shared constructor table must resolve through its own block to the
# exact closed declaring type. Landing on another valid row is still incorrect.
$interior = 0
$pattern = 'ctortab_(Scope_Builder_\w+) = Dn2CppMetadataTable<Dn2CppMethodInfo>::from_static\((md_record_\w+)(?: \+ (\d+))?\)'
foreach ($alias in [regex]::Matches($code, $pattern)) {
    $symbol = $alias.Groups[2].Value
    $offset = [int]$alias.Groups[3].Value
    $key = "$symbol+$offset"
    if (!$ranges[$symbol].ctor -or !$references.Contains($key) -or $members[$key] -cne "&ti_$($alias.Groups[1].Value)") {
        throw "Wrong closed constructor record at $key."
    }
    if ($offset) { $interior++ }
}
if (!$interior) { throw 'Expected an interior constructor handle for a closed builder.' }
[ordered]@{ tables=$tables.Count; entries=$total; rows=$rows.Count; descriptions=$descriptions.Count
    owners=$owners.Count; blocks=$blocks.Count; pools=$pools.Count; extents=$extents.Count
    memberRows=$members.Count; interiorConstructors=$interior; presenceMasks=$masks.Count; registryOffsets=$typed }
