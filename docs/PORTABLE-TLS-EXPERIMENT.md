# Portable TLS / crypto experiment (Linux x64)

This is a historical Linux experiment log. For current managed X509Chain,
SslStream, platform coverage and opt-in policy, see [managed TLS](MANAGED-TLS.md)
and the [integration tests](../evaluation/PortableTLS/Managed/README.md).

The Linux crypto backends are experimental and opt-in. `AUTO` remains the
default. The integrated checkpoint through `7e01b3cc` covers selected
cryptography operations, certificate inspection and the curl/Mbed TLS
HttpClient transport. That checkpoint did not include managed X509Chain
trust processing or direct SslStream. The native chain and streaming prototypes through `d3fb21f5` remain
under evaluation. The [chain](../evaluation/PortableTLS/Chain/provider-chain-contract.md),
[client](../evaluation/PortableTLS/TLS/tls-contract.md), [server](../evaluation/PortableTLS/TLS/tls-server-contract.md)
and [wire](../evaluation/PortableTLS/TLS/tls-wire-contract.md) tests are independent
of the WindAOT managed implementation. See [provider boundaries](#provider-boundary-for-a-unified-bcl).

During integration the Linux x64 native LateCaller and LateHttp probes both
passed, including the genuine framework HTTP constructor and property
accessors. These tests cover cross-assembly UnsafeAccessorType resolution.
They make no claim about certificate trust. Historical development
checkpoints below record what was tested at each stage.

## What is already present

- WindAOT vendors Mbed TLS 3.6.7 (see
  [provenance](../third_party/mbedtls/DN2CPP-VENDORED.md)). CMake builds it
  with vendored curl for HTTP/HTTPS, with the OpenSSL curl backend disabled.
- WindAOT's portable `CryptoNative_*` digest/HMAC/RNG subset
  (`runtime/core/intrinsics/dn2cpp_openssl_crypto_digest.cpp`) also does
  not link OpenSSL.
- The generated Linux PAL imports manifest, used by
  `runtime/cmake/dn2cpp_linux_pal.cmake`, requests the matching official
  NativeAOT OpenSSL PAL when code reaches imports beyond that subset. Full
  signing / key import is one example (`evaluation/UnixCrypto`).
  Its opaque OpenSSL objects are not interchangeable with portable digest
  handles. The existing rule to select exactly one provider is necessary.
- The HTTP transport shim cuts the managed SocketsHttpHandler/SslStream
  path. The curl TLS implementation does not establish that direct managed
  SslStream, server TLS, client certificates or the cryptographic PAL are
  implemented. The original Android SDK separately uses Java security
  and native Android PALs; this Linux experiment does not change it.

Mbed TLS is a sensible first candidate because it is already vendored and
provides TLS 1.2/1.3, X.509, RSA, ECDSA, authenticated encryption and
configurable build options. It can be built with its Apache-2.0 license
option; retain the vendor notices. wolfSSL (GPL/commercial) and BearSSL
(TLS 1.2 only) are not evaluated here. A bundled, supported OpenSSL build
remains another valid platform-specific alternative. A direct OpenSSL
binary compatibility library is **not** assumed.

## Reproduce the native capability proof

From the repository root, on Linux with GCC/G++, binutils and OpenSSL command
line tooling installed:

```sh
JOBS=4 ./evaluation/PortableTLS/run.sh
```

The script compiles the existing vendored C sources, links a C++11
program, creates disposable local test certificates with the OpenSSL
**CLI** and runs the probe three times. The probe itself does not link
OpenSSL, examine public network traffic or require a network listener.
It deliberately fragments and bounds an in-memory transport, exercises
WANT_READ/WANT_WRITE, checks hostname and certificate chain, and rejects
wrong hostname, untrusted CA and incompatible protocol versions. No
credentials or private keys are persisted in the repository. The AES-GCM
probe checks the published zero-key/zero-IV known-answer and rejects a
modified authentication tag; RSA/ECDSA checks reject a modified message.

Results on Debian glibc 2.41 x86_64, GCC/G++ 14.2.0, vendored Mbed TLS
3.6.7, base WindAOT commit `a0255aaede0d9494239aa0cfd78dfc207c0e65f1`:

| Native test | Result (3 runs) |
| --- | --- |
| TLS 1.2 RSA certificate | PASS |
| TLS 1.3 ECDSA certificate | PASS |
| ALPN h2, 131,073 bytes bidirectional, orderly close, nonblocking flow per positive case | PASS |
| Wrong hostname, unknown CA, incompatible protocol | Rejected as expected |
| RSA and ECDSA sign/verify with mutated input | PASS, invalid signatures rejected |
| AES-128-GCM known-answer, invalid tag | PASS |

Static vendor archive: 2,036,648 bytes (not the linked payload size).
Stripped native test executable: 633,600 bytes (618.75 KiB). ELF
`DT_NEEDED`: libstdc++.so.6, libgcc_s.so.1, libc.so.6. No libssl.so or
libcrypto.so. These numbers are for the probe, **not** a published WindAOT
application, Windows/Android package, or performance comparison.
Older OS and other architectures are unverified.

## Design direction

Native primitives are available but the .NET PAL is the hard part, not
implementing the protocol. Avoid a name-only substitution of
`libSystem.Security.Cryptography.Native.OpenSsl` or mixing its existing
opaque handles with a third-party provider. Preserve .NET's real BCL IL
and define provider selection at target configuration / generated import
manifest level, not per app or per invocation.

1. Inventory reachable native imports from managed probes (digest,
   AES-GCM/AES-CBC, RSA, ECDSA, X509Chain, SslStream client and server,
   HTTPS) on the pinned framework. Design typed object ownership and
   lifetime for each family. Treat handle graphs as inseparable.
2. Add an explicit experimental provider with a complete, versioned
   allowlist of implemented imports. Deny unimplemented imports during
   generation/configuration with a clear diagnostic; no silent success,
   fake cryptographic error, mixed provider handles or certificate bypass.
   Existing default OpenSSL and portable digest behavior stay unchanged.
3. Implement and compare each crypto family against the original framework
   with known answers, error codes, malformed input, key import/export,
   concurrent lifetime and disposal validation. Use X.509 chain and trust
   semantics, hostname validation, time/entropy sources, and supported
   signature algorithms appropriate to each OS. Mbed TLS native handles
   cannot be exposed as OpenSSL handles directly.
4. Implement the SslStream-specific PAL contract: memory BIO-like
   asynchronous byte flow, TLS error mapping, SNI/ALPN, handshake
   states, negotiated protocol/cipher, certificate callbacks and
   verification, mutual TLS, session lifetime, shutdown and
   cancellation. Compare against CoreCLR with external TLS peers as
   well as intra-library tests. An OpenSSL-free HttpClient via curl
   does not validate these contracts.
5. Only advertise old-system compatibility after auditing all OS and
   loader imports, the actual NDK/CRT baseline, and testing on that
   OS. Fail safely when the OS cannot supply cryptographic entropy or
   trust roots. Requiring certificate verification remains mandatory;
   package an explicitly maintained trust store only with defined
   update and revocation behavior. Do not weaken security to reach an
   older deployment target.

The first native feasibility step deliberately has no CMake provider switch.
Incremental integration should add that switch only once all imports for
at least one useful managed API group have a real replacement and end-to-end
tests. Unsupported use must fail at build time rather than silently fall back
to an incompatible or insecure implementation. The present branch is useful
as reference evidence for that work.

## Version-pinned ABI inventory

The upstream reference was [dotnet/runtime ee358105](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/System.Security.Cryptography.Native);
this is the same 11.0.1 source snapshot used by the historical Android pack
experiments. With a local checkout of that commit:

```sh
python3 evaluation/PortableTLS/audit.py \
  /path/to/dotnet/runtime/src/native/libs/System.Security.Cryptography.Native
```

The audit counts **unique registered names**, not the subset reached by any
given application and not implemented semantics:

| Scope | Registered names |
| --- | ---: |
| Entire OpenSSL PAL (`entrypoints.c`) | 408 |
| Match current portable digest source definitions | 34 |
| No corresponding definition in the current portable digest source | 374 |
| `pal_ssl.h` | 80 |
| `pal_bio.h` | 13 |
| `pal_evp_cipher.h` | 50 |
| `pal_x509.h` | 53 |
| `pal_evp_pkey.h` | 16 |
| `pal_evp_pkey_rsa.h` | 6 |

Even 34 name matches overstate supported semantics: the existing SHA-3/
SHAKE selectors return unsupported, and the error surface is limited. Not
all 374 names absent from the portable provider need immediate replacement
for ordinary apps, especially provider-specific key loading, post-quantum
algorithms, optional debug and deprecated facilities. Classify imports
by the actual generated manifest, not by guessing which features an
application uses.

For direct SslStream, the 11.0.1 PAL also includes managed-span BIO
read/write windows, a heap spill buffer with preservation of pending
output, socket replay, deferred server selection, session caching and
certificate verification callbacks. The in-memory Mbed TLS probe above
proves that a nonblocking transport is possible, not that these contracts
are already fulfilled. The provider must preserve their ownership and
lifetime rules rather than just translate `SSL_read` to
`mbedtls_ssl_read`. Source: [pal_bio.h](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/System.Security.Cryptography.Native/pal_bio.h),
[pal_ssl.h](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/System.Security.Cryptography.Native/pal_ssl.h).

## Experimental configurable Linux provider

Select `--crypto-backend auto|openssl|portable|disabled` or the MSBuild
property `WindAOTCryptoBackend`. `mbedtls` is an alias for `portable`.
Explicit modes currently require Linux. A WindAOT project pins the provider
during IL reachability. Re-export for a new provider, then configure a new
native build directory. CMake rejects a mismatched backend or prebuilt runtime.

| Mode | Semantics |
| --- | --- |
| AUTO | Existing selection, including the static NativeAOT OpenSSL PAL where needed; does not change defaults. |
| OPENSSL | Original Linux BCL OpenSSL ABI. Locate the target-framework-matched `libSystem.Security.Cryptography.Native.OpenSsl.so` only on first crypto use; it is not a startup dependency. |
| PORTABLE | Existing independent digest/HMAC/RNG surface, with unkeyed EVP digest operations using vendored Mbed TLS. HTTP/HTTPS uses the existing curl/Mbed TLS path. Nonimplemented native calls throw a managed platform-not-supported exception rather than requesting OpenSSL. |
| DISABLED | Disallow the platform cryptography imports, and build the portable HTTP transport without TLS support. HTTPS requests/redirects fail, not silently downgraded. |

For OPENSSL, deploy `libSystem.Security.Cryptography.Native.OpenSsl.so`
beside the executable when the application needs it. The compiler records
`runtimePack.openSslLibrarySha256` in the manifest and binds it into the
runtime. Locked packs use the matching CoreCLR package file. External packs
must provide and declare their own library. The Linux loader checks the
app-local regular file before loading it via the same descriptor in
`/proc/self/fd`. It does not probe a host SDK or the library search path.
It then checks `CryptoNative_OpenSslAvailable`. Missing or mismatched PALs
and unusable system OpenSSL result in a catchable exception on crypto use.
The explicit portable HTTP transport under OPENSSL is HTTP-only.

The portable support set is derived from the actual provider's exported names.
The emitter guards missing entry points at call time. See the bounded algorithm
and X.509 inspection results below. Direct SslStream remains unsupported.
Explicit DISABLED is a framework platform-provider
policy, not a sandbox that can prohibit arbitrary managed or user-supplied
implementations of cryptography. Core runtime entropy for noncryptographic
seeding, storage/checksums and OS networking are not redefined. A malformed
or incompatible official PAL/OpenSSL version remains outside the verified
case: Microsoft's shim can abort for missing required symbols after opening
an unsupported libssl, so do not advertise it as universally safe on every
OpenSSL version without further compatibility testing.

Test using `evaluation/PortableTLS/Managed/run-linux.sh`, supplying the
built modified WindAOT managed tool and matching .NET SDK. The script
transpiles the same managed test assembly, builds three different native
configurations, checks startup and crypto operations, and uses an isolated
fault injection process to simulate a missing OpenSSL library without
removing any host files. CMake's nondefault provider is matched against
prebuilt runtime settings; unsupported mode/platform and mixed explicit
static OpenSSL PAL are rejected early.

### Linux x64 managed execution evidence (2026-12-30)

The modified compiler was built with .NET SDK 11.0.101, then the same
.NET 11.0.1 IL was exported and built as C++11 with GCC 14.2, Release,
on Debian 13/glibc 2.41. All nineteen crypto policy executions passed:

| Mode/setup | Startup | Hash/HMAC | RNG | RSA |
| --- | --- | --- | --- | --- |
| Portable (Mbed TLS digest) | Pass | Pass | Pass | Catchable unsupported |
| Disabled | Pass | Catchable unsupported | Catchable unsupported | Catchable unsupported |
| OpenSSL, absent PAL | Pass | Catchable unsupported | Catchable unsupported | Catchable unsupported |
| OpenSSL, matching shared PAL | Confirmed by each operation | Pass | Pass | Pass |
| OpenSSL, PAL present, libssl/libcrypto unavailable (isolated process fault injection) | Pass | Catchable unsupported | Catchable unsupported | Catchable unsupported |

In every explicit mode the ELF had no required OpenSSL or crypto PAL shared
library. Unsupported calls returned through managed catch handlers and the
application continued. SHA-256 incremental current/reset plus all five hash
known-answer vectors and HMAC were checked. OpenSSL RSA sign/verify rejected
modified input. The fault simulation was confined to the test process; no host
libraries, trust store, or security configuration were modified.

A second managed `HttpClient` assembly was exported with the portable route
and compiled twice, once with Mbed TLS curl and once with TLS disabled.
All ten executions passed (two ordinary startups and eight network cases):
plain HTTP, trusted HTTPS, and HTTP-to-HTTPS redirects worked in Portable;
wrong hostname and untrusted CA were rejected. Disabled still supported plain
HTTP, rejected direct HTTPS and HTTP-to-HTTPS redirects, and did not downgrade
or accept an insecure connection. The test used an ephemeral loopback CA,
not a verification-disable flag. Both resulting ELFs lacked any mandatory
OpenSSL dependency, and curl configured with HTTPS/Mbed TLS in Portable and
HTTP only in Disabled. The reproducible fixture and test is under
`evaluation/PortableTLS/Http/`.

This is a Linux x64 prototype, not a complete replacement for the .NET OpenSSL
PAL. Direct managed SslStream, RSA/ECDSA, AEAD, and certificate APIs in Portable
are still separate work. The explicit OpenSSL mode's Framework HttpClient route
has not been verified by this loopback experiment.


### Symmetric PAL checkpoint

The explicit Portable backend now contains the Mbed TLS symmetric adapter
for AES ECB/CBC/CFB, GCM, CCM, key wrapping and ChaCha20Poly1305. The
first managed C++11 run confirmed AES classic modes (including streaming
and reuse), GCM and KW/KWP against original .NET; direct native vectors
confirmed authentication rejection. The expanded positive CCM and ChaCha
managed regression was interrupted by cloud environment reset and is
pending. Ambiguous CCM empty-span decryption fails closed, so some valid
zero-length calls remain unsupported. See `evaluation/PortableTLS/Aes/README.md`.

### RSA PAL checkpoint

A separate Portable-only key adapter introduces Mbed TLS RSA operations and
provider-owned key handles, with PKCS#1/PSS signing, PKCS#1/OAEP encryption
and DER SPKI/PKCS#8 import/export. Strict C++11 compilation and 24 native
boundary checks passed before the cloud reset, as did the original CoreCLR
baseline and WindAOT export. The managed native build and cross-provider
fixture exchange remain to be rerun; the previous 19-case policy report
reflects the preceding digest-only implementation. See the recovery checkpoint
under `evaluation/PortableTLS/PublicKey/`.

### Named-curve EC PAL checkpoint

Portable's public-key PAL now adds P-256/P-384/P-521 ECDSA signature and
raw ECDH agreement, named-curve parameter import/export and key encoding.
Fresh rebuilt native tests passed all 48 EC checks and all 24 RSA checks
under the combined provider. Managed CoreCLR reference tests and WindAOT
export passed; final managed interoperability remains pending after the
cloud reset. Explicit curves and other unverified public-key features
remain unsupported. See `evaluation/PortableTLS/Ec/README.md`.

### Recovered Linux x64 managed cipher and RSA regressions

After rebuilding the cloud tool, all five deterministic AES/AEAD/KW
managed reference groups matched CoreCLR byte-for-byte (72 output lines):
classic 13, GCM 19, positive CCM 31, ChaCha 7, and KW/KWP 2. The independent
CCM empty-span fail-closed guard also passed. The ELF had no mandatory
OpenSSL dependency. The 40-case RSA probe on the combined EC/RSA native
provider matched the CoreCLR result, and cross-provider PKCS#1/PSS
signature verification and OAEP encryption/decryption passed both
directions. Native 24 RSA/48 EC boundary checks also passed. All unsupported
CCM empty-span forms continue to fail closed, and this is not a complete
certificate/TLS PAL or cryptographic certification.

The final managed EC execution also passed 36/36 checks on both CoreCLR
and WindAOT. P-256, P-384 and P-521 ECDSA/ECDH, DER/P1363 signatures,
SPKI/PKCS#8 and parameter exchange, raw shared secret and SHA256 KDF all
passed. The bidirectional key/signature fixture exchange passed six
interop checks and two writes. Neither generated ELF depended on OpenSSL.
Direct SslStream and X.509 certificate PAL support remain separate work.

### X.509 inspection PAL

The explicit Portable provider now includes the bounded X.509 inspection
subset. A real original .NET 11.0.1 certificate-loading application was
exported as C++11, built and run on Linux x64. All 17 CoreCLR checks matched
(including DER/PEM, thumbprint, names, dates, serial, extensions, algorithms,
independent duplicate lifetime and verification with the certificate
public key). Malformed DER and a corrupted signature were rejected in
separate negative executions. Native rechecks passed 27 X.509, 24 RSA
and 48 EC cases. ELF DT_NEEDED had no OpenSSL or OpenSSL PAL dependency.
The tested sources are enabled only when Portable is selected.

Certificate chain validation, stores, revocation, hostname/IP validation,
PKCS#7/PKCS#12 and direct SslStream remain unsupported/unverified. Certificate
inspection and verifying one supplied signature are not certificate trust.
See `evaluation/PortableTLS/X509/`.

### Provider boundary for a unified BCL

Keep the upstream [OpenSSL chain processor](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslX509ChainProcessor.cs#L1468-L1487)
and its version-dependent status mapping intact for real OpenSSL. Its static
initializer calls `GetVersionLookup`, which needs a genuine version from
`SafeEvpPKeyHandle.OpenSslVersion`. Zero in the current portable key adapter
denotes absence of OpenSSL. Never synthesize a supported version or map
foreign status codes as OpenSSL errors.

[Managed provider selection](../src/WindAOT.IL/Targets/CryptoProvider.cs)
routes chain construction and streaming authentication independently.
Portable primitives alone and explicit DISABLED reject managed chain building
and TLS authentication. Selecting `--tls-provider mbedtls` uses the runtime
PAL through a verified managed overlay with explicit policy checks.
Upstream OpenSSL dispatch still reaches the genuine version mapping.
See the [static checks](../evaluation/RuntimePacks/check_crypto.py) and
[native negative probe](../evaluation/BclPalPolicy/Program.cs). Each provider must own its
handles, lifetime rules, trust sources, error mapping and supported policies.
Reject unsupported requests explicitly. A full path must preserve system
and explicit trust, disallowed certificates, validation time, intermediate
and per-element constraints, EKU and revocation policy. TLS must additionally
enforce peer identity, including DNS and IP checks. No backend may silently
change a requested policy, retry through a different provider, or downgrade
transport on failure.

The stack, store and context prototypes remain confined to
[`evaluation/PortableTLS/Chain`](../evaluation/PortableTLS/Chain/README.md).
They are excluded from production symbol discovery. Admission requires real
managed chain and TLS tests covering both successful and rejected cases.
The portable HttpClient transport uses curl with Mbed TLS independently.
