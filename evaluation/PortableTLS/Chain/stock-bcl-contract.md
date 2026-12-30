# Portable provider: stock .NET 11 Linux X509Chain contract and safe integration boundary

Source audit pinned to dotnet/runtime v11.0.1; this is design evidence, not an
implemented BCL ChainPal. The existing Portable provider reports its actual
backend (not OpenSSL) and its chain experiments remain evaluation-only.

## 1. The existing managed entry point has a provider-specific assumption

- [X509Chain.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/X509Chain.cs)
  validates custom trust input and invokes ChainPal.BuildChain with leaf,
  extra store, application/certificate policies, custom roots/trust mode,
  explicit verification instant, revocation mode/flag, timeout and
  download setting. It later calls IChainPal.Verify with VerificationFlags.
  A normal policy failure exposes meaningful chain elements and statuses.
  A failure to build/interpret a chain must be an exception or, when the
  internal overload requests normalization, false; empty status is NOT a
  supported representation of a policy failure.
- [ChainPal.OpenSsl.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/ChainPal.OpenSsl.cs)
  opens CurrentUser Disallowed before constructing the OpenSSL processor.
  It finds a path, optionally fetches AIA issuers, commits the path,
  applies revocation, and finishes managed application/certificate policy.
- [OpenSslX509ChainProcessor.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslX509ChainProcessor.cs)
  has a static version dispatch: OpenSSL 3.x and 1.1.1 each select a
  version-specific error decoder; smaller version is an exception.
  Portable intentionally returns 0 for OpenSslVersionNumber. DO NOT
  manufacture a false OpenSSL version to get the original processor running.
  This is a genuine provider boundary; a native ABI with the same symbol
  names is insufficient by itself.
- [UnixChainVerifier.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/UnixChainVerifier.cs)
  consumes actual per-element errors and caller flags. An empty element
  list can be interpreted as no errors. Never return an empty successful
  chain or an incomplete status set on ambiguous verifier failures.

A sound approach is to preserve the existing BCL OpenSSL path for that
backend and introduce an actual portable provider implementation at the
ChainPal/IChainPal platform boundary, not at individual application calls.
The provider must see real policies before validation and reject any
unimplemented policy, including the later VerificationFlags. The existing
managed policy/status logic can be reused where fidelity is established,
but not by lying about the provider or returning a success stub.

## 2. Real store semantics required by the stock implementation

System stores:
- [OpenSslCachedSystemStoreProvider.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslCachedSystemStoreProvider.cs)
  loads a configured PEM file and directories. File identity deduplicates
  linked bundles/files; certificate equality deduplicates certificates.
  Self-issued and non-self-issued certs are separated into root and
  intermediate collections. The cache refreshes on detected writes and a
  periodic timeout; callers retain old stack references.
- [pal_x509_root.c](https://github.com/dotnet/runtime/blob/v11.0.1/src/native/libs/System.Security.Cryptography.Native/pal_x509_root.c)
  obtains SSL_CERT_DIR / SSL_CERT_FILE or the native provider's default.
  An explicitly set empty string is not the same as an unset variable.
  Portable needs an intentional, target/distro-specific default root
  configuration; do not union random paths, or claim missing files are a
  verified empty system store. Retain managed parsing's regular PEM vs
  AUX trust distinction; never reinterpret BEGIN TRUSTED CERTIFICATE AUX
  usage restrictions as unrestricted trust.
- LocalMachine only exposes read-only roots/intermediates through this
  Unix implementation; do not mutate host trust configuration.

User stores:
- [OpenSslCachedDirectoryStoreProvider.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslCachedDirectoryStoreProvider.cs)
  calls the native directory importer if the selected actual directory
  exists, and caches the resulting retained certificate collection.
- [OpenSslDirectoryBasedStoreProvider.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslDirectoryBasedStoreProvider.cs)
  uses the existing managed persisted-file API to determine the user's
  cryptography/X509 store root and lowercased store name. Do not replace it
  with an invented path or assume existing My, CA, or Root stores are empty.
- Native [pal_x509.c](https://github.com/dotnet/runtime/blob/v11.0.1/src/native/libs/System.Security.Cryptography.Native/pal_x509.c)
  directory import enumerates case-insensitive .pfx names, parses PKCS#12
  with its null/empty-password convention, discards the private key and
  returns the selected public certificate (or first public cert in auxiliary
  stack). It does not insert every bag into trust. A portable implementation
  needs genuine PKCS#12 MAC/encryption/selection semantics. Until then fail
  closed for existing unsupported PFX data; do not pass empty fabricated
  stores. Only local test fixture directories should be used for experiments.
- Disallowed is a real guard: stock currently does not implement entries,
  but inspects the actual selected Disallowed directory and rejects if it
  contains files. Preserve the guard rather than returning an invented
  empty collection. The current stock Unix store doesn't support editing
  Disallowed; Portable should not pretend otherwise.

CustomRootTrust still runs system/user store collection initialization:
explicit self-issued custom certificates go to trust, other custom
certificates go to untrusted; user CA/My and system intermediate collections
remain untrusted candidates. The user root store is not promoted into custom
trust. A first strict custom-root experiment therefore must verify genuine
store input/guard behavior, even when test fixture stores deliberately contain
no intermediates. Choosing an explicitly isolated test HOME/trust directory is
valid for a controlled fixture; changing a real application trust store or
assuming its contents are empty is not.

## 3. Native context ABI and ownership

Pinned pal_x509.c / [pal_x509.h](https://github.com/dotnet/runtime/blob/v11.0.1/src/native/libs/System.Security.Cryptography.Native/pal_x509.h)
contract:
- NewX509Stack owns its references; Push transfers one retained reference on
  success only; StackAddMultiple acquires refs; GetX509StackField returns
  borrowed pointer; RecursiveFree releases owned references.
- X509ChainNew retains actual supplied roots in the new store, preserving
  deduplication; only true supplied trust is trusted. An empty actual explicit
  trust store cannot validate a leaf.
- X509StoreCtxInit binds the store, leaf and shared mutable untrusted stack
  and requests CHECK_SS_SIGNATURE. A root's self-signature is therefore part
  of the stock verification behavior. Existing MbedTLS evaluation requires
  trusted CA/self-issued identity and an explicit selected anchor. The
  follow-up evaluation now also verifies the actual selected anchor's
  self-signature with Mbed TLS and rejects the modified-root fixture; an
  independent OpenSSL CLI CHECK_SS_SIGNATURE test agrees. This is not
  yet a stock BCL status-code integration test.
- GetChain returns independently retained owned path stack in leaf-to-root
  order; GetCurrentCert uprefs current error certificate; GetSharedUntrusted
  is borrowed; commit/reset/rebuild preserve the intended leaf/actual trusted
  roots/time and update untrusted path candidates without promoting them
  to trust. Build retries after extra-store additions. Signature-error
  recovery can clone state; cannot report that an untrusted cert became trusted.
- GetError/GetErrorDepth/GetAppData and callback must represent the current
  real error and depth. For collecting all errors the stock callback may
  ask OpenSSL to continue even if verification is invalid; the final
  managed result derives from recorded errors. Never interpret callback
  return 1 as end-user acceptance.

## 4. Verification instant, status and policy mapping

Stock X509StoreSetVerifyTime receives the requested absolute Unix time
(seconds) and refuses unrepresentable values on 32-bit time environments.
Mbed TLS's default verifier uses host current time instead. The isolated
verification-clock experiment now builds the actual vendored library with a
fixed compile-time clock macro dispatch, and uses a scoped thread-local
caller instant (nested scopes restore, unrelated threads get real time).
It validates representability in native time_t and the BCL year range.
Real native chain tests passed at independent caller instants concurrently.
Six exact notBefore/notAfter boundary results agree with independent
OpenSSL -attime. In particular Mbed TLS accepts equality at notAfter,
while OpenSSL rejects; the experiment adds an explicit rejection at that
boundary without clearing any Mbed TLS flags. This is still evaluation
only: the stock CoreCLR comparison and production provider integration
remain pending. Unsupported time conversion must fail closed; do not
change system time or mutate a process-global callback on each request.

Mbed TLS's raw verification flags are not OpenSSL status codes. In
particular NOT_TRUSTED can cover distinct causes including issuer discovery
and signature verification. Incorrectly converting an ambiguous signature
failure to PartialChain/UntrustedRoot would be dangerous if managed flags
allow unknown authority. The safe current experiment reports raw flags
and rejects all nonzero flags. Before exposing managed chain statuses:
- map only demonstrably equivalent errors with correct chain depth;
- preserve every applicable error (including simultaneous expiry/signature,
  missing issuer vs bad signature, constraints, key usage, malformed ext);
- unknown/unrepresentable cases must throw or be explicitly unsupported,
  rather than map to a flag that the caller might suppress;
- do not fake version-specific OpenSSL numeric codes. Constrain initial
  policy to strict NoFlag (reject unsupported ignore flags at Verify).
- let the real BCL policy implementation check application/certificate
  policies or reject those policies, not ignore them. Unknown or unimplemented
  constraints and critical extensions cannot succeed.

## 5. Small next checkpoints

1. Root self-signature regression is now independently complete (29 native
   context checks, including selected modified root rejection, compared with
   OpenSSL CLI CHECK_SS_SIGNATURE). Independent verification-clock tests
   now pass 17 native + 6 OpenSSL boundaries; actual stock CoreCLR time
   comparison and integration remain. Add per-element negative status
   fixtures; keep evaluation isolated.
2. Read-only source/guard experiment now passes 21 checks, distinguishing
   configured defaults vs environment overrides and actual missing/empty/
   unreadable/PFX/Disallowed paths. Actual system PEM trust import and
   PKCS12 public-cert selection remain pending; never touch host trust.
3. Define a provider-neutral managed ChainPal implementation with complete
   policy admission contract and exact ownership, without OpenSSL version spoof.
   Narrow explicit-root + strict + no downloads/revocation/purpose first,
   only if genuine store handling and error/time semantics are correct.
4. Run unchanged stock .NET11 X509Chain.Build fixture as generated C++11 on
   Linux x64, with positive/negative policy and status comparisons. Only then
   enable that precisely supported subset. Direct TLS/SslStream remains
   a separate handshake/identity/revocation obligation.
