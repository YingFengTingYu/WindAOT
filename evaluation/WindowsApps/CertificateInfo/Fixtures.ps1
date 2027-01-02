# Only public certificates leave this host process. No key or trust store is required.
using namespace System.Security.Cryptography
using namespace System.Security.Cryptography.X509Certificates
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$key = [RSA]::Create(2048)
try {
    $request = [CertificateRequest]::new('CN=common.example.test', $key, [HashAlgorithmName]::SHA256,
        [RSASignaturePadding]::Pkcs1)
    $request.CertificateExtensions.Add([X509BasicConstraintsExtension]::new($false, $false, 0, $true))
    $request.CertificateExtensions.Add([X509KeyUsageExtension]::new([X509KeyUsageFlags]::DigitalSignature, $true))
    $request.CertificateExtensions.Add([X509SubjectKeyIdentifierExtension]::new($request.PublicKey, $false))
    $usage = [OidCollection]::new()
    [void]$usage.Add([Oid]::new('1.3.6.1.5.5.7.3.1'))
    $request.CertificateExtensions.Add([X509EnhancedKeyUsageExtension]::new($usage, $false))
    $san = [SubjectAlternativeNameBuilder]::new()
    $san.AddDnsName('primary.example.test')
    $san.AddDnsName('alias.example.test')
    $san.AddEmailAddress('contact@example.test')
    $san.AddUserPrincipalName('user@example.test')
    $san.AddUri([Uri]'https://test.example.test/path')
    $request.CertificateExtensions.Add($san.Build())
    $certificate = $request.CreateSelfSigned([DateTimeOffset]'2012-01-01T00:00:00Z', [DateTimeOffset]::UtcNow.AddDays(2))
    $public = [X509CertificateLoader]::LoadCertificate($certificate.RawData)
    if ($public.HasPrivateKey) { throw 'Unexpected private key' }
    [IO.File]::WriteAllBytes((Join-Path $folder 'names.der'), $public.RawData)
    [IO.File]::WriteAllBytes((Join-Path $folder 'public.pfx'), $public.Export([X509ContentType]::Pfx))
} finally {
    if ($public) { $public.Dispose() }
    if ($certificate) { $certificate.Dispose() }
    $key.Dispose()
}
