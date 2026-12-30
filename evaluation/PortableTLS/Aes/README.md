# Portable AES and AEAD PAL prototype

This adapter uses vendored Mbed TLS 3.6.7 to translate the original .NET
11.0.1 Linux BCL OpenSSL PAL calls. The underlying primitive implementation
is not home-grown. The initial coverage is AES-128/192/256 ECB, CBC, CFB8,
CFB128, GCM, CCM and key wrap (KW/KWP), and ChaCha20Poly1305. The adaptation
uses opaque context/selector handles; the managed BCL performs block padding,
therefore the native nonzero-padding operation is intentionally rejected.

## Verification status (Linux x64, 2026-12-30)

GCC C++11 Release, .NET SDK 11.0.101, .NET 11.0.1 BCL and WindAOT
revision `9ca283d`. The expanded probe was exported with ILDiet, 3134
reachable methods, 8 generated units; all 258 native build targets completed.
It ran through the real managed BCL, not a synthetic native substitute.

| Test | Verification |
| --- | --- |
| Startup | Ordinary program startup succeeds |
| Classic AES | NIST AES-128 ECB/CBC/CFB8/CFB128 known-answer, 128/192/256 PKCS7 round trips, deterministic ciphertext, stream TransformBlock and transform reuse |
| GCM | NIST vector, tag corruption rejection and plaintext zeroing; 18 combinations of 3 key widths and lengths 0, 1, 15, 16, 17, 33 with AAD |
| CCM | 30 positive combinations of 3 key widths, lengths 1, 15, 16, 17, 33 and both empty and nonempty AAD; tag rejection and plaintext zeroing for each |
| ChaCha20Poly1305 | Lengths 0, 1, 15, 16, 17, 33 with AAD; tag rejection and plaintext zeroing for each |
| KW/KWP | RFC 3394/5649 known-answer cases, decrypt round trips and tampered-key rejection |
| CCM empty guard | Portable-specific default empty-span tampered tag cases rejected, including nonempty AAD; no unauthenticated success |

All six modes exited zero. The five comparable CoreCLR/WindAOT logs
matched byte-for-byte, with SHA-256 below (the sixth mode is Portable-only):

| Mode | Lines | SHA-256 |
| --- | ---: | --- |
| classic | 13 | `aedd8473a6f7b358d0e03028eaf3a539cf44d4c9f7191e74071ccc8f8694772f` |
| gcm | 19 | `ab3db441386f1bf2309c9dbc05afe7261e98590ffeb096c8a3c7df2fa83be3c5` |
| ccm | 31 | `a51eac85f6117f8b8d3a54799517d73339ae60dcfe87c53fc4f67a0993afee8f` |
| chacha | 7 | `7c739f221d496ae6dfd72600112d43667e9d14bb335194f08ea70adbcb41e5bb` |
| kw | 2 | `487c472d18275dc341dcab94ccb192212de3ca62e1dd68397c357b097415a022` |

ELF `DT_NEEDED` listed only libstdc++, libm, libgcc, libc, and the ELF
loader (no OpenSSL or .NET native OpenSSL PAL).

The separate native C++11 fixture passed strict `-Wall -Wextra -Werror`
compilation, NIST GCM ciphertext/tag, valid and tampered decrypt, empty
GCM with modified AAD rejection, CCM positive 17-byte message with AAD,
altered-AAD rejection, non-null zero-length CCM decrypt and tampered tag,
and ambiguous empty CCM rejection. The same fixture passed address and
undefined-behavior sanitizer checks of the adapter (Mbed library itself
not instrumented, LeakSanitizer unavailable in the environment). Separate
direct native comparisons also matched all 30 positive CCM and 6 ChaCha
managed reference outputs. These are targeted tests, not a cryptographic
security certification or full platform/algorithm compatibility claim.

## CCM empty-span restriction

The original BCL's CCM PAL overloads have an ambiguous empty-span calling
convention. Portable deliberately fails closed rather than accepting a
message whose authentication cannot be established. Some legitimate
zero-byte decrypts may therefore fail until a separate PAL boundary is
introduced. Non-null zero-length buffers without AAD work in the directly
tested path. Positive-size CCM and GCM are not affected by this restriction.
No silent plaintext fallback is permitted.

Re-run the entire comparison with the rebuilt .NET 11 WindAOT tool:
`DOTNET=/path/to/dotnet WINDAOT_DLL=/path/to/windaot.dll ./run-linux.sh /absolute/new/work`.
