using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace WindAOT.Security;

// A single instance belongs to a single framework SslStream. The framework
// still owns the inner stream, leave-open behavior, overloads and APM wrappers.
// Only the managed PAL owns the native session. It never hands out that handle.
public sealed partial class StreamPal
{
    private enum State { New, Handshake, Ready, Failed, Disposed }
    private enum Operation { Handshake, Read, Write, Shutdown }
    private readonly SslStream _owner;
    private readonly Stream _inner;
    private readonly object _gate = new();
    private readonly bool _unsupportedConstructor;
    private volatile State _state;
    private nint _native;
    private bool _reading, _writing, _shutdown, _peerClosed, _exposed;
    private bool _server;
    private string _host = "";
    private SslProtocols _protocol;
    private TlsCipherSuite _cipher;
    private bool _hasAlpn;
    private SslApplicationProtocol _alpn;
    private X509Certificate2? _peer, _identity;

    public StreamPal(SslStream owner, Stream inner, RemoteCertificateValidationCallback? validation,
        LocalCertificateSelectionCallback? selection, EncryptionPolicy policy)
    {
        _owner = owner;
        _inner = inner;
        _unsupportedConstructor = validation != null || selection != null || policy != EncryptionPolicy.RequireEncryption;
    }

    public bool IsAuthenticated => _state == State.Ready;
    public bool IsMutuallyAuthenticated => false;
    public bool IsServer => _server;
    public bool CanWrite => IsAuthenticated && !_shutdown && !_peerClosed && _inner.CanWrite;
    public string TargetHostName => _host;
    public bool CheckCertRevocationStatus => false; // Only explicit NoCheck can authenticate.
    public SslProtocols SslProtocol { get { RequireReady(); return _protocol; } }
    public SslProtocols GetSslProtocolInternal() => _protocol;
    public TlsCipherSuite NegotiatedCipherSuite { get { RequireReady(); return _cipher; } }
    public SslApplicationProtocol NegotiatedApplicationProtocol { get { RequireReady(); return _alpn; } }
    public X509Certificate? LocalCertificate { get { RequireReady(); return _identity; } }
    public X509Certificate? RemoteCertificate
    {
        get { lock (_gate) { RequireReady(); _exposed = true; return _peer; } }
    }

    private static PlatformNotSupportedException Unsupported(string capability) =>
        new PlatformNotSupportedException("Mbed TLS SslStream does not support " + capability + ".");
    public static Exception LegacyCipherInfo() => Unsupported("obsolete cipher metadata. Use NegotiatedCipherSuite");
    public ChannelBinding? GetChannelBinding(ChannelBindingKind kind) => throw Unsupported("channel binding");
    public Task NegotiateClientCertificateAsync(CancellationToken cancellationToken) => throw Unsupported("renegotiation");
    public Task AuthenticateAsServerAsync(ServerOptionsSelectionCallback callback, object? state,
        CancellationToken cancellationToken) => throw Unsupported("server options callbacks");

    public void AuthenticateAsClient(SslClientAuthenticationOptions options) =>
        Authenticate(options, null, false, default).GetAwaiter().GetResult();
    public Task AuthenticateAsClientAsync(SslClientAuthenticationOptions options, CancellationToken cancellationToken) =>
        Authenticate(options, null, true, cancellationToken);
    public void AuthenticateAsServer(SslServerAuthenticationOptions options) =>
        Authenticate(null, options, false, default).GetAwaiter().GetResult();
    public Task AuthenticateAsServerAsync(SslServerAuthenticationOptions options, CancellationToken cancellationToken) =>
        Authenticate(null, options, true, cancellationToken);

    private async Task Authenticate(SslClientAuthenticationOptions? client, SslServerAuthenticationOptions? server,
        bool useAsync, CancellationToken token)
    {
        if (client == null && server == null) throw new ArgumentNullException("options");
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            CheckState();
            if (_state != State.New) throw new InvalidOperationException("Authentication is already in progress or completed.");
            _state = State.Handshake;
            _server = server != null;
        }
        try
        {
            lock (_gate)
            {
                CheckState();
                if (_unsupportedConstructor) throw Unsupported("callbacks or optional encryption");
                if (client != null) StartClient(client);
                else StartServer(server!);
            }
            await Pump(Operation.Handshake, default, useAsync, token).ConfigureAwait(false);
            lock (_gate)
            {
                CheckState();
                FinishAuthentication();
                _state = State.Ready;
            }
        }
        catch { Fail(); throw; }
    }

    private static int Versions(SslProtocols protocols) => protocols switch
    {
        SslProtocols.Tls12 => 1,
        SslProtocols.Tls13 => 2,
        SslProtocols.Tls12 | SslProtocols.Tls13 => 3,
        _ => throw Unsupported("unspecified or legacy protocols. Explicitly select TLS 1.2, TLS 1.3 or both")
    };

    private static void Common(bool renegotiate, bool resume, EncryptionPolicy encryption, X509RevocationMode revocation,
        bool hasCipherPolicy, bool allowPss, bool allowPkcs1)
    {
        if (revocation != X509RevocationMode.NoCheck) throw Unsupported("revocation checks");
        if (encryption != EncryptionPolicy.RequireEncryption) throw Unsupported("optional encryption");
        if (renegotiate || resume) throw Unsupported("renegotiation or session resumption. Disable both explicitly");
        if (hasCipherPolicy || !allowPss || !allowPkcs1)
            throw Unsupported("cipher suite or signature algorithm policies");
    }

    private void StartClient(SslClientAuthenticationOptions options)
    {
        Common(options.AllowRenegotiation, options.AllowTlsResume, options.EncryptionPolicy,
            options.CertificateRevocationCheckMode,
            options.CipherSuitesPolicy != null, options.AllowRsaPssPadding, options.AllowRsaPkcs1Padding);
        if (options.RemoteCertificateValidationCallback != null || options.LocalCertificateSelectionCallback != null ||
            options.ClientCertificateContext != null || options.ClientCertificates?.Count > 0)
            throw Unsupported("client certificates or validation/selection callbacks");
        // Freeze all requested policy data before entering the handshake.
        var policy = options.CertificateChainPolicy?.Clone();
        ChainPal.Validate(policy, true);
        string? host = options.TargetHost;
        if (string.IsNullOrEmpty(host) || host.Length > 253 || IPAddress.TryParse(host, out _))
            throw Unsupported("missing or non-DNS identity");
        foreach (char ch in host)
            if (ch > 127 || ch == 0) throw Unsupported("non-ASCII DNS identity");
        _host = host;
        Create(Versions(options.EnabledSslProtocols), options.ApplicationProtocols);
        foreach (X509Certificate2 root in policy!.CustomTrustStore) Certificate(2, root);
        Start(Encoding.ASCII.GetBytes(host));
    }

    private void StartServer(SslServerAuthenticationOptions options)
    {
        Common(options.AllowRenegotiation, options.AllowTlsResume, options.EncryptionPolicy,
            options.CertificateRevocationCheckMode,
            options.CipherSuitesPolicy != null, options.AllowRsaPssPadding, options.AllowRsaPkcs1Padding);
        if (options.ClientCertificateRequired || options.RemoteCertificateValidationCallback != null ||
            options.ServerCertificateSelectionCallback != null || options.CertificateChainPolicy != null)
            throw Unsupported("client authentication, custom trust or selection callbacks");
        if (options.ServerCertificateContext != null || options.ServerCertificate is not X509Certificate2 identity)
            throw Unsupported("server certificate contexts or missing X509Certificate2 identity");
        _identity = identity;
        Create(Versions(options.EnabledSslProtocols), options.ApplicationProtocols);
        Certificate(0, identity);
        using AsymmetricAlgorithm? key = (AsymmetricAlgorithm?)identity.GetRSAPrivateKey() ?? identity.GetECDsaPrivateKey();
        if (key == null) throw Unsupported("missing or unsupported server private key");
        // Certificate-associated Windows CNG keys can include PKCS#8
        // attributes the Mbed TLS reader cannot consume. Use the framework's
        // RFC 5915 encoder for EC. The PAL still checks the certificate pair.
        byte[] encoded = key is ECDsa ec ? ec.ExportECPrivateKey() : key.ExportPkcs8PrivateKey();
        try { Start(encoded); }
        finally { CryptographicOperations.ZeroMemory(encoded); }
    }

    private unsafe void Create(int versions, List<SslApplicationProtocol>? protocols)
    {
        _native = Native.wa_tls_create(_server ? 1 : 0, versions);
        if (_native == 0) throw new AuthenticationException("Cannot allocate a TLS session.");
        if (protocols is not { Count: > 0 }) return;
        int size = 0;
        foreach (var item in protocols)
        {
            int n = item.Protocol.Length;
            if (n is < 1 or > 255 || size + 1 + n > 65533) throw Unsupported("invalid ALPN lengths");
            size += 1 + n;
        }
        byte[] encoded = new byte[size];
        int offset = 0;
        foreach (var item in protocols)
        {
            var bytes = item.Protocol.Span;
            encoded[offset++] = checked((byte)bytes.Length);
            bytes.CopyTo(encoded.AsSpan(offset));
            offset += bytes.Length;
        }
        fixed (byte* p = encoded)
        {
            int status = Native.wa_tls_set_alpn(_native, p, size);
            if (status == Native.Unsupported) throw Unsupported("ALPN on this target or protocol names containing NUL");
            CheckSetup(status);
        }
        _hasAlpn = true;
    }
    private unsafe void Certificate(int role, X509Certificate2 cert)
    {
        byte[] bytes = cert.RawData;
        fixed (byte* p = bytes) CheckSetup(Native.wa_tls_certificate(_native, role, p, bytes.Length));
    }
    private unsafe void Start(byte[] bytes)
    {
        fixed (byte* p = bytes) CheckSetup(Native.wa_tls_start(_native, p, bytes.Length));
    }
    private void CheckSetup(int result)
    {
        if (result == Native.Unsupported) throw Unsupported("the supplied identity, policy or X.509 extensions");
        if (result != 0) throw new AuthenticationException(Diagnostic());
    }

    private unsafe void FinishAuthentication()
    {
        _protocol = Native.wa_tls_version(_native) switch
        {
            1 => SslProtocols.Tls12,
            2 => SslProtocols.Tls13,
            _ => throw new AuthenticationException("Invalid negotiated TLS version.")
        };
        int id = Native.wa_tls_cipher(_native);
        if (id <= 0 || id > ushort.MaxValue) throw new AuthenticationException("Missing negotiated TLS cipher suite.");
        _cipher = (TlsCipherSuite)id;
        if (_hasAlpn)
        {
            byte[] selected = new byte[255];
            int length;
            fixed (byte* p = selected) length = Native.wa_tls_get_alpn(_native, p, selected.Length);
            if (length < 0 || length > selected.Length) throw new AuthenticationException("Invalid ALPN result.");
            if (length > 0) _alpn = new SslApplicationProtocol(selected[..length]);
        }
        if (_server)
        {
            byte[] name = new byte[253];
            int length;
            fixed (byte* p = name) length = Native.wa_tls_server_name(_native, p, name.Length);
            if (length < 0 || length > name.Length) throw new AuthenticationException("Invalid SNI value.");
            _host = Encoding.ASCII.GetString(name, 0, length);
        }
        else
        {
            int n = Native.wa_tls_peer(_native, null, 0);
            if (n is < 1 or > 1048576 || Native.wa_tls_verify_flags(_native) != 0)
                throw new AuthenticationException("Peer certificate verification failed.");
            byte[] bytes = new byte[n];
            fixed (byte* p = bytes)
                if (Native.wa_tls_peer(_native, p, n) != n) throw new AuthenticationException("Cannot read peer certificate.");
            _peer = X509CertificateLoader.LoadCertificate(bytes);
        }
    }
    private string Diagnostic() => $"Mbed TLS failed (native {Native.wa_tls_error(_native)}, certificate flags {Native.wa_tls_verify_flags(_native)}).";

    private void CheckState()
    {
        if (_state == State.Disposed) throw new ObjectDisposedException(nameof(SslStream));
        if (_state == State.Failed) throw new IOException("The TLS session has failed.");
    }

    private void RequireReady()
    {
        CheckState();
        if (!IsAuthenticated) throw new InvalidOperationException("The TLS session is not authenticated.");
    }

    private void Fail()
    {
        lock (_gate)
        {
            if (_state == State.Disposed) return;
            _state = State.Failed;
            Release();
        }
    }
    private void Release()
    {
        CryptographicOperations.ZeroMemory(_readAhead.Span);
        _readAhead = default;
        if (_native != 0) { Native.wa_tls_destroy(_native); _native = 0; }
        if (!_exposed) _peer?.Dispose();
        _peer = null;
    }
    public void CloseContext()
    {
        lock (_gate)
        {
            if (_state == State.Disposed) return;
            _state = State.Disposed;
            Release();
        }
    }
}
