# Portable AES and AEAD PAL prototype

This adapter uses vendored Mbed TLS 3.6.7 to translate the original .NET
11.0.1 Linux BCL OpenSSL PAL calls. The underlying primitive implementation
is not home-grown. The initial coverage is AES-128/192/256 ECB, CBC, CFB8,
CFB128, GCM, CCM and key wrap (KW/KWP), and ChaCha20Poly1305. The adaptation
uses opaque context/selector handles; the managed BCL performs block padding,
therefore the native nonzero-padding operation is intentionally rejected.

## Verification status at first checkpoint

Linux x64/GCC C++11 Release, .NET SDK 11.0.101 and .NET 11.0.1 BCL.

- Strict native compilation with `-Wall -Wextra -Werror` passed.
- Direct native `native.cpp` passed NIST GCM ciphertext/tag, valid and
  tampered decrypt, empty GCM AAD and modified AAD rejection; CCM positive
  17-byte message with AAD, altered AAD rejection; non-null zero-length CCM
  output and its tampered-tag rejection, and ambiguous null/null decryption
  failure.
- Real C# probe exported (3107 reachable methods), generated C++ linked,
  ordinary startup passed. `classic` (13 output lines) passed NIST AES-128
  ECB/CBC/CFB8/CFB128, 128/192/256 PKCS7 round trips and deterministic
  ciphertext, stream TransformBlock and transform reuse. `gcm` (19 lines)
  passed NIST vector, tag rejection/zeroing and all 18 variable cases
  (3 key lengths x lengths 0, 1, 15, 16, 17, 33). `kw` (2 lines) passed
  RFC 3394/5649 known-answer cases and tampered-key rejection. All three
  outputs were byte-for-byte equal to CoreCLR and exited 0.
- Old managed CCM case passed its first zero-byte no-AAD case but rejected
  its first zero-byte AAD announcement during decrypt as intended below.
- Expanded probe compiled and CoreCLR baseline passed classic, GCM, positive
  CCM (30 combinations), ChaCha (6 combinations), and KW. Its WindAOT
  export succeeded (3134 methods). Cloud VM was lost before completing the
  second native build; managed positive CCM, ChaCha and default-span guard
  across WindAOT have not yet been verified. Native adapter and fixtures
  were recovered from the exact source edits; this is not a complete
  compatibility claim.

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
