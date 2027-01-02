using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace WindAOT.Security;

// Only the explicit portable provider for 8.x redirects the framework factories.
// Keep the BCL's PKCS#8, PKCS#1, SEC1, SubjectPublicKeyInfo and signature codecs.
public static unsafe class AppKeys
{
    public static RSA CreateRSA() => new Rsa();
    public static ECDsa CreateECDsa() => new P256();

    public static ECDsa CreateECDsa(ECCurve curve)
    {
        var key = new P256();
        try { key.GenerateKey(curve); return key; }
        catch { key.Dispose(); throw; }
    }

    public static ECDsa CreateECDsa(ECParameters parameters)
    {
        var key = new P256();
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

        internal byte[] Sign(byte[] hash, bool pss)
        {
            ArgumentNullException.ThrowIfNull(hash);
            lock (this)
            {
                byte[] result = new byte[_bits == 256 ? 64 : _bits / 8];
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
                if (signature.Length != (_bits == 256 ? 64 : _bits / 8)) return false;
                int status;
                fixed (byte* h = hash, s = signature)
                    status = Native.wa_key_signature(Value, 0, pss ? 1 : 0, h, hash.Length, s, signature.Length);
                if (status == Native.Rejected) return false;
                Require(status);
                return true;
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
        public override byte[] Encrypt(byte[] data, RSAEncryptionPadding padding) =>
            throw new PlatformNotSupportedException("RSA encryption is unavailable for this provider.");
        public override byte[] Decrypt(byte[] data, RSAEncryptionPadding padding) =>
            throw new PlatformNotSupportedException("RSA decryption is unavailable for this provider.");
        protected override void Dispose(bool disposing)
        {
            if (disposing) _state.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class P256 : ECDsa
    {
        private const string CurveOid = "1.2.840.10045.3.1.7";
        private readonly State _state = new(256);
        public override KeySizes[] LegalKeySizes => [new KeySizes(256, 256, 0)];
        public override int KeySize
        {
            get => _state.Bits;
            set
            {
                if (value != 256) throw new PlatformNotSupportedException("Only ECDSA P-256 is supported.");
                _state.Bits = value;
            }
        }

        private static void Supported(ECCurve curve)
        {
            if (!curve.IsNamed || curve.Oid.Value != CurveOid)
                throw new PlatformNotSupportedException("Only the NIST P-256 named curve is supported.");
        }

        public override void GenerateKey(ECCurve curve)
        {
            Supported(curve);
            _state.Replace(256, null);
        }

        public override void ImportParameters(ECParameters parameters)
        {
            Supported(parameters.Curve);
            byte[] fields = new byte[parameters.D == null ? 65 : 97];
            try
            {
                fields[0] = 4;
                Put(fields, 1, 32, parameters.Q.X);
                Put(fields, 33, 32, parameters.Q.Y);
                if (parameters.D != null) Put(fields, 65, 32, parameters.D);
                _state.Replace(256, fields);
            }
            finally { CryptographicOperations.ZeroMemory(fields); }
        }

        public override ECParameters ExportParameters(bool includePrivateParameters)
        {
            byte[] fields = new byte[includePrivateParameters ? 97 : 65];
            try
            {
                _state.Export(fields);
                return new ECParameters
                {
                    Curve = ECCurve.CreateFromOid(new Oid(CurveOid, "nistP256")),
                    Q = new ECPoint { X = fields[1..33], Y = fields[33..65] },
                    D = includePrivateParameters ? fields[65..] : null
                };
            }
            finally { CryptographicOperations.ZeroMemory(fields); }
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
}
