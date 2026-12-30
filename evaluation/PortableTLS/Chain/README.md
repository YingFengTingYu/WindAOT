# Explicit-root certificate-chain feasibility probe (not a runtime PAL)

This experiment uses the vendored Mbed TLS 3.6.7 certificate verifier, not
a new signature or path-validation algorithm. It is confined to evaluation
and not built by the normal Portable provider. It does **not** enable
.NET `X509Chain.Build`, `SslStream`, or system trust.

The native probe accepts a current-time DER leaf, at most one supplied
intermediate, and one explicitly supplied CA trust anchor. For the optional
DNS server identity test it requests the library's name verification and
checks signed TLS server key usage and the leaf serverAuth extended key
usage. This narrow experiment uses a strong/default Mbed TLS profile and
allows certificate revocation to be omitted only when the caller explicitly
requests NoCheck; required revocation returns Unsupported. There is no
verification callback that clears flags, no network retrieval, no system
trust fallback, and both a nonzero verify return and any nonzero flags fail
closed. This is a bounded test contract, not a general TLS endpoint policy;
full chain policy/EKU processing (including intermediate constraints),
arbitrary verification time, IP identity, other verification flags, CRL,
OCSP, system trust, and multiple roots/intermediates are not admitted.

## Reproducible comparison

`DOTNET=/path/to/dotnet ./run.sh /absolute/new/work` with SDK 11.0.101,
CMake, Ninja, a C++11 compiler and OpenSSL CLI for **independent test fixture
generation only**. The script creates temporary RSA roots/intermediate/leaf,
an expired leaf, a non-CA issuer, and wrong-purpose leaf, immediately removes
the fixture private keys, and never modifies the host trust store. The stock
CoreCLR reference uses `CustomRootTrust`, explicit `NoCheck`, disabled
certificate downloads, and no ignore flags. This is deliberately distinct
from the existing Portable provider's X.509 inspection tests.

## .NET integration boundary

The pinned upstream .NET 11.0.1
[ChainPal.OpenSsl.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/ChainPal.OpenSsl.cs)
and [OpenSslX509ChainProcessor.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslX509ChainProcessor.cs)
show why verification alone cannot be enabled as a drop-in PAL:

- Chain startup opens the Disallowed store and obtains system/user root,
  intermediate and personal collections even for CustomRootTrust.
  A fake empty trusted/disallowed store would not preserve that policy.
- The private PAL needs owned/borrowed certificate stacks and store/context
  lifetimes, explicit verification time, initial path search and rebuilding
  after extra certificates, and chain-element enumeration.
- The managed processor interprets OpenSSL-specific status codes, per-element
  verification flags, callback state, error depth, and verification policy.
  Mbed TLS flags are not directly ABI-compatible. A successful verification
  without correct error reporting would be wrong.
- Certificate downloads, revocation, application/certificate policy,
  hostname/IP identity and platform trust stores have distinct contracts.

The next integration step should map the exact .NET boundary for
explicitly admitted policies, retain original managed policy processing where
possible, and fail at the unsupported boundary rather than pretend that
trust succeeded. A real generated WindAOT application exercising
`X509Chain.Build` under both trusted and untrusted configurations is required
before enabling that functionality.
