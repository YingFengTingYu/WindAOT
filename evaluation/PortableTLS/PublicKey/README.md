# Mbed TLS public-key PAL: RSA checkpoint

The explicit Portable provider now supports the original .NET Linux RSA
PAL contract for generation, PKCS#1 v1.5 and PSS signatures, PKCS#1 v1.5
and OAEP encryption/decryption, and unencrypted SPKI/PKCS#8 import/export.
Key storage, generation and mathematical operations are implemented by
vendored Mbed TLS 3.6.7 with operating-system cryptographic entropy. Opaque
key handles belong exclusively to Portable. The version probe returns 0
because this provider is not OpenSSL.

Verification before cloud reset: GCC C++11 strict compile and 24 native
RSA boundary tests passed. The .NET 11.0.1 CoreCLR baseline passed 40
checks and WindAOT export succeeded; the final C++ build was interrupted
when the cloud VM reset. Source and fixtures were recovered from the exact
prior edits, but the expanded managed regression and cross-provider fixture
exchange must still be rerun. Do not interpret native tests as complete
managed compatibility. ECDSA/ECDH are separate work.

Run `DOTNET=/path/to/dotnet WINDAOT_DLL=/path/to/windaot.dll ./run-linux.sh /absolute/new/work`
with the tool built from the corresponding revision. The script tests both
providers and cross-provider key, ciphertext and signature interoperability.
