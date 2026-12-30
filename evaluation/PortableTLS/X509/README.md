# Experimental X.509 inspection PAL (not enabled)

This directory preserves a **native-tested candidate**, not an enabled runtime provider. The normal Portable build does not compile these experimental C++ units. Its existing AES, RSA, ECDSA/ECDH support is unchanged. The test script overlays the candidate into a disposable generated project only.

The candidate implements bounded DER/PEM certificate decoding/inspection with Mbed TLS 3.6.7, raw DER, certificate names/dates/serial, extension and algorithm OIDs, thumbprints and public-key extraction, plus limited memory/file BIO and ASN.1 support. It makes no claim of certificate trust. The OID bridge preserves existing named-curve behavior.

Verified: strict C++11 build, **27/27 native X.509 checks and 48/48 native EC regression checks**, and **17/17 original .NET 11.0.1 CoreCLR reference checks**. The generated WindAOT application had not completed after repeated cloud environment resets. The actual managed PAL compatibility is therefore pending. See `native-verification.txt` for the native checks.

Unsupported/unverified: certificate chain/store/CRL/OCSP and hostname/IP validation, PKCS#7/PKCS#12, name-info/SAN convenience methods, full certificate export/collection and direct SslStream. Do not enable this draft as a security boundary; trust operations must remain unavailable until independently verified, never silently accept a certificate.

To resume the local capability experiment with a tool built from the current branch, use `DOTNET=/path/to/dotnet WINDAOT_DLL=/path/to/windaot.dll ./run-linux.sh /absolute/new/work`. It builds and overlays only a disposable generated project and uses an ephemeral test certificate; it does not modify the host trust store.
