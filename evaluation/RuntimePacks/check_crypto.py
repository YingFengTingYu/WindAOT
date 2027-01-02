"""Check managed provider routing and the native requirements of actual framework calls."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess

from check import require


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("tool", "producer", "source", "policy", "guard", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--openssl-pal", type=Path, help="Optional matching linux-x64 dynamic OpenSSL PAL")
    args = parser.parse_args()
    out = args.out.resolve()
    out.mkdir(parents=True)
    env = dict(os.environ, NUGET_PACKAGES=str(out / "empty-cache"))
    tool = args.tool.resolve(strict=True)
    command = ["dotnet", tool] if tool.suffix == ".dll" else [tool]
    producer = ["dotnet", args.producer.resolve(strict=True)]
    locked = args.source.resolve(strict=True)
    guard, policy = args.guard.resolve(strict=True), args.policy.resolve(strict=True)

    def run(name, argv, reject=None):
        log = out / (name + ".log")
        with log.open("xb") as stream:
            rc = subprocess.run(argv, cwd=out, stdout=stream, stderr=subprocess.STDOUT, env=env, timeout=240).returncode
        text = log.read_text(encoding="utf-8", errors="replace")
        require(rc == (2 if reject else 0) and (reject is None or reject in text), f"{name} failed ({rc})\n{text[-600:]}")
        print("PASS", name, flush=True)

    def check(name, app, backend, bundle, *, trim=False, tls=None, reject=None):
        mode = "--runtime-pack" if bundle == locked else "--external-runtime-pack"
        report = out / name
        run(name, [*command, app, "--platform", "linux", "--target", "x64", "--jobs", "2",
                   "--crypto-backend", backend, mode, bundle, "--invariant-globalization", "true",
                   *(["--tls-provider", tls] if tls else []),
                   "--check", "--report", report, *([] if trim else ["--no-ildiet"])], reject)
        if reject:
            require(not report.exists(), "Published failed report as success")
            return
        summary = json.loads((report / "summary.json").read_bytes())
        require(summary["passedStaticAnalysis"] and summary["ilDiet"] == trim, f"Wrong build policy for {name}")
        imports = (report / "linux-pal-imports.txt").read_text(encoding="utf-8").splitlines()
        require(any(s.startswith("CryptoNative_") for s in imports), f"Missing crypto calls for {name}")
        if app == guard:
            route = summary["cryptoPolicy"]
            openssl = backend == "openssl" and tls != "disabled"
            portable = tls == "mbedtls"
            disabled = backend == "disabled" or tls == "disabled"
            want = "openssl" if openssl else "mbedtls" if portable else "disabled" if disabled else "unavailable"
            require(route["chainPal"] == route["sslStreamPal"] == route["nativeTls"] == want,
                    f"Wrong provider for {name}")
            bodies = (report / "s0-bodies.tsv").read_text(encoding="utf-8")
            require(("OpenSslX509ChainProcessor\tGetVersionLookup" in bodies) == openssl and
                    ("SslStream\tProcessAuthenticationAsync" in bodies) == openssl and
                    ("DnSecurity\tWindAOT.Security.StreamPal\tAuthenticateAsClient\t" in bodies) == portable and
                    ("DnSecurity\tWindAOT.Security.ChainPal\tBuild\t" in bodies) == portable and
                    "X509Chain\tBuild" in bodies,
                    f"Unexpected managed PAL dispatch in {name}")

    # An unsupported transport must fail before looking up a Windows pack.
    for cpu, minimum in (("x86", "5.1"), ("x64", "5.2")):
        run("xp-http-" + cpu, [*command, guard, "--platform", "windows", "--target", cpu,
                               "--min-os", minimum, "--portable-http", "--check"],
            reject="--portable-http requires Windows Vista")

    for provider in ("mbedtls", "disabled", "openssl"):
        check("managed-" + provider, guard, provider, locked, trim=provider == "mbedtls")
    check("stream-mbedtls", guard, "portable", locked, trim=True, tls="mbedtls")
    check("stream-disabled", guard, "openssl", locked, tls="disabled")
    check("stream-mismatch", guard, "portable", locked, tls="openssl", reject="tls-provider")

    custom = out / "custom"
    run("stage", [*producer, "stage", locked, custom, "linux-x64"])
    native = custom / "targets/linux-x64/native"
    archive = native / "libSystem.Security.Cryptography.Native.OpenSsl.a"
    if args.openssl_pal:
        shutil.copyfile(args.openssl_pal, native / "libSystem.Security.Cryptography.Native.OpenSsl.so")

    def seal(name):
        run(name, [*producer, "seal", custom, "example.crypto", "11.0.1"])

    seal("seal")
    check("external-mbedtls", guard, "portable", custom, tls="mbedtls")
    check("static-available", policy, "auto", custom)
    if args.openssl_pal:
        check("dynamic-available", policy, "openssl", custom)
    # Rebuild the manifest after removing the static capability. The compiler
    # must not complete this valid pack from a cache or the adjacent bundle.
    (custom / "windaot-runtime.json").rename(out / "full.json")
    archive.rename(out / "held.a")
    seal("seal-subset")
    check("static-required", policy, "auto", custom, reject=archive.name)
    check("independent-portable", policy, "portable", custom)


if __name__ == "__main__":
    main()
