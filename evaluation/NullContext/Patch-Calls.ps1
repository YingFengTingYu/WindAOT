# Apply only to a separate copy. Keep the MemberRef, branch targets and EH layout.
param([Parameter(Mandatory)][string]$Original, [Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$bytes = [IO.File]::ReadAllBytes($Original)
$pe = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes))
try {
    $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    if ($md.GetString($md.GetAssemblyDefinition().Name) -cne 'NullContext') { throw 'Not the probe assembly.' }
    $expected = 'Primitive','Equal','ThreadCell','Empty','Relay','ReadFirst','ReadInHandler'
    $count = 0
    foreach ($handle in $md.MethodDefinitions) {
        $method = $md.GetMethodDefinition($handle)
        if ($md.GetString($method.Name) -cnotin 'Text','Other' -or
            $md.GetString($md.GetTypeDefinition($method.GetDeclaringType()).Name) -cne 'Program') { continue }
        $rva = $method.RelativeVirtualAddress
        $section = $pe.PEHeaders.SectionHeaders[$pe.PEHeaders.GetContainingSectionIndex($rva)]
        $offset = $rva - $section.VirtualAddress + $section.PointerToRawData
        $offset += if (($bytes[$offset] -band 3) -eq 2) { 1 } else { 4 * ($bytes[$offset+1] -shr 4) }
        $il = [Reflection.Metadata.PEReaderExtensions]::GetMethodBody($pe, $rva).GetILBytes()
        $found = 0
        for ($i=2; $i+4 -lt $il.Length; $i++) {
            # ldarg.0, ldarg.2, callvirt instance ... (bool)
            if ($il[$i-2] -ne 2 -or $il[$i-1] -ne 4 -or $il[$i] -ne 0x6f -or $il[$i+4] -ne 0x0a) { continue }
            $rid = [BitConverter]::ToInt32($il, $i+1) -band 0xffffff
            $member = $md.GetMemberReference([Reflection.Metadata.Ecma335.MetadataTokens]::MemberReferenceHandle($rid))
            if ($member.Parent.Kind -ne 'TypeSpecification' -or $found -ge $expected.Count -or
                $md.GetString($member.Name) -cne $expected[$found] -or $bytes[$offset+$i] -ne 0x6f) {
                throw 'Unexpected nonvirtual probe target.'
            }
            $bytes[$offset+$i] = 0x28
            $found++
            $count++
        }
        if ($found -ne $expected.Count) { throw 'Missing a probe target.' }
    }
    if ($count -ne 14) { throw 'Missing a closed receiver.' }
} finally { $pe.Dispose() }
if ([IO.Path]::GetFullPath($Original) -eq [IO.Path]::GetFullPath($Destination)) { throw 'Expected a new output path.' }
$stream = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
