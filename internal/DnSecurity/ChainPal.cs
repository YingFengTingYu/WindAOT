using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WindAOT.Security;

// The compiler binds the verified framework's internal Build overload to this
// adapter. Fields and constructors are the .NET 11 contract checked on import.
// Keep the stock ChainPolicy, ChainElements, ChainStatus, Reset and Dispose.
public static unsafe class ChainPal
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_syncRoot")]
    private static extern ref object SyncRoot(X509Chain chain);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_chainElements")]
    private static extern ref X509ChainElementCollection? Elements(X509Chain chain);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_lazyChainStatus")]
    private static extern ref X509ChainStatus[]? Status(X509Chain chain);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_useMachineContext")]
    private static extern ref bool MachineContext(X509Chain chain);
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern X509ChainElement Element(X509Certificate2 certificate, X509ChainStatus[] entries, string information);
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern X509ChainElementCollection Collection(X509ChainElement[] elements);

    internal static void Validate(X509ChainPolicy? p, bool tls, bool allowApplicationPolicy = false)
    {
        if (p is null || p.TrustMode != X509ChainTrustMode.CustomRootTrust)
            throw new PlatformNotSupportedException("Mbed TLS requires explicit CustomRootTrust. Choose the system provider for OS trust.");
        if (p.RevocationMode != X509RevocationMode.NoCheck)
            throw new PlatformNotSupportedException("Mbed TLS cannot fulfill the requested revocation check.");
        if (!p.DisableCertificateDownloads)
            throw new PlatformNotSupportedException("Mbed TLS requires DisableCertificateDownloads.");
        if (p.VerificationFlags != X509VerificationFlags.NoFlag || p.CertificatePolicy.Count != 0 ||
            (!allowApplicationPolicy && p.ApplicationPolicy.Count != 0))
            throw new PlatformNotSupportedException("Unsupported certificate policy or verification flags.");
        if (tls && (p.ExtraStore.Count != 0 || !p.VerificationTimeIgnored))
            throw new PlatformNotSupportedException("Mbed TLS handshakes require current time and the issuer chain from the peer.");
        if (tls && p.CustomTrustStore.Count == 0)
            throw new PlatformNotSupportedException("The TLS client needs an explicit trust anchor.");
    }

    public static bool Build(X509Chain chain, X509Certificate2 certificate, bool throwOnException) =>
        BuildCore(chain, certificate, throwOnException, null);

    public static bool BuildWindowsApp(X509Chain chain, X509Certificate2 certificate, bool throwOnException) =>
        BuildCore(chain, certificate, throwOnException, CheckApplicationPolicy);

    private static bool BuildCore(X509Chain chain, X509Certificate2 certificate, bool throwOnException,
        Func<OidCollection, X509ChainElement[], X509ChainStatusFlags>? checkPolicy)
    {
        lock (SyncRoot(chain))
        {
            // Portable certificates have no Windows CERT_CONTEXT. The
            // framework's raw data property validates PAL lifetime on all
            // targets and also supplies the DER that the chain actually uses.
            try
            {
                if (certificate == null || certificate.RawDataMemory.IsEmpty)
                    throw new ArgumentException("Missing or invalid leaf certificate.", nameof(certificate));
            }
            catch (CryptographicException error)
            {
                throw new ArgumentException("Missing or invalid leaf certificate.", nameof(certificate), error);
            }
            if (MachineContext(chain))
                throw new PlatformNotSupportedException("Mbed TLS does not provide the OS machine store.");
            chain.Reset();
            X509ChainPolicy policy = chain.ChainPolicy.Clone();
            Validate(policy, false, checkPolicy != null);
            long instant = (policy.VerificationTimeIgnored ? DateTimeOffset.UtcNow :
                new DateTimeOffset(policy.VerificationTime)).ToUnixTimeSeconds();
            nint context = Native.wa_chain_create();
            if (context == 0) throw new CryptographicException("Could not allocate a certificate-chain context.");
            try
            {
                Add(context, 0, certificate);
                foreach (X509Certificate2 extra in policy.ExtraStore) Add(context, 1, extra);
                foreach (X509Certificate2 root in policy.CustomTrustStore) Add(context, 2, root);
                int rc = Native.wa_chain_verify(context, instant);
                if (rc != Native.Rejected) RequireSuccess(rc);
                int count = Native.wa_chain_count(context);
                if (count is < 1 or > 16) throw new CryptographicException("Invalid certificate path size.");
                X509ChainElement[] items = new X509ChainElement[count];
                X509ChainStatusFlags flags = 0;
                int made = 0;
                try
                {
                    for (; made < count; ++made)
                    {
                        int size = Native.wa_chain_der(context, made, null, 0);
                        if (size is < 1 or > 1048576) throw new CryptographicException("Invalid certificate size.");
                        byte[] bytes = new byte[size];
                        fixed (byte* ptr = bytes)
                            if (Native.wa_chain_der(context, made, ptr, size) != size)
                                throw new CryptographicException("Invalid certificate result.");
                        var status = (X509ChainStatusFlags)Native.wa_chain_status(context, made);
                        flags |= status;
                        X509ChainStatus[] errors = Describe(status);
                        var copy = X509CertificateLoader.LoadCertificate(bytes);
                        try { items[made] = Element(copy, errors, string.Empty); }
                        catch { copy.Dispose(); throw; }
                    }
                    if ((flags == 0) != (rc == 0)) throw new CryptographicException("Inconsistent chain status.");
                    if (policy.ApplicationPolicy.Count != 0)
                        flags |= checkPolicy!(policy.ApplicationPolicy, items);
                    var collection = Collection(items);
                    var results = Describe(flags);
                    Elements(chain) = collection;
                    Status(chain) = results;
                    return flags == X509ChainStatusFlags.NoError;
                }
                catch
                {
                    for (int i = 0; i < made; i++) items[i].Certificate.Dispose();
                    throw;
                }
            }
            catch (CryptographicException) when (!throwOnException)
            {
                return false;
            }
            finally { Native.wa_chain_destroy(context); }
        }
    }

    // Windows CERT_USAGE_MATCH defaults to AND. A restriction on an issuer
    // also restricts each subordinate certificate on the selected path.
    // Never remove a native failure or treat ExtraStore as a trust source.
    private static X509ChainStatusFlags CheckApplicationPolicy(OidCollection requested, X509ChainElement[] path)
    {
        const X509ChainStatusFlags mismatch = X509ChainStatusFlags.NotValidForUsage;
        var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        foreach (Oid oid in requested)
        {
            try { writer.WriteObjectIdentifier(oid.Value!); }
            catch (ArgumentException e) { throw new CryptographicException("Invalid application policy OID.", e); }
            writer.Reset();
        }
        bool allowed = true;
        for (int i = path.Length - 1; i >= 0; i--)
        {
            var entry = path[i];
            var extension = entry.Certificate.Extensions["2.5.29.37"];
            if (extension != null)
            {
                var eku = extension as X509EnhancedKeyUsageExtension ??
                    new X509EnhancedKeyUsageExtension(extension, extension.Critical);
                var usages = eku.EnhancedKeyUsages;
                if (usages.Count == 0) throw new CryptographicException("Empty enhanced key usage.");
                foreach (Oid wanted in requested)
                {
                    bool found = false;
                    foreach (Oid usage in usages)
                    {
                        if (usage.Value == "2.5.29.37.0" || usage.Value == wanted.Value) { found = true; break; }
                    }
                    if (!found) { allowed = false; break; }
                }
            }
            if (allowed) continue;
            var status = mismatch;
            foreach (var error in entry.ChainElementStatus) status |= error.Status;
            path[i] = Element(entry.Certificate, Describe(status), entry.Information);
        }
        return allowed ? X509ChainStatusFlags.NoError : mismatch;
    }

    private static void Add(nint context, int role, X509Certificate2 certificate)
    {
        ReadOnlySpan<byte> raw = certificate.RawDataMemory.Span;
        fixed (byte* data = raw) RequireSuccess(Native.wa_chain_add(context, role, data, raw.Length));
    }

    private static void RequireSuccess(int rc)
    {
        if (rc == Native.Unsupported)
            throw new PlatformNotSupportedException("Unsupported X.509 extension, trust anchor or verification instant.");
        if (rc != 0) throw new CryptographicException($"Certificate-chain PAL failed ({rc}).");
    }

    private static X509ChainStatus[] Describe(X509ChainStatusFlags flags)
    {
        if (flags == 0) return Array.Empty<X509ChainStatus>();
        var errors = new List<X509ChainStatus>();
        void Record(X509ChainStatusFlags flag, string reason)
        {
            if ((flags & flag) == 0) return;
            flags &= ~flag;
            errors.Add(new X509ChainStatus { Status = flag, StatusInformation = reason });
        }
        Record(X509ChainStatusFlags.NotTimeValid, "The certificate is outside its validity period.");
        Record(X509ChainStatusFlags.NotSignatureValid, "The certificate signature is invalid.");
        Record(X509ChainStatusFlags.NotValidForUsage, "Certificate key usage is invalid.");
        Record(X509ChainStatusFlags.UntrustedRoot, "The root is not an explicit trust anchor.");
        Record(X509ChainStatusFlags.InvalidBasicConstraints, "The issuer is not a certificate authority.");
        Record(X509ChainStatusFlags.PartialChain, "The certificate path is incomplete.");
        Record(X509ChainStatusFlags.HasWeakSignature, "The certificate algorithm or key is disallowed.");
        if (flags != 0) throw new CryptographicException("Unknown certificate status flag.");
        return errors.ToArray();
    }
}

internal static unsafe partial class Native
{
    private const string Pal = "dn2cpp_security";
    internal const int NeedInput = 1, PeerClosed = 2, Rejected = 3, Unsupported = -2;
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern nint wa_chain_create();
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern void wa_chain_destroy(nint c);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_chain_add(nint c, int kind, byte* der, int length);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_chain_verify(nint c, long unixSeconds);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_chain_count(nint c);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_chain_status(nint c, int index);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_chain_der(nint c, int index, byte* output, int capacity);
}
