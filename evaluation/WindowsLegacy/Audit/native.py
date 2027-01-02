"""Inventory Win32 source references. No row is proof of a linked or required import."""
import argparse
from bisect import bisect_right
from collections import Counter, defaultdict
import csv
import hashlib
from pathlib import Path
import re

from catalog import Catalog, digest, dll, require
from coff import tsv


ROOTS = ("runtime", "src/WindAOT/templates", "third_party")
SOURCE = (".c", ".cc", ".cpp", ".cxx", ".h", ".hh", ".hpp", ".hxx", ".inc", ".inl", ".ipp",
          ".m", ".mm", ".s", ".asm", ".rc", ".def")
BUILD = (".cmake", ".vcxproj", ".targets", ".proj")
IDENT = re.compile(r"[A-Za-z_]\w*", re.ASCII)


def providers(root, sdk, catalogs):
    """Index possible import spellings, preserving aliases and ordinal imports."""
    names = defaultdict(lambda: defaultdict(set))
    inputs = []

    def record(path, kind):
        name = path.relative_to(root).as_posix() if path.is_relative_to(root) else path.as_posix()
        inputs.append((kind, name, digest(path)))

    paths = set()
    for path in sorted({p.resolve() for p in sdk}):
        if path.name == "sdk.tsv":
            with path.open(encoding="utf-8-sig") as manifest:
                header = manifest.readline().strip().split("\t")
            if {"module", "entry"} <= set(header):
                paths.add(path)
                continue
            require(header == ["library", "sha256", "short_imports"], f"Wrong SDK manifest: {path}")
            record(path, "manifest")
            siblings = {path.with_name(f) for f in ("sdk-symbols.tsv", "candidates.tsv")}
            require(any(p.is_file() for p in siblings), f"No SDK names or candidates beside {path}")
            paths.update(p for p in siblings if p.is_file())
        else:
            paths.add(path)
    for path in sorted(paths):
        with path.open(encoding="utf-8-sig", newline="") as source:
            rows = csv.DictReader(source, delimiter="\t")
            require({"module", "entry"} <= set(rows.fieldnames or []), f"Expected module and entry in {path}")
            kind = "coff" if "archive" in rows.fieldnames else "sdk"
            record(path, kind)
            for row in rows:
                if not row["module"] or not row["entry"]:
                    continue
                entry = row["entry"]
                symbol = row.get("symbol", "").removeprefix("__imp_")
                # A public SDK symbol may have a different spelling from the export.
                public = re.sub(r"@\d+$", "", symbol)
                for name in {entry, public, public.removeprefix("_")}:
                    if IDENT.fullmatch(name):
                        names[name][dll(row["module"]), entry].add(kind)
    known = set(names)
    for path in sorted({p.resolve() for p in catalogs}):
        with path.open(encoding="ascii") as source:
            arch = source.readline().strip().split("\t")[-1]
        require(arch in ("x86", "x64"), f"Wrong catalog header: {path}")
        catalog = Catalog.read(path, arch)
        record(path, "catalog-" + arch)
        for module, entries in catalog.exports.items():
            for name in entries:
                if name not in known and IDENT.fullmatch(name):
                    names[name][module, name].add("catalog")
    result = {}
    for name, pairs in names.items():
        # Common CRT names (e.g. memcpy) also occur in Ntdll. A spelling in
        # a guest export table cannot tell us how the target CRT was linked.
        crt = name not in known and any(m in ("msvcrt.dll", "ucrtbase.dll", "msvcp_win.dll") for m, _ in pairs)
        result[name] = [(module, entry, "catalog-crt" if crt else "+".join(sorted(origin)))
                        for (module, entry), origin in sorted(pairs.items())]
    # For an unsuffixed Windows macro neither ANSI nor Unicode is guaranteed.
    for name in sorted(names):
        if name.endswith(("A", "W")) and name[:-1] not in names:
            result.setdefault(name[:-1], []).extend((m, e, k + "-aw") for m, e, k in result[name])
    # Winsock's FD_ISSET expands to this external in both select.c (curl)
    # and net_sockets.c (mbedTLS). Take the ordinal and DLLs from this SDK.
    for m, e, k in result.get("__WSAFDIsSet", ()):
        result.setdefault("FD_ISSET", []).append((m, e, k + "-macro"))
    return result, inputs


# The wrappers below are reviewed against runtime/core/platform/windows,
# dn2cpp_marshal.cpp and dn2cpp_icu_locale.cpp. A wrapper does not imply a fallback.
FIXED = {
    "kernel": ("kernel32.dll",), "psapi": ("psapi.dll",), "winsock": ("ws2_32.dll",),
    "bcrypt_entry": ("bcrypt.dll",), "dn2cpp_win_require_bcrypt": ("bcrypt.dll",),
    "ip_helper": ("iphlpapi.dll",),
    "interface_conversion": ("iphlpapi.dll",), "sspi_address": ("sspicli.dll", "secur32.dll"),
    "dn2cpp_win_calendar_import": ("kernel32.dll",), "memory_import": ("crypt32.dll",),
}
LOOKUP = {"GetProcAddress", "GetProcAddressForCaller", "LdrGetProcedureAddress", "load",
          "import_address", "dn2cpp_pinvoke_resolve", "resolve_pinvoke_import", "windaot_windows_import",
          "dn2cpp_native_library_get_symbol", "lookup_import", "shell_import"}
LOAD = {base + suffix for base in ("LoadLibrary", "LoadLibraryEx", "GetModuleHandle", "GetModuleHandleEx")
        for suffix in ("", "A", "W")} | {
    "LoadPackagedLibrary", "LdrLoadDll", "system_library", "load_library", "dn2cpp_win_LoadLibraryExW",
    "dn2cpp_native_library_load_name", "dn2cpp_native_library_load", "dn2cpp_native_library_load_by_name",
}
DYNAMIC = set(FIXED) | LOOKUP | LOAD
DISPATCH = {"dn2cpp_desktop_calendar.cpp": "kernel32.dll", "dn2cpp_xp_memory.h": "crypt32.dll",
            "dn2cpp_desktop_shell.cpp": ""}


# Replace strings and comments without changing offsets. Retain literal text
# separately so e.g. the comma in a string cannot split an argument.
LEX = re.compile(
    r'(?P<comment>//(?:[^\n\\]|\\(?:\n|[^\n]))*|/\*.*?\*/)'
    r'|(?:u8|[LuU])?R"(?P<end>[^()\s\\]{0,16})\(.*?\)(?P=end)"'
    r'|(?:u8|[LuU])?"(?:\\.|[^"\\\n])*"'
    r"|(?<!\w)(?:u8|[LuU])?'(?:\\.|[^'\\\n])*'", re.S)
CALL = re.compile(r"\b(?:(kernel|psapi|winsock|load)\s*<[^;{}<>]*(?:<[^;{}<>]*>[^;{}<>]*)*>"
                  r"|([A-Za-z_]\w*))\s*\(", re.ASCII)
ADDRESS = re.compile(r"(?<!&)&\s*(?:::)?([A-Za-z_]\w*)\b(?!\s*\()", re.ASCII)
LOADER_REF = re.compile(r"\b(GetProcAddress|(?:GetModuleHandle|LoadLibrary)(?:Ex)?[AW]?)\b(?!\s*\()")
DIRECTIVE = re.compile(r"^[ \t]*#[ \t]*(if|ifdef|ifndef|else|elif|endif|define|undef|pragma)\b.*"
                       r"(?:(?<=\\)\n.*)*", re.M)
DELAY = re.compile(r'[-/]delayload:\s*"?([^"\s)]+)', re.I)


def mask(src):
    text, code = [], []
    stop = 0
    for m in LEX.finditer(src):
        before = src[stop:m.start()]
        hidden = re.sub(r"[^\n]+", lambda part: (" " if m["comment"] else "@") * len(part[0]), m[0])
        text.extend((before, hidden if m["comment"] else m[0]))
        code.extend((before, hidden))
        stop = m.end()
    return "".join(text) + src[stop:], "".join(code) + src[stop:]


def compact(value):
    return " ".join(value.replace("\\\n", " ").split())


def arguments(text, code, start):
    """Split arguments of a C/C++ call at start, immediately after '('."""
    values = []
    depth = 0
    for m in re.compile(r"[()\[\]{},]").finditer(code, start):
        char = m[0]
        if char in "([{":
            depth += 1
        elif depth == 0 and char in ",)":
            values.append(compact(text[start:m.start()]))
            start = m.end()
            if char == ")":
                return values, start
        elif char in ")]}":
            depth -= 1
    # A call may straddle two preprocessor branches.
    stop = code.find("\n", start)
    return [], stop if stop >= 0 else len(code)


def branches(events):
    positions, paths, stack = [-1], [""], []
    for offset, op, value in events:
        if op in ("if", "ifdef", "ifndef"):
            stack.append([value])
        elif op in ("elif", "else") and stack:
            stack[-1].append(value)
        elif op == "endif" and stack:
            stack.pop()
        else:
            continue
        positions.append(offset)
        paths.append(" / ".join(" > ".join(level) for level in stack))
    return lambda pos: paths[bisect_right(positions, pos) - 1]


def cmake(src):
    """Separate bracket-quoted C++ (including the delay hook) from CMake."""
    chunks = list(re.finditer(r"(?<!#)\[(=*)\[(.*?)\]\1\]", src, re.S))
    code = list(re.sub(r"[^\n]+", lambda m: " " * len(m[0]), src))
    for m in chunks:
        code[m.start(2):m.end(2)] = m[2]
    cm = re.sub(r"\[(=*)\[.*?\]\1\]", lambda m: re.sub(r"[^\n]", " ", m[0]), src, flags=re.S)
    cm = re.sub(r"#[^\n]*", lambda m: " " * len(m[0]), cm)
    directive = re.compile(r"^[ \t]*(if|elseif|else|endif)\s*\((?:[^()]|\([^()]*\))*\)", re.I | re.M)
    path = branches((m.end(), "elif" if m[1].lower() == "elseif" else m[1].lower(), compact(m[0]))
                    for m in directive.finditer(cm))
    return "".join(code), cm, path


def alternatives(expr):
    """Return each arm of a conditional, including partially dynamic ones."""
    code = mask(expr)[1]
    level = questions = 0
    for m in re.finditer(r"[(){}?\[\]]|(?<!:):(?!:)", code):
        if m[0] in "({[":
            level += 1
        elif m[0] in ")}]":
            level -= 1
            if level == 0 and code.startswith("(") and m.end() == len(code):
                return alternatives(expr[1:-1].strip())
        elif level == 0 and m[0] == "?":
            if not questions:
                start = m.end()
            questions += 1
        elif level == 0 and questions:
            questions -= 1
            if not questions:
                return alternatives(expr[start:m.start()].strip()) + alternatives(expr[m.end():].strip())
    return [expr]


STRING = re.compile(r'(?:u8|[LuU])?"([^"\\]*)"\s*')


def literal(expr, constants):
    value = constants.get(expr, expr)
    wrapper = re.fullmatch(r"(\w+)\s*\((.*)\)", value)
    if wrapper:
        arg = wrapper[2].strip()
        if wrapper[1] in ("TEXT", "_TEXT", "_T"):
            value = constants.get(arg, arg)
        elif constants.get(wrapper[1]) == "#" and IDENT.fullmatch(arg):
            return arg
    if STRING.sub("", value) == "":
        return "".join(STRING.findall(value))
    ordinal = re.fullmatch(r"(?:MAKEINTRESOURCE[AW]?\s*\(\s*(\d+)\s*\)|\((?:LPCSTR|PCSTR)\)\s*(\d+))", value)
    if ordinal:
        return "#" + str(int(ordinal[1] or ordinal[2]))
    return ""


def module_name(value):
    if re.fullmatch(r"[\w-]+|[\w.-]+\.dll", value, re.I | re.ASCII):
        return dll(value)
    return ""


def modules(name, args, constants):
    i = 1 if name.startswith("GetModuleHandleEx") else 2 if name == "LdrLoadDll" else 0
    if len(args) <= i or (i == 1 and "FROM_ADDRESS" in args[0]):
        return [""]
    return [module_name(literal(a, constants)) for a in alternatives(args[i])]


def declaration(prefix, tail):
    # Recognize prototypes and definitions, including dllimport and WINAPI.
    if not re.match(r"\s*(?:(?:const|noexcept)\s*)?[;{]", tail):
        return False
    segment = re.split(r"[;{}]|^[ \t]*#.*\n", prefix.replace("\\\n", " "), flags=re.M)[-1].strip()
    if re.search(r"\b(?:return|throw|if|while|else|case|for|switch|do|define)\b", segment):
        return False
    segment = re.sub(r"\b(?:__declspec|__attribute__)\s*\([^)]*\)|template\s*<[^>]*>", "", segment)
    segment = re.sub(r"(?:\w+::)+$", "", segment)
    return bool(re.fullmatch(r"[\w@\s*&]+(?:::[\w@\s*&]+)*", segment.strip()))


DEFINE = re.compile(r"#\s*define\s+(\w+)(?:\(([^)]*)\))?\s*(.+)")


def macro_body(rule, args):
    params, body = rule
    if params is None:
        return body + "(" + ", ".join(args) + ")"
    replacements = dict(zip((s.strip() for s in params.split(",")), args))

    pieces, stop = [], 0
    for m in re.finditer(r"((?<!#)#(?!#)\s*)?\b(\w+)\b", mask(body)[1]):
        value = replacements.get(m[2])
        if value is not None:
            pieces.extend((body[stop:m.start()], '"' + value + '"' if m[1] else value))
            stop = m.end()
    return re.sub(r"\s*##\s*", "", "".join(pieces) + body[stop:])


def source_rows(file, src, names):
    """Yield (kind, module, entry, file, line, conditions, expression, resolver, evidence)."""
    lines = [m.start() for m in re.finditer("\n", src)]
    build_path = lambda pos: ""
    flags = ""
    if file.endswith((".cmake", "CMakeLists.txt")):
        src, flags, build_path = cmake(src)
    elif file.lower().endswith(BUILD):
        flags = re.sub(r"<!--.*?-->", lambda m: " " * len(m[0]), src, flags=re.S)
        src = ""
    text, code = mask(src)
    directives = list(DIRECTIVE.finditer(code))
    path = branches((d.start(), d[1], compact(text[d.start():d.end()])) for d in directives)
    starts = [d.start() for d in directives]

    def row(pos, kind, mod, entry, expr, resolver, evidence):
        context = [build_path(pos), path(pos)]
        i = bisect_right(starts, pos) - 1
        if i >= 0 and pos < directives[i].end() and directives[i][1] == "define":
            key = IDENT.search(code, directives[i].end(1), directives[i].end())
            if key:
                context.append("#define " + key[0])
        conditions = " / ".join(filter(None, context))
        return (kind, mod, entry, file, bisect_right(lines, pos) + 1, conditions,
                compact(expr), resolver, evidence)

    def delay(pos, value, expr):
        mod = module_name(value)
        return row(pos, "delay", mod, "", expr, "DELAYLOAD", "literal" if mod else "unverified")

    for m in DELAY.finditer(flags):
        yield delay(m.start(), m[1], m[0])
    for m in re.finditer(r"<DelayLoadDLLs\b[^>]*>(.*?)</DelayLoadDLLs>", flags, re.S | re.I):
        for item in m[1].split(";"):
            if item.strip():
                yield delay(m.start(), item.strip(), m[0])
    for d in directives:
        if d[1] == "pragma":
            for m in DELAY.finditer(text, d.start(), d.end()):
                yield delay(m.start(), m[1], text[d.start():d.end()])

    basename = Path(file).name
    dispatch = DISPATCH.get(basename)
    if basename == "dn2cpp_desktop_library.h":
        known = re.search(r"\bknown\[\]\s*=\s*\{([^}]*)\}", code)
        if known:
            for m in STRING.finditer(text, known.start(1), known.end(1)):
                yield row(m.start(), "load", module_name(m[1]), "", m[0], "system_library", "dispatch-name")

    constants, macros, handles, scopes = {}, {}, {}, {}
    pending = iter(directives)
    directive = next(pending, None)
    for m in CALL.finditer(code):
        while directive and directive.start() <= m.start():
            if directive[1] == "define":
                definition = DEFINE.match(compact(text[directive.start():directive.end()]))
                if definition:
                    key, params, body = definition.groups()
                    scopes[key] = path(directive.start())
                    constants.pop(key, None)
                    macros.pop(key, None)
                    if params is None:
                        constants[key] = body
                    elif IDENT.fullmatch(params) and body.replace(" ", "") == "#" + params:
                        constants[key] = "#"
                    if any(w in DYNAMIC or w in macros for w in IDENT.findall(body)):
                        macros[key] = (params, body)
            elif directive[1] == "undef":
                key = code[directive.end(1):directive.end()].strip()
                constants.pop(key, None)
                macros.pop(key, None)
                scopes.pop(key, None)
            elif directive[1] in ("else", "elif", "endif"):
                # A single definition from a previous arm is not evidence
                # for the value in this arm or after the conditional.
                scope = path(directive.start())
                for key, origin in list(scopes.items()):
                    if origin and scope != origin and not scope.startswith(origin + " / "):
                        constants.pop(key, None)
                        macros.pop(key, None)
                        del scopes[key]
            directive = next(pending, None)

        name = m[1] or m[2]
        if name not in names and name not in DYNAMIC and name not in macros and name != "strcmp":
            continue
        pos = m.start()
        prefix = code[max(pos - 256, 0):pos]
        if re.search(r"(?:->|\.|#\s*define|\b(?:decltype|sizeof|noexcept)\s*\(\s*(?:::)?)\s*$", prefix):
            continue
        if name == "load" and not m[1] and not file.endswith("dn2cpp_icu_locale.cpp"):
            continue
        if name == "strcmp" and dispatch is None:
            continue
        if name != "strcmp" and re.search(r"\bstd::\s*$", prefix):
            continue
        args, stop = arguments(text, code, m.end())
        expr = text[pos:stop]
        if declaration(prefix, code[stop:stop+64]):
            pairs = names.get(name, [("", "", "")])
            for mod, entry, _ in pairs:
                yield row(pos, "declaration", mod, entry, expr, name, "declaration")
            continue
        if name == "strcmp":
            if len(args) == 2 and args[0] == "module":
                dispatch = module_name(literal(args[1], constants))
            if len(args) == 2 and args[0] in ("name", "entry"):
                entry = literal(args[1], constants)
                how = "dispatch-name" if dispatch and entry else "unverified"
                yield row(pos, "lookup", dispatch, entry, expr, name, how)
            continue

        for mod, entry, origin in names.get(name, ()):
            yield row(pos, "call", mod, entry, expr, name, origin)
        if name == "WSAIoctl" and len(args) > 1 and "SIO_GET_EXTENSION_FUNCTION_POINTER" in args[1]:
            yield row(pos, "lookup", "", "", expr, name, "unverified")
        if name not in DYNAMIC and name not in macros:
            continue

        def resolve(method, params, chain=()):
            if method in macros and method not in chain:
                expanded = macro_body(macros[method], params)
                plain, masked = mask(expanded)
                for call in CALL.finditer(masked):
                    subargs, _ = arguments(plain, masked, call.end())
                    yield from resolve(call[1] or call[2], subargs, chain + (method,))
                return
            if method not in DYNAMIC:
                return
            resolver = "->".join((*chain, method))
            how = "macro" if chain else "literal"
            if method in LOAD:
                mods = modules(method, params, constants)
                assigned = re.search(r"(?:\b(\w+)\s*=|DN2CPP_LOCAL_STATIC\([^,]+,\s*(\w+)\s*,)"
                                     r"\s*(?:dn2cpp_desktop::|::)?$", prefix)
                if assigned:
                    handles[assigned[1] or assigned[2]] = (pos, mods)
                for mod in mods:
                    yield row(pos, "load", mod, "", expr, resolver, how if mod else "unverified")
                return
            if method == "shell_import":
                params = params[1:]
            value = params[0] if params else ""
            if method in FIXED:
                mods = FIXED[method]
                how = "macro" if chain else "wrapper"
            else:
                mods = []
                for arg in alternatives(value):
                    call = arg.removeprefix("::").removeprefix("dn2cpp_desktop::")
                    nested = CALL.match(call)
                    if nested and nested[2] in LOAD:
                        inner, _ = arguments(call, mask(call)[1], nested.end())
                        mods.extend(modules(nested[2], inner, constants))
                    elif basename == "dn2cpp_desktop_shell.cpp" and call in ("version()", "shell()"):
                        mods.append("version.dll" if call == "version()" else "shell32.dll")
                        how = "wrapper"
                    elif basename == "dn2cpp_desktop_process.cpp" and arg == "module" and (
                            re.search(r"\bmodule\s*=\s*psapi_module\(\)\s*;", prefix)):
                        mods.append("psapi.dll")
                        how = "wrapper"
                    elif arg in handles and "}" not in code[handles[arg][0]:pos] and (
                            not path(handles[arg][0]) or path(pos) == path(handles[arg][0]) or
                            path(pos).startswith(path(handles[arg][0]) + " / ")):
                        start, targets = handles[arg]
                        changed = re.search(r"\b" + re.escape(arg) + r"\s*=(?!=)", code[start:pos])
                        mods.extend([""] if changed else targets)
                        how = "handle"
                    elif arg == "hK32" and file.startswith("third_party/bdwgc"):
                        mods.append("kernel32.dll")
                        how = "handle-candidate"
                    else:
                        mods.append(module_name(literal(arg, constants)))
                value = params[1] if len(params) > 1 else ""
            for arm in alternatives(value):
                entry = literal(arm, constants)
                if method == "load" and file.endswith("dn2cpp_icu_locale.cpp") and entry.startswith(
                        ("uloc_", "ures_", "u_", "ucol_")):
                    mods, how = ("icu.dll",), "wrapper"
                for mod in mods:
                    yield row(pos, "lookup", mod, entry, expr, resolver, how if mod and entry else "unverified")

        yield from resolve(name, args)
    for m in ADDRESS.finditer(code):
        if m[1] not in names or re.search(r"\b(?:decltype|sizeof)\s*\(\s*$", code[max(0, m.start()-32):m.start()]):
            continue
        for mod, entry, origin in names.get(m[1], ()):
            yield row(m.start(), "reference", mod, entry, m[0], m[1], origin)
    # GC also passes GetProcAddress as a bare function pointer to VirtualQuery.
    if any(token in code for token in ("GetProcAddress", "LoadLibrary", "GetModuleHandle")):
        for m in LOADER_REF.finditer(code):
            if re.search(r"(?:&|\.|->|#\s*define|\bdecltype\s*\()\s*(?:::)?$", code[max(m.start()-48, 0):m.start()]):
                continue
            for mod, entry, origin in names.get(m[1], ()):
                yield row(m.start(), "reference", mod, entry, m[0], m[1], origin)


def scan(root, out, sdk, catalogs):
    root = root.resolve()
    names, inputs = providers(root, sdk, catalogs)
    require(names, "No SDK or catalog symbol names found")
    files, rows = [], []
    for section in ROOTS:
        folder = root / section
        require(folder.is_dir(), f"Source directory not found: {folder}")
        for path in sorted(folder.rglob("*")):
            name = path.name.lower().removesuffix(".in")
            if name != "cmakelists.txt" and not name.endswith(SOURCE + BUILD):
                continue
            if not path.is_file():
                continue
            relative = path.relative_to(root).as_posix()
            data = path.read_bytes()
            sha = hashlib.sha256(data).hexdigest()
            src = data.decode("utf-8-sig", "replace").replace("\r\n", "\n")
            records = sorted(set(source_rows(relative, src, names)), key=lambda r: (r[4], r))
            files.append((relative, sha, len(data), len(records)))
            rows.extend((*r, sha) for r in records)
    out.mkdir(parents=True, exist_ok=True)
    tsv(out / "inputs.tsv", "kind file sha256", inputs)
    tsv(out / "sources.tsv", "file sha256 bytes records", files)
    tsv(out / "native.tsv", "kind module entry file line conditions expression resolver evidence sha256", rows)
    print(len(files), "files,", len(rows), "records,", dict(Counter(r[0] for r in rows)),
          sum(r[-2] == "unverified" for r in rows), "unverified")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path("."))
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--sdk", action="append", type=Path, default=[],
                        help="coff.py sdk-symbols.tsv, candidates.tsv or sdk.tsv (repeatable)")
    parser.add_argument("--catalog", action="append", type=Path, default=[],
                        help="Guest export catalog for additional candidate names (repeatable)")
    args = parser.parse_args()
    scan(args.root, args.out, args.sdk, args.catalog)
