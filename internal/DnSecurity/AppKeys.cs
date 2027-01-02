using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace WindAOT.Security;

// Only the explicit portable provider for 8.x redirects the framework factories.
// Keep the BCL's PKCS#8, PKCS#1, SEC1, SubjectPublicKeyInfo and signature codecs.
public static unsafe class AppKeys
{
    public static RSA CreateRSA() => new Rsa();
    public static ECDsa CreateECDsa() => new Ec();

    public static ECDsa CreateECDsa(ECCurve curve)
    {
        var key = new Ec();
        try { key.GenerateKey(curve); return key; }
        catch { key.Dispose(); throw; }
    }

    public static ECDsa CreateECDsa(ECParameters parameters)
    {
        var key = new Ec();
        try { key.ImportParameters(parameters); return key; }
        catch { key.Dispose(); throw; }
    }

    private static void Require(int status)
    {
        if (status == Native.Unsupported) throw new PlatformNotSupportedException("Unsupported Mbed TLS key operation.");
        if (status != 0) throw new CryptographicException("Mbed TLS key operation failed.");
    }

    private sealed class Handle : SafeHandle
    {
        internal Handle(int bits, byte[]? fields) : base(0, true)
        {
            nint value = 0;
            fixed (byte* data = fields)
                Require(Native.wa_key_create(bits, data, fields?.Length ?? 0, &value));
            SetHandle(value);
        }

        public override bool IsInvalid => handle == 0;
        protected override bool ReleaseHandle()
        {
            Native.wa_key_destroy(handle);
            return true;
        }
    }

    // Serialize replacement, disposal and use of the native context. Generate
    // lazily so importing an existing key never generates a throwaway key.
    private sealed class State(int bits) : IDisposable
    {
        private Handle? _key;
        private bool _disposed;
        private int _bits = bits;

        internal int Bits
        {
            get { lock (this) { Check(); return _bits; } }
            set
            {
                lock (this)
                {
                    Check();
                    if (_bits == value) return;
                    _key?.Dispose();
                    _key = null;
                    _bits = value;
                }
            }
        }

        private void Check()
        {
            if (_disposed) throw new ObjectDisposedException("key");
        }

        internal void Replace(int size, byte[]? fields)
        {
            lock (this)
            {
                Check();
                Handle replacement = new(size, fields);
                _key?.Dispose();
                _key = replacement;
                _bits = size;
            }
        }

        private nint Value
        {
            get
            {
                Check();
                _key ??= new Handle(_bits, null);
                return _key.DangerousGetHandle();
            }
        }

        internal void Export(byte[] fields)
        {
            lock (this)
            {
                fixed (byte* data = fields)
                    Require(Native.wa_key_export(Value, data, fields.Length));
            }
        }

        // EC signatures contain two fixed-width coordinates. RSA signatures
        // occupy exactly one modulus and supported RSA keys start at 2048 bits.
        private int SignatureSize => _bits >= 2048 ? _bits / 8 : 2 * ((_bits + 7) / 8);

        internal byte[] Sign(byte[] hash, bool pss)
        {
            ArgumentNullException.ThrowIfNull(hash);
            lock (this)
            {
                byte[] result = new byte[SignatureSize];
                fixed (byte* h = hash, s = result)
                    Require(Native.wa_key_signature(Value, 1, pss ? 1 : 0, h, hash.Length, s, result.Length));
                return result;
            }
        }

        internal bool Verify(byte[] hash, byte[] signature, bool pss)
        {
            ArgumentNullException.ThrowIfNull(hash);
            ArgumentNullException.ThrowIfNull(signature);
            lock (this)
            {
                Check();
                if (signature.Length != SignatureSize) return false;
                int status;
                fixed (byte* h = hash, s = signature)
                    status = Native.wa_key_signature(Value, 0, pss ? 1 : 0, h, hash.Length, s, signature.Length);
                if (status == Native.Rejected) return false;
                Require(status);
                return true;
            }
        }

        internal int Crypt(bool decrypt, int oaep, ReadOnlySpan<byte> data, Span<byte> scratch)
        {
            lock (this)
            {
                int result;
                fixed (byte* input = data, output = scratch)
                    result = Native.wa_key_rsa_crypt(Value, decrypt ? 1 : 0, oaep, input, data.Length,
                                                     output, scratch.Length);
                if (result < 0) Require(result);
                if (result > _bits / 8 || (!decrypt && result != _bits / 8))
                    throw new CryptographicException("Invalid RSA result length.");
                return result;
            }
        }

        public void Dispose()
        {
            lock (this)
            {
                _disposed = true;
                _key?.Dispose();
                _key = null;
            }
        }
    }

    private static void Put(byte[] fields, int offset, int length, byte[]? value)
    {
        if (value == null || value.Length != length) throw new CryptographicException("Invalid key parameter.");
        value.CopyTo(fields, offset);
    }

    private sealed class Rsa : RSA
    {
        private readonly State _state = new(2048);
        public override KeySizes[] LegalKeySizes => [new KeySizes(2048, 4096, 1024)];
        public override int KeySize
        {
            get => _state.Bits;
            set { Supported(value); _state.Bits = value; }
        }

        private static void Supported(int bits)
        {
            if (bits is not (2048 or 3072 or 4096))
                throw new PlatformNotSupportedException("Mbed TLS app RSA keys must have 2048, 3072 or 4096 bits.");
        }

        public override void ImportParameters(RSAParameters parameters)
        {
            int n = parameters.Modulus?.Length ?? 0;
            if (parameters.Exponent == null || parameters.Exponent.Length == 0 ||
                parameters.Exponent.Length > n) throw new CryptographicException("Invalid RSA parameters.");
            Supported(checked(8 * n));
            bool secret = parameters.D != null;
            if (!secret && (parameters.P != null || parameters.Q != null || parameters.DP != null ||
                            parameters.DQ != null || parameters.InverseQ != null))
                throw new CryptographicException("Incomplete RSA private key.");
            byte[] fields = new byte[secret ? 11 * n / 2 : 2 * n];
            try
            {
                Put(fields, 0, n, parameters.Modulus);
                parameters.Exponent.CopyTo(fields, 2 * n - parameters.Exponent.Length);
                if (secret)
                {
                    Put(fields, 2 * n, n, parameters.D);
                    Put(fields, 3 * n, n / 2, parameters.P);
                    Put(fields, 3 * n + n / 2, n / 2, parameters.Q);
                    Put(fields, 4 * n, n / 2, parameters.DP);
                    Put(fields, 4 * n + n / 2, n / 2, parameters.DQ);
                    Put(fields, 5 * n, n / 2, parameters.InverseQ);
                }
                _state.Replace(n * 8, fields);
            }
            finally { CryptographicOperations.ZeroMemory(fields); }
        }

        public override RSAParameters ExportParameters(bool includePrivateParameters)
        {
            lock (_state)
            {
                int n = _state.Bits / 8;
                byte[] fields = new byte[includePrivateParameters ? 11 * n / 2 : 2 * n];
                try
                {
                    _state.Export(fields);
                    int e = n;
                    while (e < 2 * n - 1 && fields[e] == 0) ++e;
                    var p = new RSAParameters { Modulus = fields[..n], Exponent = fields[e..(2 * n)] };
                    if (includePrivateParameters)
                    {
                        p.D = fields[(2 * n)..(3 * n)];
                        p.P = fields[(3 * n)..(3 * n + n / 2)];
                        p.Q = fields[(3 * n + n / 2)..(4 * n)];
                        p.DP = fields[(4 * n)..(4 * n + n / 2)];
                        p.DQ = fields[(4 * n + n / 2)..(5 * n)];
                        p.InverseQ = fields[(5 * n)..];
                    }
                    return p;
                }
                finally { CryptographicOperations.ZeroMemory(fields); }
            }
        }

        private static bool Padding(byte[] hash, HashAlgorithmName algorithm, RSASignaturePadding padding)
        {
            ArgumentNullException.ThrowIfNull(hash);
            ArgumentNullException.ThrowIfNull(padding);
            int size = algorithm.Name switch
            {
                "SHA256" => 32, "SHA384" => 48, "SHA512" => 64,
                _ => throw new PlatformNotSupportedException("RSA signatures require SHA-256, SHA-384 or SHA-512.")
            };
            if (hash.Length != size) throw new CryptographicException("Invalid RSA hash length.");
            if (padding == RSASignaturePadding.Pss) return true;
            if (padding == RSASignaturePadding.Pkcs1) return false;
            throw new PlatformNotSupportedException("Unsupported RSA padding.");
        }

        public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
            _state.Sign(hash, Padding(hash, hashAlgorithm, padding));
        public override bool VerifyHash(byte[] hash, byte[] signature, HashAlgorithmName hashAlgorithm,
            RSASignaturePadding padding) => _state.Verify(hash, signature, Padding(hash, hashAlgorithm, padding));

        private static int OaepHashSize(RSAEncryptionPadding padding)
        {
            ArgumentNullException.ThrowIfNull(padding);
            if (padding.Mode == RSAEncryptionPaddingMode.Pkcs1) return 0;
            if (padding.Mode != RSAEncryptionPaddingMode.Oaep)
                throw new PlatformNotSupportedException("Unsupported RSA encryption padding.");
            return padding.OaepHashAlgorithm.Name switch
            {
                "SHA1" => 20, "SHA256" => 32, "SHA384" => 48, "SHA512" => 64,
                _ => throw new PlatformNotSupportedException("Unsupported RSA OAEP hash algorithm.")
            };
        }

        private const int MaxKeyBytes = 4096 / 8;
        private byte[] Crypt(bool decrypt, byte[] data, RSAEncryptionPadding padding)
        {
            ArgumentNullException.ThrowIfNull(data);
            // Keep this buffer off the dynamic stack. VC12 x86 must unwind
            // through the cleanup when a provider rejects a message.
            Span<byte> scratch = new byte[MaxKeyBytes];
            try
            {
                int count = _state.Crypt(decrypt, OaepHashSize(padding), data, scratch);
                return scratch[..count].ToArray();
            }
            finally { CryptographicOperations.ZeroMemory(scratch); }
        }

        private bool TryCrypt(bool decrypt, ReadOnlySpan<byte> data, Span<byte> destination,
                              RSAEncryptionPadding padding, out int bytesWritten)
        {
            bytesWritten = 0;
            Span<byte> scratch = new byte[MaxKeyBytes];
            try
            {
                int count = _state.Crypt(decrypt, OaepHashSize(padding), data, scratch);
                if (!scratch[..count].TryCopyTo(destination)) return false;
                bytesWritten = count;
                return true;
            }
            catch (CryptographicException)
            {
                if (decrypt) CryptographicOperations.ZeroMemory(destination);
                throw;
            }
            finally { CryptographicOperations.ZeroMemory(scratch); }
        }

        public override byte[] Encrypt(byte[] data, RSAEncryptionPadding padding) => Crypt(false, data, padding);
        public override byte[] Decrypt(byte[] data, RSAEncryptionPadding padding) => Crypt(true, data, padding);
        public override bool TryEncrypt(ReadOnlySpan<byte> data, Span<byte> destination,
            RSAEncryptionPadding padding, out int bytesWritten) => TryCrypt(false, data, destination, padding, out bytesWritten);
        public override bool TryDecrypt(ReadOnlySpan<byte> data, Span<byte> destination,
            RSAEncryptionPadding padding, out int bytesWritten) => TryCrypt(true, data, destination, padding, out bytesWritten);
        protected override void Dispose(bool disposing)
        {
            if (disposing) _state.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class Ec : ECDsa
    {
        private const string P256 = "1.2.840.10045.3.1.7", P384 = "1.3.132.0.34", P521 = "1.3.132.0.35";
        private readonly State _state = new(256);
        public override KeySizes[] LegalKeySizes => [new KeySizes(256, 384, 128), new KeySizes(521, 521, 0)];
        public override int KeySize
        {
            get => _state.Bits;
            set
            {
                if (value is not (256 or 384 or 521)) throw UnsupportedCurve();
                _state.Bits = value;
            }
        }

        private static PlatformNotSupportedException UnsupportedCurve() =>
            new("Only the NIST P-256, P-384 and P-521 named curves are supported.");

        private static int Size(ECCurve curve)
        {
            if (!curve.IsNamed) throw UnsupportedCurve();
            return curve.Oid.Value switch { P256 => 256, P384 => 384, P521 => 521, _ => throw UnsupportedCurve() };
        }

        public override void GenerateKey(ECCurve curve)
        {
            // Validate before reducing a named curve to a size. Explicit
            // fields on a named curve would otherwise be silently discarded.
            curve.Validate();
            _state.Replace(Size(curve), null);
        }

        public override void ImportParameters(ECParameters parameters)
        {
            parameters.Validate();
            int bits = Size(parameters.Curve);
            int n = (bits + 7) / 8;
            byte[] fields = new byte[1 + (parameters.D == null ? 2 : 3) * n];
            try
            {
                fields[0] = 4;
                Put(fields, 1, n, parameters.Q.X);
                Put(fields, 1 + n, n, parameters.Q.Y);
                if (parameters.D != null) Put(fields, 1 + 2 * n, n, parameters.D);
                _state.Replace(bits, fields);
            }
            finally { CryptographicOperations.ZeroMemory(fields); }
        }

        public override ECParameters ExportParameters(bool includePrivateParameters)
        {
            lock (_state)
            {
                int bits = _state.Bits;
                int n = (bits + 7) / 8;
                byte[] fields = new byte[1 + (includePrivateParameters ? 3 : 2) * n];
                try
                {
                    _state.Export(fields);
                    Oid oid = bits switch
                    {
                        256 => new Oid(P256, "nistP256"), 384 => new Oid(P384, "nistP384"),
                        521 => new Oid(P521, "nistP521"), _ => throw UnsupportedCurve()
                    };
                    return new ECParameters
                    {
                        Curve = ECCurve.CreateFromOid(oid),
                        Q = new ECPoint { X = fields[1..(1 + n)], Y = fields[(1 + n)..(1 + 2 * n)] },
                        D = includePrivateParameters ? fields[(1 + 2 * n)..] : null
                    };
                }
                finally { CryptographicOperations.ZeroMemory(fields); }
            }
        }

        public override ECParameters ExportExplicitParameters(bool includePrivateParameters) =>
            throw new PlatformNotSupportedException("Explicit curves are unavailable for this provider.");
        public override byte[] SignHash(byte[] hash) => _state.Sign(hash, false);
        public override bool VerifyHash(byte[] hash, byte[] signature) => _state.Verify(hash, signature, false);
        protected override void Dispose(bool disposing)
        {
            if (disposing) _state.Dispose();
            base.Dispose(disposing);
        }
    }
}

internal static unsafe partial class Native
{
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int wa_key_create(int bits, byte* data, int count, nint* result);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void wa_key_destroy(nint key);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int wa_key_export(nint key, byte* data, int count);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int wa_key_signature(nint key, int sign, int pss, byte* hash, int size,
        byte* signature, int length);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int wa_key_rsa_crypt(nint key, int decrypt, int oaepHashSize, byte* data,
        int count, byte* output, int capacity);
}
