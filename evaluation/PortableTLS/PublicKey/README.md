# Mbed TLS public-key PAL: RSA checkpoint

The explicit Portable provider now supports the original .NET Linux RSA
PAL contract for generation, PKCS#1 v1.5 and PSS signatures, PKCS#1 v1.5
and OAEP encryption/decryption, and unencrypted SPKI/PKCS#8 import/export.
Key storage, generation and mathematical operations are implemented by
vendored Mbed TLS 3.6.7 with operating-system cryptographic entropy. Opaque
key handles belong exclusively to Portable. The version probe returns 0
because this provider is not OpenSSL.

Verification: GCC C++11 strict compilation and 24 native RSA boundary
tests passed, including the combined named-curve EC implementation. After
the cloud reset, the recovered compiler was rebuilt, the original .NET
11.0.1 Linux x64 IL exported a second time, and the complete Release C++11
native executable linked. The same 40 checks passed on both CoreCLR and
WindAOT, including malformed SPKI/PKCS#8 rejection, verification rejection,
public-only restrictions and all tested OAEP variants. Cross-provider
fixture exchange passed in both directions: a PKCS#1 signature, PSS
signature, and OAEP ciphertext produced by each provider were accepted by
the other. No OpenSSL or crypto PAL DT_NEEDED dependency was present.
The latest combined adapter was used for this regression. This is a
verified Linux x64 subset, not a full .NET security-library compatibility
claim or security certification.

Run `DOTNET=/path/to/dotnet WINDAOT_DLL=/path/to/windaot.dll ./run-linux.sh /absolute/new/work`
with the tool built from the corresponding revision. The script tests both
providers and cross-provider key, ciphertext and signature interoperability.
