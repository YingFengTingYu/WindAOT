"""Offline validation of the linked ARMNT probe. No Windows device is implied."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
from struct import unpack_from
import subprocess


def require(ok, message):
    if not ok:
        raise ValueError(message)


def inspect(file, dll=False, app_container=False, minimum=(6, 2)):
    data = file.read_bytes()

    def read(fmt, offset):
        return unpack_from("<" + fmt, data, offset)

    def word(offset):
        return read("I", offset)[0]

    pe = word(60)
    require(data[:2] == b"MZ" and data[pe:pe+4] == b"PE\0\0", "Not a PE file")
    machine, count, optional, flags, magic = read("HH12xHHH", pe+4)
    require((machine, magic) == (0x1c4, 0x10b), f"{file.name}: expected ARMNT PE32")
    require(flags & 0x102 == 0x102 and bool(flags & 0x2000) == dll, "Unexpected COFF flags")
    require(optional >= 224 and word(pe+116) >= 16, "Incomplete PE directories")
    os_version = read("HH", pe+64)
    subsystem_version = read("HH", pe+72)
    subsystem, characteristics = read("HH", pe+92)
    require(bool(characteristics & 0x1000) == app_container, "Wrong AppContainer flag")
    if app_container:
        require(dll and os_version == subsystem_version == (10, 0) and subsystem == 2,
                "Expected Windows 10 AppContainer DLL")
    elif not dll:
        require(os_version == subsystem_version == minimum and subsystem == 3,
                f"Expected Windows {minimum[0]}.{minimum[1]} console")
    require(characteristics & 0x140 == 0x140, "Missing ASLR or NX compatibility")

    sections = []
    for i in range(count):
        name, virtual, start, size, raw, attrs = read("8sIIII12xI", pe+24+optional+i*40)
        require(raw+size <= len(data), "Section outside image")
        require(attrs & 0xa0000000 != 0xa0000000, "Writable executable section")
        sections.append((start, min(virtual, size), raw, attrs, name.rstrip(b"\0").decode("ascii")))

    def offset(rva, length=1, code=False):
        for start, size, raw, attrs, name in sections:
            if start <= rva and rva+length <= start+size:
                require(not code or attrs & 0x20000000, f"Non-code RVA in {name}")
                return raw+rva-start
        raise ValueError(f"Unmapped RVA {rva:#x}")

    def name_at(rva):
        begin = offset(rva)
        return data[begin:data.index(b"\0", begin, begin+1024)].decode("ascii")

    def directory(index):
        return read("II", pe+120+index*8)

    def thumb(address):
        require(address & 1, f"Non-Thumb code pointer {address:#x}")
        offset(address-1, 2, True)

    thumb(word(pe+40))
    rva, size = directory(3)
    require(size > 0 and size % 8 == 0, "Bad ARM exception directory")
    base = offset(rva, size)
    previous = 0
    for index in range(0, size, 8):
        start, unwind = read("II", base+index)
        thumb(start)
        require(previous < start and (unwind & 3) != 3, "Invalid ARM runtime function")
        if (unwind & 3) == 0:
            offset(unwind, 4)
        previous = start

    imports = {}
    for index, step, names, address in ((1, 20, 12, 0), (13, 32, 4, 16)):
        start, length = directory(index)
        if not start and not length:
            continue
        base = offset(start, length)
        for pos in range(base, base+length-step+1, step):
            module = word(pos+names)
            if not module:
                require(not any(data[pos:pos+step]), "Invalid import terminator")
                break
            if index == 13:
                require(word(pos) == 1, "Expected RVA-based delay descriptor")
            dll_name = name_at(module).lower()
            key = ("delay:" if index == 13 else "direct:") + dll_name
            require(key not in imports, "Duplicate import descriptor")
            entries = imports[key] = []
            table = word(pos+address) or word(pos+16)
            for slot in range(65536):
                value = word(offset(table+4*slot, 4))
                if not value:
                    break
                entries.append("#" + str(value & 0xffff) if value & 0x80000000 else name_at(value+2))
            else:
                raise ValueError("Unterminated import table")
            require(entries, f"Empty imports for {key}")
        else:
            raise ValueError("Unterminated module list")

    exports = {}
    if dll:
        rva, length = directory(0)
        pos = offset(rva, length)
        nfunc, nnames, functions, names, ordinals = read("IIIII", pos+20)
        for i in range(nnames):
            name = name_at(word(offset(names+4*i, 4)))
            ordinal = read("H", offset(ordinals+2*i, 2))[0]
            require(ordinal < nfunc, "Bad export ordinal")
            entry = word(offset(functions+4*ordinal, 4))
            thumb(entry)
            exports[name] = entry
        if file.name == "WindArmProbe.dll":
            expected = {"wa_invoke", "wa_mixed", "wa_layout", "wa_return_pair"}
            if app_container:
                expected.add("wa_thread_id")
        else:
            expected = {"main", "dn2cpp_runtime_quiesce"}
        require(expected <= exports.keys(), f"Missing exports: {expected - exports.keys()}")
    return dict(file=file.name, size=len(data), sha256=sha256(data).hexdigest(), machine=machine,
                os=os_version, subsystem=subsystem_version, flags=flags, dllCharacteristics=characteristics,
                entry=word(pe+40), runtimeFunctions=size//8, imports=imports, exports=exports)


def sdk_imports(directory, images):
    # Resolving a symbol in the development SDK is weaker than loading it on
    # hardware. In particular, keep OS/update warnings from CheckWindows.
    modules = {}
    for image in images:
        for key, names in image["imports"].items():
            dll = key.split(":", 1)[1]
            modules.setdefault(dll, set()).update(names)
    checked = {}
    for dll, names in modules.items():
        require(Path(dll).name == dll and dll.endswith(".dll"), "Invalid import module")
        lib = directory / (dll[:-4] + ".lib")
        output = subprocess.run(["dumpbin.exe", "/nologo", "/linkermember:1", lib],
                                capture_output=True, check=True).stdout.decode("ascii", errors="replace")
        available = {line.split()[-1] for line in output.splitlines() if line.strip()}
        require(not names - available, f"Missing {dll} imports in SDK: {sorted(names - available)}")
        checked[dll] = dict(sha256=sha256(lib.read_bytes()).hexdigest(), symbols=len(names))
    return checked


def store_imports(directory, store, images):
    """Compare exact DLL + symbol pairs, including the package CRT variants."""
    required = set()
    for image in images:
        for key, names in image["imports"].items():
            kind, dll = key.split(":", 1)
            require(kind == "direct", f"Unexpected delay load of {dll}")
            required.update((dll, name) for name in names)
    receipts = {}
    for lib in (directory / "WindowsApp.lib", directory.parent.parent / "ucrt/arm/ucrt.lib",
                store / "vcruntime.lib", store / "msvcprt.lib", store / "concrt.lib"):
        output = subprocess.run(["dumpbin.exe", "/nologo", "/headers", lib],
                                capture_output=True, check=True, env=dict(os.environ, VSLANG="1033"))
        available = set()
        machine = dll = None
        for line in output.stdout.decode("ascii", errors="replace").splitlines():
            key, _, value = line.strip().partition(":")
            if key.strip() == "Machine":
                machine, dll = value.strip().split()[0], None
            elif key.strip() == "DLL name":
                dll = value.strip().lower()
            elif key.strip() == "Symbol name" and dll and machine == "1C4":
                available.add((dll, value.strip().split()[0]))
                dll = None
        require(available, f"No ARMNT short imports in {lib.name}")
        receipts[lib.name] = dict(sha256=sha256(lib.read_bytes()).hexdigest(), symbols=len(required & available))
        required -= available
    require(not required, f"Unmatched Windows app imports: {sorted(required)}")
    return receipts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("input", "project", "build", "out"):
        parser.add_argument("--" + arg, type=Path, required=True)
    parser.add_argument("--sdk-arm", type=Path, help="Optional Windows SDK um/arm library directory")
    parser.add_argument("--store-crt", type=Path, help="Inspect WindowsStore DLLs with the ARM Store CRT")
    args = parser.parse_args()
    store = args.store_crt is not None
    if store:
        require(args.sdk_arm, "AppContainer requires the ARM SDK import libraries")
    meta = json.loads((args.project / "windaot.json").read_bytes())
    pack, target = meta["runtimePack"], meta["targetProfile"]
    digest = sha256(args.input.read_bytes()).hexdigest()
    require(meta["assemblies"][0]["Sha256"].lower() == digest, "Managed input mismatch")
    require(meta["target"] == "arm32" and target["runtimeIdentifier"] == pack["rid"] == "win-arm"
            and target["experimental"] and target["abi"] == "windows-armnt"
            and target["minOS"] in (("10.0",) if store else ("6.2", "6.3", "10.0"))
            and target["dataModel"] == "ILP32" and target["byteOrder"] == "little"
            and target["architectureCode"] == 2 and target["pointerBits"] == target["cLongBits"]
            == target["nFloatBits"] == 32, "Wrong target profile")
    lock = json.loads((Path(__file__).resolve().parents[2] / "src/WindAOT/Targets/net11.0.lock.json").read_bytes())
    if pack["origin"] == "source":
        require(pack["coreLibSha256"].lower() == lock["coreLibs"]["win-arm"], "CoreLib disagrees with lock")
    app = meta["app"]
    require(app in ("BclAbi", "WindowsArm32"), "Expected the ABI or interop probe")
    image = inspect(args.build / "bin" / (app + (".dll" if store else ".exe")), store, store,
                    tuple(map(int, target["minOS"].split("."))))
    policy = meta["cryptoPolicy"]
    require(meta["cryptoBackend"] == "auto" and policy["provider"] == "platform",
            "Expected the Windows cryptography provider")
    result = dict(verified="static", executed=False, input=digest, target=target, pack=pack,
                  cryptoPolicy=policy, image=image)
    if store:
        require(meta["invariantGlobalization"] and
                policy["chainPal"] == policy["sslStreamPal"] == policy["nativeTls"] == "disabled",
                "Expected explicit invariant and TLS-disabled settings")
        require({"direct:msvcp140_app.dll", "direct:vcruntime140_app.dll"} <= image["imports"].keys(),
                "Missing Store CRT dependencies")
        result["appContainer"] = True
    else:
        require(policy["chainPal"] == policy["sslStreamPal"] == "framework" and policy["nativeTls"] == "system",
                "Expected the default desktop TLS provider")
    if app == "WindowsArm32":
        result["library"] = inspect(args.build / "bin/WindArmProbe.dll", True, store)
        table = (args.build / "program.map").read_text(errors="replace")
        for symbol in ("GC_enable_incremental", "GC_push_all_stacks", "GC_gcollect", "__CxxFrameHandler",
                       "dn2cpp_thread_start", "dn2cpp_interlocked_read_i8", "dn2cpp_throw",
                       "dn2cpp_pinvoke_resolve", "Program_Callback"):
            require(symbol in table, "Missing linked symbol " + symbol)
        if store:
            symbols = {name for names in image["imports"].values() for name in names}
            require("LoadPackagedLibrary" in symbols and not any(n.startswith("LoadLibrary") for n in symbols),
                    "Expected package-only loading")
        else:
            require("direct:kernel32.dll" in image["imports"], "Missing platform imports")
    if args.sdk_arm:
        images = [image] + ([result["library"]] if "library" in result else [])
        result["sdkImports"] = (store_imports(args.sdk_arm, args.store_crt, images) if store
                                else sdk_imports(args.sdk_arm, images))
    args.out.write_text(json.dumps(result, indent=2) + "\n", encoding="utf8")
    print("PASS static", app, image["runtimeFunctions"], "runtime functions,",
          sum(map(len, image["imports"].values())), "imports", image["sha256"])


if __name__ == "__main__":
    main()
