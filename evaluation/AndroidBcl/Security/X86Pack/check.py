"""Check the optional x86 pack audit, defaults and malformed asset groups."""
import argparse
from pathlib import Path
from types import SimpleNamespace
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[4] / "tools" / "Bcl"))
import pack


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--packages", type=Path, required=True, help="NuGet cache with the locked archives")
    parser.add_argument("--source", type=Path, required=True, help="Original four-ABI source bundle")
    parser.add_argument("--work", type=Path, required=True, help="New disposable directory")
    args = parser.parse_args()
    args.work.mkdir(parents=True)
    lock = pack.read(pack.LOCK)
    donor = "nativeaot." + pack.SOURCES["android"]
    candidate = {"packages": {donor: lock["packages"][donor]}}
    common = dict(packages=[args.packages], download=None, all=False, cores=args.source / "targets")
    # Older direct callers have neither switch. Recompute the approved native
    # records from the signed nupkg without using the existing file digests.
    pack.audit_x86_pals(SimpleNamespace(**common), lock, candidate)
    pack.require(candidate["packages"][pack.ANDROID_X86_PAL] == lock["packages"][pack.ANDROID_X86_PAL],
                 "Default audit did not reproduce the complete x86 entry")
    print("PASS signed x86 candidate without explicit switches")

    for label, switches, count in (
        ("none", {}, 0),
        ("icu", dict(android_x86_globalization=True), 1),
        ("crypto", dict(android_x86_crypto=True), 2),
        ("both", dict(android_x86_crypto=True, android_x86_globalization=True), 3),
    ):
        config = SimpleNamespace(**common, target=["android-x86"], out=args.work / label, **switches)
        pack.create(config, lock)
        directory = config.out / "targets/android-x86/native"
        pack.require((not directory.exists() if not count else len(list(directory.iterdir())) == count),
                     "Unexpected contents for " + label)

    def reject(label, action, reason, error=ValueError):
        try:
            action()
        except error as ex:
            if reason not in str(ex):
                raise
            print("PASS rejected", label)
            return
        raise RuntimeError("Accepted " + label)

    bad = SimpleNamespace(**common, target=["android-arm64"], out=args.work / "bad", android_x86_globalization=True)
    reject("incorrect target", lambda: pack.create(bad, lock), "require --cores and an android-x86 target")

    # Only the newly created scratch bundles are modified. Restore each
    # original file before moving to the next check.
    both = args.work / "both"
    native = both / "targets/android-x86/native"
    for name in sorted(native.iterdir()):
        original = name.read_bytes()
        try:
            name.write_bytes(b"invalid")
            reject("changed " + name.name, lambda: pack.verify(both, lock), "changed " + name.name)
            if name.name in pack.ANDROID_CRYPTO:
                name.unlink()
                reject("missing " + name.name, lambda: pack.verify(both, lock), name.name, FileNotFoundError)
        finally:
            name.write_bytes(original)
    extra = native / "unexpected.txt"
    extra.write_text("test", encoding="utf-8")
    try:
        reject("extra native file", lambda: pack.verify(both, lock), "Unexpected or missing pack entries")
    finally:
        extra.unlink()
    pack.verify(both, lock)


if __name__ == "__main__":
    main()
