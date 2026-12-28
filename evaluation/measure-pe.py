"""Measure PE sections, base relocations and optional MSVC LINK /MAP data spans.

Only category names are emitted. A map supplies addresses, not object lengths.
Symbol spans end at the next distinct address or subsection boundary. They can
include alignment and unnamed data. --stride FAMILY=SIZE bounds complete rows
per address, with the remainder reported separately. Confirm actual row counts
against the emitter before treating a size estimate as a payload measurement.
--code also estimates .text using LINK function symbols, including named leaf
functions. Compiler folding can give unrelated symbols the same address. Mixed
families at one address are counted once as mixedAliases. No attempt is made
to infer which generated methods share generic bodies from decorated names.
NativeAOT .managedcode and .unbox are measured by LINK subsection boundaries.
"""
import argparse
from bisect import bisect_left
from collections import Counter, defaultdict
from dataclasses import dataclass
import hashlib
import heapq
import json
from pathlib import Path
import re
import struct


def read_exact(stream, size):
    buf = stream.read(size)
    if len(buf) != size:
        raise ValueError("Truncated PE data")
    return buf


@dataclass
class Section:
    index: int
    name: str
    size: int
    rva: int
    raw: int
    offset: int


def read_pe(stream, length):
    if read_exact(stream, 2) != b"MZ":
        raise ValueError("Missing DOS header")
    stream.seek(60)
    stream.seek(struct.unpack("<I", read_exact(stream, 4))[0])
    if read_exact(stream, 4) != b"PE\0\0":
        raise ValueError("Missing PE signature")
    machine, count, stamp, optional = struct.unpack("<HHI8xH2x", read_exact(stream, 20))
    header = read_exact(stream, optional)
    magic = struct.unpack_from("<H", header)[0]
    if magic not in (0x10b, 0x20b):
        raise ValueError("Unsupported PE optional header")
    wide = magic == 0x20b
    base = struct.unpack_from("<Q", header, 24)[0] if wide else struct.unpack_from("<I", header, 28)[0]
    headers = struct.unpack_from("<I", header, 60)[0]
    directory = 112 if wide else 96
    n = struct.unpack_from("<I", header, directory - 4)[0]
    reloc = struct.unpack_from("<II", header, directory + 5 * 8) if n > 5 else (0, 0)
    sections = []
    for i in range(count):
        name, size, rva, raw, offset = struct.unpack("<8sIIII16x", read_exact(stream, 40))
        sections.append(Section(i + 1, name.rstrip(b"\0").decode("ascii"), size or raw, rva, raw, offset))
    if not sections or not stream.tell() <= headers <= length:
        raise ValueError("Invalid PE headers")
    end = headers
    for s in sorted((s for s in sections if s.raw), key=lambda s: s.offset):
        if s.offset < end or s.offset + s.raw > length:
            raise ValueError("Invalid section file range")
        end = s.offset + s.raw
    info = dict(machine=hex(machine), pointerBytes=8 if wide else 4, fileBytes=length, headerBytes=headers,
                outsideSectionsAndHeadersBytes=length - headers - sum(s.raw for s in sections))
    return info, sections, reloc, base, stamp


class Relocations:
    """Count entries by the RVA being fixed up, keeping just one page in memory."""
    def __init__(self, stream, sections, directory):
        start, size = directory
        self.info = dict(directoryBytes=size, blockHeaderBytes=0, paddingBytes=0, highAdjExtraBytes=0)
        self.types = Counter()
        self.page = []
        self.index = 0
        self.pages = iter(())
        if size:
            section = next((s for s in sections if s.rva <= start and start + size <= s.rva + s.raw), None)
            if not section:
                raise ValueError("Base relocations outside section data")
            stream.seek(section.offset + start - section.rva)
            self.pages = self.blocks(stream, size)

    def blocks(self, stream, remaining):
        last = -1
        while remaining:
            page, size = struct.unpack("<II", read_exact(stream, 8))
            if not 8 <= size <= remaining or size % 2 or page % 4096:
                raise ValueError("Invalid base relocation block")
            self.info["blockHeaderBytes"] += 8
            remaining -= size
            entries = struct.iter_unpack("<H", read_exact(stream, size - 8))
            targets = []
            for (word,) in entries:
                kind = word >> 12
                if not kind:  # IMAGE_REL_BASED_ABSOLUTE pads blocks
                    self.info["paddingBytes"] += 2
                    continue
                if kind == 4:  # HIGHADJ consumes a second word
                    if next(entries, None) is None:
                        raise ValueError("Truncated HIGHADJ relocation")
                    self.info["highAdjExtraBytes"] += 2
                self.types[kind] += 1
                targets.append(page + (word & 4095))
            if targets:
                targets.sort()
                if targets[0] < last:
                    raise ValueError("Unordered base relocation blocks")
                last = targets[-1]
                yield targets

    def before(self, end):
        count = 0
        while True:
            if self.index == len(self.page):
                self.page = next(self.pages, ())
                self.index = 0
                if not self.page:
                    return count
            new = bisect_left(self.page, end, self.index)
            count += new - self.index
            self.index = new
            if new < len(self.page):
                return count


# Keep the vocabulary independent of input types, paths and method names.
FAMILIES = b"""
virtualmethods_ itfmethods_ arr_itf_methods_ mdarr_itf_methods_ str_itf_methods_
dn2cpp_virtual_method_targets dn2cpp_image_interface_method_tables dn2cpp_itf_impl_slots
dn2cpp_itf_impl_interfaces dn2cpp_itf_impl_ranges dn2cpp_itf_impl_maps dn2cpp_itf_impl_rows dn2cpp_itf_impl_image itfimpl_
dn2cpp_virtual_method_ranges dn2cpp_virtual_method_rows dn2cpp_virtual_method_index dn2cpp_virtual_method_descriptions dn2cpp_virtual_method_owners
dn2cpp_itf_owners dn2cpp_itf_methods dn2cpp_itf_rows dn2cpp_itf_bounds dn2cpp_itf_method_image
itfspool_ arr_itfs_ arrctx_ itfpool_ arritfpool_ vt_ objops_ ti_arr_ ti_md_ ti_ gendef_
md_record_refl_ md_record_methtab_ md_record_ctortab_ md_record_fldtab_
md_record_proptab_ md_record_parmpool_ md_record_ md_native_ md_ptr_ md_name_
md_extents md_extent_groups md_method_shapes md_method_run_items md_method_runs md_method_run_directory md_presence_masks dn2cpp_metadata_blocks bindsig_
constraint_vec_ constraint_sig_ constraint_type_ method_constraint_type_ method_signature_
dgidv_ dgid_ dgdetail_ dn2cpp_delegate_rows_ genargpool_ gvmrow_targets_ gvmrow_stripped_ dn2cpp_gvm_row_dispatch rgctx_ parmpool_ blob_ resdata_
dn2cpp_stack_names_ dn2cpp_stack_name_pool dn2cpp_image_stack_name dn2cpp_literal_
dn2cpp_type_registry dn2cpp_type_identity_index dn2cpp_type_rows_ dn2cpp_class_contexts_ dn2cpp_method_contexts_ dn2cpp_type_forwarders dn2cpp_delegate_
""".split()
PREFIX = re.compile(b"[_?]?(" + b"|".join(FAMILIES) + b")")
LABELS = {name: name.decode("ascii") for name in FAMILIES}


def family(name):
    match = PREFIX.match(name)
    if match:
        return LABELS[match[1]]
    return "literal" if name.startswith(b"??_C@") else "other"


# Match only known emitter spellings from generated objects. A method identity
# alone does not distinguish shared generic code from an ordinary IL body.
METHOD = re.compile(rb"_m[0-9]+$")
CODE_PREFIXES = {
    b"fldget": "reflectionGet", b"fldset": "reflectionSet",
    b"inv": "reflectionInvoke", b"attrcreate": "reflectionAttribute",
    b"methtab": "reflectionTables", b"ctortab": "reflectionTables",
    b"dgrefl": "reflectionDelegate",
    b"arrthunk": "arrayThunk", b"mdarrthunk": "arrayThunk", b"ubthunk": "unboxThunk",
    b"eqthunk": "equalsThunk", b"ghthunk": "hashThunk", b"tsthunk": "toStringThunk",
    b"arrslotmiss": "missingSlot", b"slotmiss": "missingSlot",
    b"vtrap": "dispatchTrap", b"itftrap": "dispatchTrap",
    b"dginvoke": "delegateInvoke", b"dgmulticast": "delegateMulticast", b"dgadap": "delegateAdapter",
    b"enumtostr": "enumToString",
}


def code_family(symbol, origin):
    obj = origin.rsplit(None, 1)[-1].lower().replace(b"\\", b"/").rsplit(b"/", 1)[-1]
    lib, sep, _ = obj.partition(b":")
    if symbol.startswith((b"?catch$", b"__catch$", b"?dtor$", b"?fin$", b"?filt$")):
        return "exceptionHelper"
    if sep:
        if lib.endswith(b".lib"):
            lib = lib[:-4]
        if lib in (b"dn2cpp_runtime", b"dn2cpp_gc"):
            return "nativeRuntime"
        if lib in (b"libcurl", b"dn2cpp_mbedtls", b"dn2cpp_nghttp2",
                   b"dn2cpp_brotli", b"dn2cpp_zlib", b"dn2cpp_zstd"):
            return "thirdParty"
        if lib in (b"libcmt", b"libcpmt", b"libucrt", b"libvcruntime"):
            return "crt"
        return "otherLibrary"
    if not obj.startswith((b"generated_", b"generated.")):
        return "otherCode"
    if symbol.startswith(b"??__Emd_native_"):
        return "metadataInitializer"
    if symbol.startswith(b"??__Edn2cpp_gvm_row_dispatch@"):
        return "gvmInitializer"
    if symbol.startswith((b"??__E", b"??__F")):
        return "generatedInitializer"
    name = symbol.lstrip(b"?_").partition(b"@")[0]
    if name.startswith(b"dn2cpp_gvm_"):
        return "gvmDispatch"
    if name.startswith(b"dn2cpp_slot_report_"):
        return "missingSlot"
    label = CODE_PREFIXES.get(name.partition(b"_")[0])
    if label and b"_" in name:
        return label
    if name.endswith(b"__ensure_slow"):
        return "ensureSlow"
    if name.endswith(b"__ensure"):
        return "ensureFast"
    if name.endswith((b"__vteq", b"__vthash")):
        return "valueEquality"
    if name.endswith((b"__async", b"__resume")):
        return "asyncHelper"
    if METHOD.search(name):
        return "generatedMethod"
    return "generatedOther"


# MSVC prints a hexadecimal Rva+Base after the symbol. NativeAOT symbols can
# contain spaces, including the calling convention of a generated helper.
MAP_ADDRESS = re.compile(rb"(?<!\S)[0-9A-Fa-f]{8,16}(?!\S)")


class LinkMap:
    def __init__(self, path, base, stamp):
        self.path = path
        self.base = base
        self.starts = []
        self.subsections = defaultdict(list)
        found_base = found_stamp = False
        with path.open("rb", buffering=1 << 20) as f:
            for line in f:
                if line.lstrip().startswith(b"Timestamp is "):
                    found_stamp = int(line.split()[2], 16) == stamp
                elif b"Preferred load address is " in line:
                    found_base = int(line.split()[-1], 16) == base
                elif b"Publics by Value" in line:
                    self.starts.append(f.tell())
                    break
                else:
                    m = re.match(rb"\s+([0-9a-fA-F]+):([0-9a-fA-F]+)\s+([0-9a-fA-F]+)H\s+(\S+)", line)
                    if m and int(m[3], 16):
                        self.subsections[int(m[1], 16)].append((int(m[2], 16), int(m[3], 16), m[4]))
            if not found_base or not found_stamp or not self.starts:
                raise ValueError("Expected an MSVC LINK map with matching timestamp and image base")
            for line in f:
                if line.strip() == b"Static symbols":
                    self.starts.append(f.tell())
                    break

    def symbols(self, start, section):
        prefix = f" {section.index:04x}:".encode()
        last = -1
        with self.path.open("rb", buffering=1 << 20) as f:
            f.seek(start)
            for line in f:
                if line.startswith(b" Static symbols"):
                    break
                if not line.startswith(prefix):
                    continue
                fields = line.split(None, 2)
                if len(fields) < 3:
                    raise ValueError("Missing map symbol address")
                location, name, tail = fields
                match = MAP_ADDRESS.search(tail)
                if match is None or MAP_ADDRESS.search(tail, match.end()):
                    raise ValueError("Missing or ambiguous map symbol address")
                if match.start():
                    name += b" " + tail[:match.start()].rstrip()
                address = int(location.split(b":")[1], 16)
                va = int(match[0], 16)
                # LINK can print an empty import range at RVA zero, using a
                # wrapped 32-bit displacement from the start of .rdata.
                if name.startswith(b".idata$") and va == self.base and address == (-section.rva & 0xffffffff):
                    continue
                if va != self.base + section.rva + address or address < last or address > section.size:
                    raise ValueError("Map addresses do not match PE section")
                last = address
                if section.name == ".text":
                    origin = tail[match.end():].strip()
                    if origin.split(None, 1)[:1] != [b"f"]:
                        continue  # Ignore interior labels and other non-functions.
                    yield address, code_family(name, origin)
                else:
                    yield address, family(name)

    def spans(self, section):
        # Public and static symbols are sorted independently. Bound spans at
        # subsection ends so e.g. .xdata cannot inflate the last .rdata item.
        streams = (self.symbols(start, section) for start in self.starts)
        items = heapq.merge(*streams)
        stop = (section.size, None)
        address, label = next(items, stop)
        cursor = 0
        for start, length, name in sorted(self.subsections[section.index]):
            end = start + length
            if start < cursor or end > section.size:
                raise ValueError("Invalid map subsection range")
            if start > cursor:
                yield start, "linkerGap", "linkerGap", 0
            kind = name.split(b"$")[0]
            tag = kind.decode("ascii") if kind in (b".rdata", b".data", b".xdata", b".bss", b".idata") else "otherData"
            while address < start:
                address, label = next(items, stop)
            is_code = section.name == ".text" and kind == b".text"
            if is_code:
                tag = {b".text$di": "initializers", b".text$x": "exceptionHelpers"}.get(name, ".text")
            elif section.name == ".text":
                # NativeAOT code symbols need not carry LINK's function flag.
                tag = kind.decode("ascii") if kind in (b".managedcode", b".unbox") else "otherCode"
            if not is_code and name not in (b".rdata", b".data"):
                yield end, tag, tag, 0
            else:
                if address > start:
                    yield min(end, address), tag, "withoutSymbol", 0
                while address < end:
                    at, key, count = address, label, 0
                    while address == at:
                        if key != label:
                            key = "mixedAliases"
                        count += 1
                        address, label = next(items, stop)
                    yield min(end, address), tag, key, count
            cursor = end
        if cursor < section.size:
            yield section.size, "linkerGap", "linkerGap", 0


def attribute(section, link_map, reloc, strides):
    groups = defaultdict(Counter)
    parts = Counter()
    previous = 0
    for end, part, name, symbols in link_map.spans(section):
        size = end - previous
        parts[part] += size
        group = groups[name]
        group["spanBytes"] += size
        group["fileBytes"] += min(end, section.raw) - min(previous, section.raw)
        group["relocations"] += reloc.before(section.rva + end)
        if symbols:
            group["addresses"] += 1
            group["extraAliases"] += symbols - 1
            if name in strides:
                rows, tail = divmod(size, strides[name])
                group["maxRows"] += rows
                group["remainderBytes"] += tail
        previous = end
    ordered = dict(sorted(groups.items(), key=lambda item: (-item[1]["spanBytes"], item[0])))
    return dict(subsectionBytes=parts, estimatedSpans=ordered)


def measure(path, map_path=None, strides=None, code=False):
    with path.open("rb", buffering=1 << 20) as stream:
        result, sections, directory, base, stamp = read_pe(stream, path.stat().st_size)
        stream.seek(0)
        digest = hashlib.sha256()
        for buf in iter(lambda: stream.read(1 << 20), b""):
            digest.update(buf)
        result["sha256"] = digest.hexdigest()
        link_map = LinkMap(map_path, base, stamp) if map_path else None
        reloc = Relocations(stream, sections, directory)
        result["sections"] = []
        outside = end = 0
        for s in sorted(sections, key=lambda s: s.rva):
            if s.rva < end:
                raise ValueError("Overlapping PE sections")
            end = s.rva + s.size
            outside += reloc.before(s.rva)
            entry = dict(name=s.name, fileBytes=s.raw, virtualBytes=s.size,
                         fileAlignmentBytes=max(0, s.raw - s.size), zeroFillBytes=max(0, s.size - s.raw))
            if link_map and (s.name in (".rdata", ".data") or (code and s.name == ".text")):
                entry.update(attribute(s, link_map, reloc, strides or {}))
                entry["relocations"] = sum(row["relocations"] for row in entry["estimatedSpans"].values())
            else:
                entry["relocations"] = reloc.before(end)
            result["sections"].append(entry)
        outside += reloc.before(1 << 32)
        result["baseRelocations"] = dict(**reloc.info, sites=sum(reloc.types.values()), sitesByType=reloc.types,
                                         outsideSections=outside)
        if strides:
            result["strideBytes"] = strides
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("image", type=Path)
    parser.add_argument("--map", type=Path, help="Matching MSVC LINK /MAP file")
    parser.add_argument("--stride", action="append", default=[], metavar="FAMILY=SIZE",
                        help="Known record width in bytes, e.g. ti_=128 or objops_=24 for a matching x64 build")
    parser.add_argument("--code", action="store_true", help="Also estimate .text spans from LINK function symbols")
    args = parser.parse_args()
    if args.code and not args.map:
        parser.error("--code requires --map")
    strides = {}
    for item in args.stride:
        key, _, value = item.partition("=")
        if not args.map or key not in LABELS.values() or not value.isdecimal() or not int(value):
            parser.error("--stride requires --map, a recognized family and a positive integer size")
        strides[key] = int(value)
    print(json.dumps(measure(args.image, args.map, strides, code=args.code), indent=2))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, struct.error) as error:
        raise SystemExit(f"Cannot measure PE: {error}") from error
