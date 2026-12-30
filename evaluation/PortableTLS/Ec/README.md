# Mbed TLS ECDSA/ECDH PAL checkpoint

The Portable public-key PAL extends RSA with named curve P-256, P-384 and
P-521 generation and import, parameters and key format handling, DER ECDSA
sign/verify, and raw ECDH shared-secret derivation, using Mbed TLS 3.6.7.
Explicit curves and other unsupported curves/operations are not advertised
as complete. No OpenSSL version is spoofed or key handles shared.

The latest recovered implementation passed a fresh GCC C++11 strict build,
48 native EC boundary tests (including malformed key/signature rejection)
and all 24 RSA native boundary tests with the combined implementation.
The original .NET 11.0.1 EC baseline passed 36 checks and WindAOT export
succeeded before the cloud reset. The final managed build and bidirectional
CoreCLR interoperability run were interrupted and remain pending.

Run `DOTNET=/path/to/dotnet WINDAOT_DLL=/path/to/windaot.dll ./run-linux.sh /absolute/new/work`
with a tool built from this corresponding revision.
