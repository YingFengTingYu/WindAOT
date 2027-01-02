# XP desktop Mbed TLS checks

The optional `--tls-provider mbedtls` build uses CryptoAPI for system
randomness on 5.1 and 5.2, through Mbed TLS's alternate entropy callback.
The X509 common-name parser uses the library's own IPv4 and IPv6 parser.
This configuration avoids the Windows platform poller's BCryptGenRandom
and the MSVC path's dependency on inet_pton. It leaves the vendored
files and the default Windows TLS selection unchanged. The bundled
libcurl transport still requires Vista or later.

In the matching XP developer shell, export and build the
[managed probe](../../PortableTLS/Managed/README.md) with the normal
portable Windows pack, `--target x86 --min-os 5.1` or
`--target x64 --min-os 5.2`, `--tls-provider mbedtls` and
`--invariant-globalization true`. Use the static CRT. Point the native
test at that specific archive.

```powershell
& evaluation/WindowsLegacy/MbedTls/Check.ps1 -Arch x86 `
    -Archive "$build/native/runtime/dn2cpp_mbedtls.lib" -Out "$out/entropy-x86"
```

The driver retains compilation, link, import and host execution logs
separately. Check the PE against the [guest catalogs](../Audit/README.md).
Run `LegacyMbedTls.exe` in each matching guest. Require exit zero and
both output markers. This exercises the real callback, a separate copy
with a forced random-source failure and release counter, the Mbed TLS
entropy collector and valid and invalid IP literals. No random bytes
are logged.

For managed checks keep the fixture keys on the build machine. Only
the public `.der` files are needed for `Probe.exe certs portable chain`
and `Probe.exe certs portable policy` on the guest. Check both exits
and the complete fixture results with `DN2CPP_GC_INCREMENTAL` set to
`0` and `1`. Run the actual `SslStream` wire tests separately as
described in the managed probe instructions. A successful chain check
does not exercise the handshake or establish Windows Schannel support.
