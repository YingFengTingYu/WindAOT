# Proposed provider-neutral certificate-chain boundary (not production API)

WindAOT's Windows-side BCL owner should dispatch actual stock X509Chain requests before any OpenSSL version-specific logic. This proposal does not alter its managed BCL or enable a Portable provider.

## Request and result

- Input owns leaf DER and extra certificate DER, one immutable trust snapshot and the exact caller policy. Snapshot distinguishes explicit custom roots from system/user acquisition; separate trusted anchors, intermediate candidates and disallowed records. Include provenance/generation and complete/unsupported/error state. Unreadable/malformed/unsupported store sources cannot be represented as a successful empty snapshot. Production must implement both user and system stores, dedup/invalidation and caller custom-trust semantics, not substitute defaults or an empty trust store.
- Explicit policy fields include requested purpose/EKU (and certificate-policy OIDs), verification flags, verification time, revocation mode/scope, download enabled/disabled and timeout, plus trust mode and chain inputs. An unknown or missing field is unsupported, not defaulted to a weaker policy. The caller supplies complete policy; assertion of actual trust anchor selection stays outside raw certificate parsing.
- Backend returns a tagged result: verified, rejected, unsupported, error. Only verified means verified; provider-specific diagnostics separate from semantic result. For completed validation return actual selected DER chain (leaf first) and per-element status. Map only distinguishable failures to exact managed codes; don't turn ambiguous trust failures into suppressible UntrustedRoot. Incomplete capture, unknown errors, invalid handles or empty result never mean verified. Never synthesize a certificate path or success.
- Context owns copies/references of input handles and result records; release independently. Cancellation and concurrency must not change caller policy. Expose no Mbed/OpenSSL structures in managed API. Expose native diagnostic code separately, never spoof OpenSSL version.
- Managed X509Chain verification flags and callbacks, if supported by a future production provider, must use the actual result and exact stock semantics; no blanket fallback success or default verification bypass on unsupported flags.

## What already passed independently

Explicit trusted roots + extra certs, root self-signature closure, native stack/context ownership and rejection under wrong root, missing issuer, signature, invalid dates and basic constraints. Read-only public CA inventory tested stock Root/CA classification, but user PFX/disallowed acquisition and normalized names remain unresolved. Caller-requested VerificationTime tested independent clock build and stock .NET boundary semantics, not integrated into production. Native strict root self-signature is deliberately stricter than stock default explicit anchor policy, documented difference.

None of these tests prove complete stock X509Chain, revocation, policy mapping, system/user trust, certificate downloads, or SslStream. Keep those entry points disabled until their exact supported policy, real BCL dispatch, native and stock positive and negative comparisons are proven. X509 chain classifier must never promote intermediate or unknown policy data to trusted anchor.

## TLS boundary

New independent evaluation in PortableTLS/TLS demonstrates actual authenticated client session on Mbed TLS. Native interface: configure exact identity, trust roots, version selector, explicit policy and neutral transport; drive handshake/read/write/close, preserving pending transport state; receive authenticated progress/clean close/failure, opaque native diagnostics. Real managed SslStream adapter must map all caller options including client/server role, client certificate selection, system/custom trust, ALPN, identity type, protocols, revocation/downloads, cipher restrictions, cancellation and callback policy BEFORE admission. Unsupported policy must be rejected rather than silently changed. Do not use the fixture-only SslStream contract as a general-purpose substitute.
