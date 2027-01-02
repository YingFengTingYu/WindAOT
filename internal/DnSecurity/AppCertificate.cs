using System.Formats.Asn1;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace WindAOT.Security;

// Only the verified 8.x Windows implementation uses this object. The Mbed TLS
// parser admits a single DER certificate. System.Formats.Asn1 exposes its
// fields to the framework without pretending to own a native CERT_CONTEXT.
public sealed class AppCertificate : IDisposable
{
    private readonly byte[] _raw, _serial, _issuer, _subject, _spki, _keyValue;
    private readonly byte[]? _parameters, _issuerAlt, _subjectAlt;
    private readonly List<X509Extension> _extensions = new();
    private AsymmetricAlgorithm? _private;

    public int Version { get; }
    public string KeyAlgorithm { get; }
    public string SignatureAlgorithm { get; }
    public DateTime NotBefore { get; }
    public DateTime NotAfter { get; }
    public bool HasPrivateKey => _private != null;
    public byte[] RawData => (byte[])_raw.Clone();
    public byte[] SerialNumber => (byte[])_serial.Clone();
    public byte[] Thumbprint => SHA1.HashData(_raw);
    public byte[]? KeyAlgorithmParameters => (byte[]?)_parameters?.Clone();
    public byte[] PublicKeyValue => (byte[])_keyValue.Clone();
    public X500DistinguishedName IssuerName => new(_issuer);
    public X500DistinguishedName SubjectName => new(_subject);
    public string Issuer => DecodeName(_issuer, X500DistinguishedNameFlags.Reversed);
    public string Subject => DecodeName(_subject, X500DistinguishedNameFlags.Reversed);
    public string LegacyIssuer => DecodeName(_issuer, X500DistinguishedNameFlags.None);
    public string LegacySubject => DecodeName(_subject, X500DistinguishedNameFlags.None);
    public IEnumerable<X509Extension> Extensions => _extensions;

    public static Exception Unsupported(string operation) =>
        new PlatformNotSupportedException("The portable Windows 8.x certificate provider does not support " + operation + ".");

    // The implementation pack already contains .NET's two standard OID
    // dictionaries and compatibility aliases. There is no Crypt32 registry in
    // this application partition. Do not claim group membership from a name.
    public static string? LookupOid(Dictionary<string, string> names, string value, OidGroup group, bool fallback)
    {
        if (group != OidGroup.All && !fallback) throw Unsupported("OS-specific OID groups");
        return names.TryGetValue(value, out string? result) ? result : null;
    }

    private AppCertificate(byte[] raw)
    {
        _raw = raw;
        var document = new AsnReader(raw, AsnEncodingRules.DER);
        var certificate = document.ReadSequence();
        document.ThrowIfNotEmpty();
        var tbs = certificate.ReadSequence();
        Asn1Tag version = new(TagClass.ContextSpecific, 0, true);
        Version = 1;
        if (tbs.PeekTag().HasSameClassAndValue(version))
        {
            var value = tbs.ReadSequence(version);
            if (!value.TryReadInt32(out int number) || number is < 0 or > 2)
                throw new CryptographicException("Invalid certificate version.");
            value.ThrowIfNotEmpty();
            Version = number + 1;
        }
        _serial = tbs.ReadIntegerBytes().ToArray();
        tbs.ReadEncodedValue(); // TBS signature algorithm is checked by the native parser.
        _issuer = tbs.ReadEncodedValue().ToArray();
        var validity = tbs.ReadSequence();
        NotBefore = ReadTime(validity);
        NotAfter = ReadTime(validity);
        validity.ThrowIfNotEmpty();
        _subject = tbs.ReadEncodedValue().ToArray();
        _spki = tbs.PeekEncodedValue().ToArray();
        var spki = tbs.ReadSequence();
        var algorithm = spki.ReadSequence();
        KeyAlgorithm = algorithm.ReadObjectIdentifier();
        _parameters = algorithm.HasData ? algorithm.ReadEncodedValue().ToArray() : null;
        algorithm.ThrowIfNotEmpty();
        _keyValue = spki.ReadBitString(out int unused);
        if (unused != 0) throw Unsupported("a non-octet-aligned public key");
        spki.ThrowIfNotEmpty();
        // issuerUniqueID and subjectUniqueID are not part of ICertificatePal.
        for (int i = 1; i <= 2; ++i)
            if (tbs.HasData && tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, i)))
                tbs.ReadEncodedValue();
        if (tbs.HasData)
        {
            var container = tbs.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 3, true));
            var extensions = container.ReadSequence();
            container.ThrowIfNotEmpty();
            while (extensions.HasData)
            {
                var item = extensions.ReadSequence();
                string id = item.ReadObjectIdentifier();
                bool critical = item.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && item.ReadBoolean();
                byte[] value = item.ReadOctetString();
                if (id == "2.5.29.17") _subjectAlt = value;
                if (id == "2.5.29.18") _issuerAlt = value;
                _extensions.Add(new X509Extension(new Oid(id, null), value, critical));
                item.ThrowIfNotEmpty();
            }
        }
        tbs.ThrowIfNotEmpty();
        SignatureAlgorithm = certificate.ReadSequence().ReadObjectIdentifier();
        certificate.ReadBitString(out _);
        certificate.ThrowIfNotEmpty();
    }

    private static DateTime ReadTime(AsnReader data) =>
        (data.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime)
            ? data.ReadUtcTime(2049) : data.ReadGeneralizedTime()).LocalDateTime;

    public static unsafe AppCertificate Load(ReadOnlySpan<byte> data)
    {
        if (data.Length is 0 or > 1572864) throw new CryptographicException("Invalid certificate length.");
        byte[] der;
        if (data[0] == 0x30) der = data.ToArray();
        else
        {
            ReadOnlySpan<char> pem = Encoding.ASCII.GetString(data).AsSpan().Trim();
            if (!PemEncoding.TryFind(pem, out var fields) || !pem[fields.Label].SequenceEqual("CERTIFICATE") ||
                pem[fields.Location].Length != pem.Length)
                throw new CryptographicException("Expected one DER or PEM certificate.");
            der = new byte[fields.DecodedDataLength];
            if (!Convert.TryFromBase64Chars(pem[fields.Base64Data], der, out int written) || written != der.Length)
                throw new CryptographicException("Invalid PEM certificate.");
        }
        fixed (byte* p = der)
        {
            int result = Native.wa_app_certificate_validate(p, der.Length);
            if (result == Native.Unsupported) throw Unsupported("this X.509 algorithm or extension");
            if (result != 0) throw new CryptographicException("Invalid X.509 certificate.");
        }
        try { return new AppCertificate(der); }
        catch (AsnContentException e) { throw new CryptographicException("Invalid certificate encoding.", e); }
    }

    public static AppCertificate LoadFile(string path) => Load(File.ReadAllBytes(path));

    // Detect only the formats that this provider actually parses. An ASN.1
    // SEQUENCE or a PEM label alone is not evidence of a certificate.
    public static X509ContentType GetCertContentType(ReadOnlySpan<byte> data)
    {
        using var certificate = Load(data);
        return X509ContentType.Cert;
    }
    public static X509ContentType GetCertContentType(string path) => GetCertContentType(File.ReadAllBytes(path));

    public static AppCertificate FromBlob(ReadOnlySpan<byte> data, X509KeyStorageFlags flags) =>
        flags == X509KeyStorageFlags.DefaultKeySet ? Load(data) : throw Unsupported("private key storage flags");
    public static AppCertificate FromFile(string path, X509KeyStorageFlags flags) =>
        flags == X509KeyStorageFlags.DefaultKeySet ? LoadFile(path) : throw Unsupported("private key storage flags");
    public byte[] Export(X509ContentType type) =>
        type == X509ContentType.Cert ? RawData : throw Unsupported("export as " + type);

    public AppCertificate Copy() => new(_raw) { _private = _private == null ? null : CloneKey(_private) };

    public AppCertificate CopyWithPrivateKey(RSA key) => Associate(key);
    public AppCertificate CopyWithPrivateKey(ECDsa key) => Associate(key);

    private AppCertificate Associate(AsymmetricAlgorithm key)
    {
        // The framework also compares public parameters before calling the PAL.
        if (HasPrivateKey) throw new InvalidOperationException("The certificate already has a private key.");
        if (!MatchesPublicKey(key))
            throw new ArgumentException("The private key does not match the certificate.", nameof(key));
        return new AppCertificate(_raw) { _private = CloneKey(key) };
    }

    private static bool IsRsa(string? oid, byte[]? parameters) =>
        oid == "1.2.840.113549.1.1.1" && parameters is null or [] or [5, 0];

    private bool MatchesPublicKey(AsymmetricAlgorithm key)
    {
        // The RSA encoder always adds DER NULL. Compare the PKCS#1 public key
        // within the BIT STRING so an absent parameter keeps its original form.
        if (key is RSA rsa)
            return IsRsa(KeyAlgorithm, _parameters) && rsa.ExportRSAPublicKey().AsSpan().SequenceEqual(_keyValue);
        return key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(_spki);
    }

    private static AsymmetricAlgorithm CloneKey(AsymmetricAlgorithm key)
    {
        byte[] bytes = key.ExportPkcs8PrivateKey();
        try
        {
            AsymmetricAlgorithm copy = key is RSA ? AppKeys.CreateRSA() : AppKeys.CreateECDsa();
            try
            {
                copy.ImportPkcs8PrivateKey(bytes, out int used);
                if (used != bytes.Length) throw new CryptographicException("Trailing key data.");
                return copy;
            }
            catch { copy.Dispose(); throw; }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public RSA? GetRSAPrivateKey() => _private is RSA rsa ? (RSA)CloneKey(rsa) : null;
    public ECDsa? GetECDsaPrivateKey() => _private is ECDsa ec ? (ECDsa)CloneKey(ec) : null;

    public ECDsa GetECDsaPublicKey()
    {
        var key = AppKeys.CreateECDsa();
        try
        {
            key.ImportSubjectPublicKeyInfo(_spki, out int used);
            if (used != _spki.Length) throw new CryptographicException("Invalid public key.");
            return key;
        }
        catch { key.Dispose(); throw; }
    }

    public static AsymmetricAlgorithm DecodePublicKey(Oid oid, byte[] data, byte[]? parameters)
    {
        if (!IsRsa(oid.Value, parameters)) throw Unsupported("the public key algorithm");
        var key = AppKeys.CreateRSA();
        try
        {
            key.ImportRSAPublicKey(data, out int used);
            if (used != data.Length) throw new CryptographicException("Invalid public key.");
            return key;
        }
        catch { key.Dispose(); throw; }
    }

    public void Dispose()
    {
        _private?.Dispose();
        _private = null;
    }

    // Match CertificatePal.MapNameType and CertGetNameStringW for display.
    // Neither chain validation nor TLS hostname validation uses this method.
    public string GetNameInfo(X509NameType nameType, bool forIssuer)
    {
        if (nameType is < X509NameType.SimpleName or > X509NameType.UrlName)
            throw new ArgumentException("Invalid certificate name type.", nameof(nameType));
        string? dns = null, email = null, url = null, upn = null;
        try
        {
            if ((forIssuer ? _issuerAlt : _subjectAlt) is byte[] alt)
            {
                var encoded = new AsnReader(alt, AsnEncodingRules.DER);
                var names = encoded.ReadSequence();
                encoded.ThrowIfNotEmpty();
                while (names.HasData)
                {
                    var tag = names.PeekTag();
                    if (tag.TagClass != TagClass.ContextSpecific) throw new CryptographicException("Invalid alternative name.");
                    if (tag.TagValue == 0 && nameType == X509NameType.UpnName)
                    {
                        var other = names.ReadSequence(tag);
                        if (other.ReadObjectIdentifier() != "1.3.6.1.4.1.311.20.2.3") continue;
                        var value = other.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                        other.ThrowIfNotEmpty();
                        if (!value.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.UTF8String)))
                            throw Unsupported("non-UTF8 UPNs");
                        string text = value.ReadCharacterString(UniversalTagNumber.UTF8String);
                        value.ThrowIfNotEmpty();
                        upn ??= text;
                    }
                    else if (tag.TagValue is 1 or 2 or 6)
                    {
                        string text = names.ReadCharacterString(UniversalTagNumber.IA5String, tag);
                        if (tag.TagValue == 1) email ??= text;
                        else if (tag.TagValue == 2) dns ??= text;
                        else url ??= text;
                    }
                    else names.ReadEncodedValue();
                }
            }
        }
        catch (AsnContentException ex) { throw new CryptographicException("Invalid alternative name.", ex); }
        if (nameType == X509NameType.UrlName) return url ?? "";
        if (nameType == X509NameType.UpnName) return upn ?? "";
        if (nameType == X509NameType.EmailName && email != null) return email;
        // The Windows implementation maps both DNS enum values to CERT_NAME_DNS_TYPE.
        if (nameType is X509NameType.DnsName or X509NameType.DnsFromAlternativeName && dns != null) return dns;
        string? cn = null, ou = null, org = null, address = null, first = null;
        foreach (var rdn in (forIssuer ? IssuerName : SubjectName).EnumerateRelativeDistinguishedNames(false))
        {
            if (rdn.HasMultipleElements) throw Unsupported("multi-valued X.500 names");
            string value = rdn.GetSingleElementValue() ?? throw Unsupported("binary X.500 attributes");
            first ??= value;
            switch (rdn.GetSingleElementType().Value)
            {
                case "2.5.4.3": cn ??= value; break;
                case "2.5.4.11": ou ??= value; break;
                case "2.5.4.10": org ??= value; break;
                case "1.2.840.113549.1.9.1": address ??= value; break;
            }
        }
        return nameType switch
        {
            X509NameType.SimpleName => cn ?? ou ?? org ?? address ?? email ?? first ?? "",
            X509NameType.EmailName => address ?? "",
            _ => cn ?? ""
        };
    }

    // Do not use Crypt32 for name formatting. Support single-valued RDNs
    // without treating an unknown attribute as a different, known one.
    public static string DecodeName(byte[] raw, X500DistinguishedNameFlags flags)
    {
        const X500DistinguishedNameFlags supported = X500DistinguishedNameFlags.Reversed |
            X500DistinguishedNameFlags.UseCommas | X500DistinguishedNameFlags.UseSemicolons |
            X500DistinguishedNameFlags.UseNewLines | X500DistinguishedNameFlags.DoNotUseQuotes;
        if ((flags & ~supported) != 0) throw Unsupported("these X.500 display flags");
        string separator = (flags & X500DistinguishedNameFlags.UseSemicolons) != 0 ? "; " :
            (flags & X500DistinguishedNameFlags.UseNewLines) != 0 ? Environment.NewLine : ", ";
        var output = new StringBuilder();
        var name = new X500DistinguishedName(raw);
        foreach (var rdn in name.EnumerateRelativeDistinguishedNames((flags & X500DistinguishedNameFlags.Reversed) != 0))
        {
            if (rdn.HasMultipleElements) throw Unsupported("multi-valued X.500 names");
            string id = rdn.GetSingleElementType().Value!;
            string label = id switch
            {
                "2.5.4.3" => "CN", "2.5.4.6" => "C", "2.5.4.7" => "L", "2.5.4.8" => "S",
                "2.5.4.10" => "O", "2.5.4.11" => "OU", "2.5.4.5" => "SERIALNUMBER",
                "1.2.840.113549.1.9.1" => "E", "0.9.2342.19200300.100.1.25" => "DC",
                _ => "OID." + id
            };
            string value = rdn.GetSingleElementValue() ?? throw Unsupported("binary X.500 attributes");
            if (output.Length != 0) output.Append(separator);
            output.Append(label).Append('=');
            if ((flags & X500DistinguishedNameFlags.DoNotUseQuotes) == 0 &&
                (value.Length == 0 || value.Trim().Length != value.Length || value.AsSpan().IndexOfAny(",+=\"\n<>#;\r") >= 0))
                output.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
            else output.Append(value);
        }
        return output.ToString();
    }
}

internal static unsafe partial class Native
{
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int wa_app_certificate_validate(byte* der, int size);
}
