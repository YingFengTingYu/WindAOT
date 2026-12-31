"""End-to-end independent producer, relocation, dependency and ABI checks."""
import argparse
from copy import deepcopy
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess

from check import flags, digest, require


def inventory(files):
    hasher = hashlib.sha256()
    for name, value in sorted(files.items()):
        hasher.update(name.encode() + b"\0" + bytes.fromhex(value))
    return hasher.hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("tool", "producer", "input", "source", "official", "out"):
        parser.add_argument("--" + option, type=Path, required=True)
    parser.add_argument("--openssl-pal", type=Path, help="Optional linux-x64 runtime libSystem.Security.Cryptography.Native.OpenSsl.so")
    args = parser.parse_args()
    out = args.out.resolve()
    out.mkdir(parents=True)
    tool = args.tool.resolve(strict=True)
    app = args.input.resolve(strict=True)
    command = (["dotnet", tool] if tool.suffix == ".dll" else [tool]) + [
        app, "--check", "--invariant-globalization", "true", "--predefined-cultures-only", "true"]
    producer = ["dotnet", args.producer.resolve(strict=True)]
    env = dict(os.environ, NUGET_PACKAGES=str(out / "empty-cache"))

    def run(name, argv, reject=None):
        log = out / (name + ".log")
        with log.open("xb") as stream:
            result = subprocess.run(argv, cwd=out, env=env, timeout=180, stdout=stream, stderr=subprocess.STDOUT)
        text = log.read_text(encoding="utf-8", errors="replace")
        ok = result.returncode == 0 if reject is None else result.returncode == 2 and reject.lower() in text.lower()
        require(ok, f"Unexpected result {result.returncode} for {name}: {text[-700:]}")
        print("PASS", name, flush=True)

    first = out / "stage"
    root = out / "moved external pack"
    manifest = root / "windaot-runtime.json"
    apple = ("ios-arm64", "iossimulator-arm64")
    targets = ("win-x64", "linux-x64", "android-arm64", "linux-arm", *apple)
    run("stage", [*producer, "stage", args.source.resolve(strict=True), first, *targets])
    # A different label on a project-built, delay-signed fixture changes both
    # the actual CoreLib product identity and the aggregate IL digest.
    core = "System.Private.CoreLib.dll"
    file = first / "targets/win-x64/managed" / core
    before = digest(file)
    content = file.read_bytes()
    require(b"11.0.1-windaot.coreclr.win-x64" in content, "Need WindAOT source-built CoreLib")
    file.write_bytes(content.replace(b"11.0.1-windaot.coreclr.win-x64", b"11.0.1-example.coreclr.win-x64"))
    require(before != digest(file), "Expected a genuinely different external implementation")
    run("seal", [*producer, "seal", first, "example.abi", "11.0.1"])
    first.rename(root)
    run("relocate", [*producer, "verify", root])

    def convert(name, rid, directory=root, extra=()):
        report = out / name
        run(name, [*command, *flags(rid), "--external-runtime-pack", directory, "--report", report, *extra])
        summary = json.loads((report / "summary.json").read_bytes())
        pack = summary["runtimePack"]
        require(summary["passedStaticAnalysis"] and pack["origin"] == "external" and pack["rid"] == rid and
                "runtimeCommit" not in pack and pack["manifestSha256"].lower() == digest(directory / manifest.name) and
                pack["coreLibSha256"].lower() == digest(directory / "targets" / rid / "managed" / core),
                f"Incorrect external provenance for {rid}")
        return pack

    for rid in targets:
        pack = convert("custom-" + rid, rid)
        if rid == "win-x64":
            require(pack["version"] == "11.0.1-example.coreclr.win-x64" and pack["source"] == "example.abi",
                    "Expected the external product identity to survive ILDiet")

    raw = out / "vendor"
    run("official-stage", [*producer, "stage", args.official.resolve(strict=True), raw, "linux-x64", *apple])
    if args.openssl_pal:
        dynamic = raw / "targets/linux-x64/native/libSystem.Security.Cryptography.Native.OpenSsl.so"
        shutil.copyfile(args.openssl_pal, dynamic)
    run("official-seal", [*producer, "seal", raw, "example.vendor", "11.0.1"])
    convert("official-linux-x64", "linux-x64", raw)
    # arm64 device and simulator images have the same CPU and Darwin
    # ReadyToRun machine code. A new digest cannot authorize swapping them.
    for label, directory, reason in (("official", raw, "cannot be used as"), ("source", root, "WindAOT.Target")):
        phone, simulator = apple
        candidate = directory / "targets" / phone
        peer = directory / "targets" / simulator
        catalogue = directory / manifest.name
        saved = catalogue.read_bytes()
        verify = [*producer, "verify", directory]
        for file, expected in ((candidate / "managed" / core, reason),
                               (candidate / "native/libSystem.Native.a", "Mach-O ABI")):
            data = file.read_bytes()
            try:
                shutil.copyfile(peer / file.relative_to(candidate), file)
                updated = json.loads(saved)
                entry = updated["targets"][phone]
                if file.name == core:
                    rows = {f.name: digest(f) for f in file.parent.glob("*.dll")}
                    entry.update(coreLibSha256=rows[core], managedSha256=inventory(rows),
                                 implementationVersion=updated["targets"][simulator]["implementationVersion"])
                else:
                    entry["native"][file.name] = digest(file)
                catalogue.write_text(json.dumps(updated), encoding="utf-8")
                run(f"{label}-wrong-apple-{file.parent.name}-resealed", verify, expected)
            finally:
                file.write_bytes(data)
                catalogue.write_bytes(saved)
        run(label + "-apple-restored", verify)
    # A declared and correctly hashed System.Native archive can still depend
    # on minipal. A vendor omitting it must supply a self-contained archive.
    companion = root / "targets/ios-arm64/native/libaotminipal.a"
    saved = manifest.read_bytes()
    content = companion.read_bytes()
    try:
        changed = json.loads(saved)
        entry = changed["targets"]["ios-arm64"]
        companion.unlink()
        del entry["native"][companion.name]
        entry["capabilities"].remove("minipal")
        manifest.write_text(json.dumps(changed), encoding="utf-8")
        run("missing-apple-minipal", [*command, *flags("ios-arm64"), "--external-runtime-pack", root],
            "Supply a matching libaotminipal.a")
    finally:
        companion.write_bytes(content)
        manifest.write_bytes(saved)
    if args.openssl_pal:
        selected = convert("vendor-openssl", "linux-x64", raw, ("--crypto-backend", "openssl"))
        require(selected["openSslLibrarySha256"] == digest(dynamic), "Wrong dynamic provider identity")
        vendor = raw / manifest.name
        prior, library = vendor.read_bytes(), dynamic.read_bytes()
        try:
            dynamic.write_bytes(library[:18] + b"\xb7\x00" + library[20:])
            changed = json.loads(prior)
            changed["targets"]["linux-x64"]["native"][dynamic.name] = digest(dynamic)
            vendor.write_text(json.dumps(changed), encoding="utf-8")
            run("dynamic-wrong-abi-resealed", [*producer, "verify", raw], "ELF ABI")
        finally:
            dynamic.write_bytes(library)
            vendor.write_bytes(prior)
    win = [*command, *flags("win-x64")]
    external = [*win, "--external-runtime-pack", root]
    run("wrong-mode", [*win, "--runtime-pack", root], "locked")
    run("untrusted-default", [*win, "--external-runtime-pack", args.source.resolve()], "external-v1")
    run("duplicate", [*external, "--runtime-pack", args.source.resolve()], "exactly one")
    run("missing-target", [*command, *flags("win-x86"), "--external-runtime-pack", root], "no target")
    run("missing-manifest", [*win, "--external-runtime-pack", out / "missing"], "requires")
    run("no-dynamic-openssl", [*command, *flags("linux-x64"), "--external-runtime-pack", root,
                               "--crypto-backend", "openssl"], "dynamic OpenSSL PAL")
    run("no-locked-openssl", [*command, *flags("linux-ppc64"), "--runtime-pack", args.source.resolve(),
                              "--crypto-backend", "openssl"], "dynamic OpenSSL PAL")
    original = manifest.read_bytes()
    doc = json.loads(original)
    managed = root / "targets/win-x64/managed"
    rows = {f.name: digest(f) for f in managed.glob("*.dll")}

    def reject(name, update, expected, cmd=external):
        changed = deepcopy(doc)
        update(changed)
        manifest.write_text(json.dumps(changed), encoding="utf-8")
        try:
            run(name, cmd, expected)
        finally:
            manifest.write_bytes(original)

    reject("different-contract", lambda d: d.update(contract="unknown"), "external-v1")
    reject("different-version", lambda d: d.update(version="11.0.99"), "version")
    reject("bad-label", lambda d: d["targets"]["win-x64"].update(implementationVersion="11.0.1-unexpected/dir"),
           "version")
    for key, bad in (("cpu", "arm64"), ("cLongBits", 64), ("dataModel", "LP64"), ("pointerBits", 32),
                     ("byteOrder", "big"), ("nFloatBits", 32), ("coreLibIdentity", "foreign")):
        reject("wrong-" + key, lambda d: d["targets"]["win-x64"].update({key: bad}), "mismatch")
    reject("unknown-capability", lambda d: d["targets"]["win-x64"].update(capabilities=["unverified"]), "capabilities")

    dependency = managed / "System.Collections.dll"
    backup = out / "held-dependency"
    dependency.rename(backup)
    try:
        run("missing-dll", external, "inventory")
        partial = inventory({k: v for k, v in rows.items() if k != dependency.name})
        reject("missing-dependency-resealed", lambda d: d["targets"]["win-x64"].update(managedSha256=partial),
               "lacks dependency")
    finally:
        backup.rename(dependency)

    local = managed / core
    prior = local.read_bytes()
    try:
        shutil.copyfile(root / "targets/linux-x64/managed" / core, local)
        foreign = digest(local)
        def substitute(d):
            d["targets"]["win-x64"].update(managedSha256=inventory({**rows, core: foreign}), coreLibSha256=foreign,
                                           implementationVersion=d["targets"]["linux-x64"]["implementationVersion"])
        reject("wrong-os-resealed", substitute, "CoreLib IL")
    finally:
        local.write_bytes(prior)

    pal = root / "targets/linux-x64/native/libSystem.Native.a"
    prior = pal.read_bytes()
    try:
        replacement = args.source / "targets/linux-arm64/native" / pal.name
        shutil.copyfile(replacement, pal)
        def substitute_pal(d):
            d["targets"]["linux-x64"]["native"][pal.name] = digest(pal)
        linux = [*command, *flags("linux-x64"), "--external-runtime-pack", root]
        run("wrong-pal", linux, "digest")
        reject("wrong-pal-resealed", substitute_pal, "ELF ABI", linux)
    finally:
        pal.write_bytes(prior)

    # Keep EM_ARM, endianness and word size intact. Only the last archive
    # member claims a conflicting soft-float ABI. Refresh the manifest too.
    pal = root / "targets/linux-arm/native/libSystem.Native.a"
    prior = pal.read_bytes()
    try:
        member = prior.rindex(b"\x7fELF\x01\x01\x01")
        require(prior[member + 16:member + 20] == b"\x01\x00\x28\x00", "Expected a relocatable ARM object")
        modified = bytearray(prior)
        modified[member + 36:member + 40] = (0x05000200).to_bytes(4, "little")
        pal.write_bytes(modified)
        reject("wrong-arm-calling-convention-resealed",
               lambda d: d["targets"]["linux-arm"]["native"].update({pal.name: digest(pal)}),
               "ELF ABI", [*command, *flags("linux-arm"), "--external-runtime-pack", root])
    finally:
        pal.write_bytes(prior)
    run("restored", [*producer, "verify", root])


if __name__ == "__main__":
    main()
