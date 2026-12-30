# Explicit-root context ownership experiment

This is an evaluation contract only. The namespace chain_eval and opaque
Store/Context types are deliberately distinct from the OpenSSL-compatible
CryptoNative_X509_STORE ABI. The experiment is not compiled into WindAOT.

- Store owns a copy of an explicitly supplied nonempty certificate stack.
  Context owns another copy of roots, a copy of extras and its own reference
  to the leaf. Destruction of the original certificates, stack and store
  does not invalidate a context. Path elements from the verified path are
  retained independently and can outlive the context.
- For valid policy, Mbed TLS 3.6.7 verifies signature/path/time using its
  default profile at the host's current clock. The callback only collects
  path depth, actual certificate data and original flags; it never clears
  flags or converts errors to success. Acceptance additionally requires
  zero flags, successful library status, complete collected path and that
  its final certificate matches an explicitly supplied, self-issued CA
  trust anchor. The selected anchor's self-signature is also explicitly
  verified using Mbed TLS digest/signature APIs, matching the stock Linux
  CHECK_SS_SIGNATURE requirement in the tested case. The explicit trust list may contain more than one root;
  unrelated extras remain untrusted.
- Result states are Accepted, Rejected, Unsupported and Error. Raw Mbed
  TLS verification flags are NOT OpenSSL or managed X509ChainStatus values.
  Unsupported/Error uses a sentinel; no false success is returned.
- The admitted policy is only explicit roots, current host time, explicit
  NoCheck revocation, downloads disabled, no requested application or
  certificate policy and strict flags. Any other policy returns Unsupported
  before verification. Unknown/non-admitted certificate extensions are
  also Unsupported; only SKI, KU, SAN, BasicConstraints, AKI and EKU are
  admitted. SAN is not asserted as a hostname, nor is a purpose asserted
  for EKU. The prior independent verifier exercise has a separate bounded
  server identity check; this experiment does not combine them.
- The contract bounds cert DER to 1 MiB each, each stack to 64 entries and
  the collected path to 16 elements. A Context is meant to be used
  serially by its caller, as with X509Chain; it is not a concurrent object.

Run run-context.sh with a new absolute scratch path. It uses the existing
test-only fixture generator, GCC/G++, and the vendored Mbed TLS sources.
The test generator uses the system OpenSSL CLI exclusively for independent
local certificates; the compiled verifier links no OpenSSL library.

A separate verification-clock experiment now verifies actual caller instants
with a fixed compile-time clock hook and isolated thread-local scopes.
Six validity boundaries agree with independent OpenSSL; at exact notAfter,
Mbed TLS emits no error but OpenSSL rejects, so the time experiment adds an
additional explicit rejection (never clearing library flags). It is not wired
into this Context's host-current-time contract or the production provider.
Stock CoreCLR time-policy comparison remains pending.

Production integration still requires genuine platform trust/Disallowed and
user PFX store semantics, exact caller policy and verification instant,
downloads/revocation behavior, and reliable OpenSSL-style per-element status,
callbacks and chain rebuilding. These are deliberately not inferred from
the current evaluation's positive results.
