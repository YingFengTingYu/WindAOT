# A single local AppX development identity. Never export a private key.
[CmdletBinding()]
param(
    [switch] $Create,
    [switch] $Trust,
    [string] $Appx,
    [string] $SignedAppx
)
$ErrorActionPreference = 'Stop'
if ([bool]$Appx -ne [bool]$SignedAppx) { throw 'Provide both -Appx and -SignedAppx.' }
$publisher = 'CN=WindAOT Development'
$label = 'WindAOT local AppX tests'
$eku = '1.3.6.1.5.5.7.3.3'
$signers = @(Get-ChildItem Cert:\CurrentUser\My | Where-Object {
    $_.Subject -ceq $publisher -and $_.FriendlyName -ceq $label
})
if (!$signers.Count -and $Create) {
    $options = @{
        Subject = $publisher
        FriendlyName = $label
        Type = 'Custom'
        CertStoreLocation = 'Cert:\CurrentUser\My'
        KeyUsage = 'DigitalSignature'
        TextExtension = @("2.5.29.37={text}$eku", '2.5.29.19={text}')
        KeyExportPolicy = 'NonExportable'
        Provider = 'Microsoft Software Key Storage Provider'
        KeyAlgorithm = 'RSA'
        KeyLength = 3072
        HashAlgorithm = 'SHA256'
        NotAfter = (Get-Date).AddYears(5)
    }
    $signers = @(New-SelfSignedCertificate @options)
}
if ($signers.Count -ne 1) { throw 'Expected one WindAOT test signer. Use -Create for initial setup.' }
$cert = $signers[0]
$basic = $cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.19' }
$keyUsage = $cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.15' }
$purposes = @(($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' }).EnhancedKeyUsages)
if (!$cert.HasPrivateKey -or !$basic -or $basic.CertificateAuthority -or $cert.Issuer -cne $publisher -or
    $cert.NotBefore -gt (Get-Date) -or $cert.NotAfter -le (Get-Date) -or
    $keyUsage.KeyUsages -ne 'DigitalSignature' -or $purposes.Count -ne 1 -or $purposes[0].Value -ne $eku) {
    throw 'Unexpected certificate profile or expired local signer.'
}
$key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
try {
    if ($key -isnot [System.Security.Cryptography.RSACng] -or $key.Key.ExportPolicy -ne 'None' -or
        $key.KeySize -lt 2048) { throw 'Expected a non-exportable RSA signing key.' }
} finally { if ($key) { $key.Dispose() } }
$id = $cert.Thumbprint
$hash = [Security.Cryptography.SHA256]::Create()
try { $sha256 = [BitConverter]::ToString($hash.ComputeHash($cert.RawData)).Replace('-', '') }
finally { $hash.Dispose() }
$machine = "Cert:\LocalMachine\TrustedPeople\$id"
$public = Join-Path $env:LOCALAPPDATA "WindAOT\WindowsApps\$id.cer"
if ($Create -or $Trust) {
    [void][IO.Directory]::CreateDirectory((Split-Path $public -Parent))
    if (!(Test-Path -LiteralPath $public)) {
        $file = [IO.File]::Open($public, 'CreateNew', 'Write', 'None')
        try { $file.Write($cert.RawData, 0, $cert.RawData.Length) }
        finally { $file.Dispose() }
    }
    if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($public)) -cne [Convert]::ToBase64String($cert.RawData)) {
        throw 'Unexpected contents in the public certificate file.'
    }
}
if ($Appx) {
    $source = (Resolve-Path -LiteralPath $Appx).ProviderPath
    $copy = [IO.Path]::GetFullPath($SignedAppx)
    if ([IO.Path]::GetExtension($copy) -ne '.appx' -or (Test-Path -LiteralPath $copy)) {
        throw 'Provide a new .appx path for the signed copy.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $package = [IO.Compression.ZipFile]::OpenRead($source)
    try {
        if ($package.GetEntry('AppxSignature.p7x')) { throw 'Input is already signed.' }
        $reader = [IO.StreamReader]::new($package.GetEntry('AppxManifest.xml').Open())
        try { $manifest = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($manifest.Package.Identity.Publisher -cne $publisher) { throw 'Unexpected package publisher.' }
    } finally { $package.Dispose() }
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\signtool.exe" |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
    if (!$tool) { throw 'Install the Windows SDK signing tools.' }
    [IO.File]::Copy($source, $copy, $false)
    & $tool.FullName sign /fd SHA256 /s My /sha1 $id $copy | Out-Host
    if ($LASTEXITCODE) { throw 'AppX signing failed.' }
}
if ($Trust -and !(Test-Path -LiteralPath $machine)) {
    # Only the Windows certificate utility needs elevation. Keep the public
    # file open read-only during the import and pin the bytes to our signer.
    $file = [IO.File]::Open($public, 'Open', 'Read', 'Read')
    try {
        if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($public)) -cne [Convert]::ToBase64String($cert.RawData)) {
            throw 'The public certificate changed.'
        }
        $proc = Start-Process -FilePath "$env:SystemRoot\System32\certutil.exe" -Verb RunAs -WindowStyle Hidden `
            -ArgumentList @('-addstore', 'TrustedPeople', ('"' + $public + '"')) -PassThru -Wait
        if ($proc.ExitCode -or !(Test-Path -LiteralPath $machine)) { throw 'The machine did not trust the AppX signer.' }
    } finally { $file.Dispose() }
}
[pscustomobject]@{
    Publisher = $publisher
    Thumbprint = $id
    Sha256 = $sha256
    NotAfter = $cert.NotAfter
    PublicCertificate = $public
    Trusted = Test-Path -LiteralPath $machine
}
