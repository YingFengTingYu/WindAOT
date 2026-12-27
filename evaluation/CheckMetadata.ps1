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
[ordered]@{ tables=$tables.Count; entries=$total; rows=$rows.Count; descriptions=$descriptions.Count
    owners=$owners.Count; blocks=$blocks.Count; pools=$pools.Count }
