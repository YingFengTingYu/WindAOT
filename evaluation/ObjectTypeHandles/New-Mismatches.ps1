# Exercise same-arity MemberRefs with a narrower parameter or a different struct return.
# These copies are only inputs to the static checker.
param([Parameter(Mandatory)][string]$Original, [Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$bytes = [IO.File]::ReadAllBytes($Original)
$pe = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes))
try {
    $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    if ($md.GetString($md.GetAssemblyDefinition().Name) -cne 'ObjectTypeHandles') { throw 'Unexpected fixture.' }
    $refs = @($md.MemberReferences | ForEach-Object { $md.GetMemberReference($_) } |
        Where-Object { $md.GetString($_.Name) -ceq 'GetTypeHandle' })
    if ($refs.Count -ne 1) { throw 'Expected one GetTypeHandle reference.' }
    $signature = $refs[0].Signature
    $start = $pe.PEHeaders.MetadataStartOffset +
        [Reflection.Metadata.Ecma335.MetadataReaderExtensions]::GetHeapMetadataOffset($md,[Reflection.Metadata.Ecma335.HeapIndex]::Blob) +
        [Reflection.Metadata.Ecma335.MetadataTokens]::GetHeapOffset($signature)
    $blob = $md.GetBlobReader($signature)
    if ($bytes[$start] -ne $blob.Length -or $blob.ReadByte() -ne 0 -or $blob.ReadByte() -ne 1 -or
        $blob.ReadByte() -ne 0x11 -or $blob.ReadTypeHandle().Kind -ne 'TypeReference' -or
        $blob.ReadByte() -ne 0x1c -or $blob.RemainingBytes) { throw 'Unexpected GetTypeHandle signature.' }
    $replacement = [Reflection.Metadata.BlobBuilder]::new()
    foreach ($h in $md.TypeReferences) {
        $type = $md.GetTypeReference($h)
        if ($md.GetString($type.Name) -ceq 'Int64' -and $md.GetString($type.Namespace) -ceq 'System') {
            $replacement.WriteCompressedInteger(([Reflection.Metadata.Ecma335.MetadataTokens]::GetRowNumber($h) -shl 2) -bor 1)
        }
    }
    if ($replacement.Count -ne $blob.Length - 4) { throw 'Expected a same-width replacement type token.' }
    $wrongParameter = $bytes.Clone()
    $wrongParameter[$start + $blob.Length] = 0x0e
    $replacement.ToArray().CopyTo($bytes, $start + 4)
} finally { $pe.Dispose() }
$null = New-Item -ItemType Directory -Path $Destination
[IO.File]::WriteAllBytes("$Destination/Parameter.dll", $wrongParameter)
[IO.File]::WriteAllBytes("$Destination/Return.dll", $bytes)
