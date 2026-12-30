"""Exercise actual target archives and the WindAOT PAL policy on native Linux x64."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile


def require(condition, message):
    if not condition:
        raise ValueError(message)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("export", type=Path, help="Linux x64 source or official bundle export")
    project = parser.parse_args().export.resolve(strict=True)
    manifest = json.loads((project / "windaot.json").read_bytes())
    pack = manifest["runtimePack"]
    require(pack["rid"] == "linux-x64" and pack["palMode"] == "bundled", "Expected a bundled linux-x64 export")
    require((project / "generated/linux-pal-imports.txt").is_file(), "Missing Linux PAL policy input")
    probe = Path(__file__).resolve().parents[1] / "LinuxPalLink"
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        (root / "native").symlink_to(project / "native", target_is_directory=True)
        shutil.copytree(project / "pal", root / "pal")
        (root / "generated").mkdir()
        imports = root / "generated/linux-pal-imports.txt"
        libraries = "SystemNative_Read\nGlobalizationNative_GetICUVersion\nCryptoNative_RsaGenerateKey\n"
        imports.write_text(libraries, encoding="utf-8")
        manifest["invariantGlobalization"] = False
        openssl = root / "pal/libSystem.Security.Cryptography.Native.OpenSsl.a"
        build = root / "build"

        def configure(name, *, failure=None, mode="AUTO", archive="", directory=""):
            (root / "windaot.json").write_text(json.dumps(manifest), encoding="utf-8")
            result = subprocess.run(["cmake", "-S", probe, "-B", build, "-G", "Ninja",
                                     f"-DWINDAOT_PROJECT={root}", "-DWINDAOT_LOCKED_LINUX_PAL=ON",
                                     f"-DDN2CPP_NATIVEAOT_PAL_DIR={directory}",
                                     f"-DDN2CPP_OPENSSL_PAL={archive}", f"-DDN2CPP_CRYPTO_BACKEND={mode}"],
                                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=90)
            if failure:
                require(result.returncode and failure in result.stdout, name + "\n" + result.stdout[-1500:])
            else:
                require(result.returncode == 0, name + "\n" + result.stdout[-1500:])
                text = (build / "probe.cpp").read_text()
                require(("CryptoNative_RsaGenerateKey" in text) == (mode == "AUTO"), "Wrong crypto provider")
                require("SystemNative_Read" in text and "GlobalizationNative_GetICUVersion" in text, "Missing PAL")
                subprocess.run(["cmake", "--build", build, "--parallel", "2"], check=True, timeout=90)
                subprocess.run(["ctest", "--test-dir", build, "--output-on-failure"], check=True, timeout=30)
            print("PASS", name, flush=True)

        configure("bundled")
        for mode in ("PORTABLE", "DISABLED", "OPENSSL"):
            configure(mode, mode=mode)
        configure("bundled directory override", directory=root / "pal", failure="Cannot override")
        configure("bundled archive override", archive=openssl, failure="Invalid override")
        for name in pack["palSha256"]:
            archive = root / "pal" / name
            original = archive.read_bytes()
            archive.write_bytes(original + b"altered")
            configure("changed " + name, failure="digest mismatch")
            archive.write_bytes(original)
        pack["palMode"] = "builtin"
        configure("unsupported imports", failure="No approved external Linux PAL")
        pack["palMode"] = "external"
        configure("external", archive=openssl, directory=openssl.parent)
        imports.write_bytes(b"")
        openssl.write_bytes(openssl.read_bytes() + b"altered")
        configure("changed external archive, empty imports", archive=openssl, failure="digest mismatch")
        del pack["palMode"]
        configure("missing mode", failure="Missing runtimePack.palMode")


if __name__ == "__main__":
    main()
