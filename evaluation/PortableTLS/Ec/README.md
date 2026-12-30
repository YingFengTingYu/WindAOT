# Mbed TLS ECDSA/ECDH PAL checkpoint

The Portable public-key PAL extends RSA with named curve P-256, P-384 and
P-521 generation and import, parameters and key format handling, DER ECDSA
sign/verify, and raw ECDH shared-secret derivation, using Mbed TLS 3.6.7.
Explicit curves and other unsupported curves/operations are not advertised
as complete. No OpenSSL version is spoofed or key handles shared.

The recovered implementation passed a fresh GCC C++11 strict build,
48 native EC boundary tests (including malformed key/signature rejection)
and all 24 RSA native boundary tests with the combined implementation.
After rebuilding the cloud tool, the real .NET 11.0.1 application was
exported, compiled as C++11 and executed successfully. CoreCLR and WindAOT
both passed all 36 checks: the three NIST named curves, DER/P1363 signatures,
integrity rejection, SPKI/PKCS#8 and ECParameters import/export, public-only
errors, ECDH raw agreement and SHA256 KDF. A bidirectional P-256 fixture
exchange passed six import/signature checks and two fixture writes. The
ELF had no mandatory OpenSSL or OpenSSL PAL dependency. This is not a
complete cryptographic certification or platform compatibility claim.

Run `DOTNET=/path/to/dotnet WINDAOT_DLL=/path/to/windaot.dll ./run-linux.sh /absolute/new/work`
with a tool built from this corresponding revision.
