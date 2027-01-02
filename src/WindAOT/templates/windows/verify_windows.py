"""Verify the linked image, including symbol names (also for x86 stdcall)."""
from pathlib import Path
from struct import unpack_from
from xml.etree import ElementTree as ET
import os
import re
import zipfile
from windows_tools import require, digest

MACHINES = {'x86': 0x14c, 'x64': 0x8664, 'arm32': 0x1c4, 'arm64': 0xaa64}


def pe_tables(data, arch):

    def read(fmt, offset):
        return unpack_from('<' + fmt, data, offset)

    def u32(offset):
        return read('I', offset)[0]

    pe = u32(60)
    require(data[:2] == b'MZ' and data[pe:pe+4] == b'PE\0\0', 'Missing PE signature')
    machine, count, optional, flags, magic = read('HH12xHHH', pe+4)
    wide = arch in ('x64', 'arm64')
    require(machine == MACHINES[arch] and magic == (0x20b if wide else 0x10b), f'Expected {arch} image')
    directory = pe + (136 if wide else 120)
    require(optional >= directory - pe - 24 + 16 * 8 and u32(directory-4) >= 16, 'Truncated PE directories')
    sections = []
    for i in range(count):
        virtual, start, size, raw, attrs = read('IIII12xI', pe+24+optional+i*40+8)
        require(raw+size <= len(data) and attrs & 0xa0000000 != 0xa0000000, 'Invalid or writable code section')
        sections.append((start, min(virtual, size), raw, attrs))

    def offset(rva, length=1, code=False):
        for start, size, raw, attrs in sections:
            if start <= rva and rva + length <= start + size:
                require(not code or attrs & 0x20000000, 'Entry point outside executable section')
                return raw + rva - start
        raise ValueError(f'Unmapped RVA {rva:#x}')

    def name_at(rva):
        begin = offset(rva)
        end = data.index(b'\0', begin, begin+4096)
        offset(rva, end - begin + 1)
        return data[begin:end].decode('ascii')

    return pe, directory, flags, wide, read, u32, offset, name_at


def verify_framework(tools, imports):
    # Import libraries can be newer than the redistributable. Check each used
    # export against the actual framework payload for this CPU.
    with zipfile.ZipFile(tools.dependency) as package:
        files = {name.lower(): name for name in package.namelist()}
        require('appxsignature.p7x' in files, 'Expected a signed VCLibs package')
        for dll, symbols in imports.items():
            if not re.fullmatch(r'(msvc[pr]|vcruntime|concrt|vccorlib)\d+.*\.dll', dll):
                continue
            require(dll in files, f'{dll} missing from the VCLibs package')
            data = package.read(files[dll])
            _, directory, flags, _, read, u32, offset, name_at = pe_tables(data, tools.arch)
            require(flags & 0x2000, f'Expected a DLL for {dll}')
            exports = offset(u32(directory), 40)
            count, names = u32(exports+24), u32(exports+32)
            table = offset(names, count*4)
            available = {name_at(u32(table + i*4)) for i in range(count)}
            missing = set(symbols) - available
            require(not missing, f'{dll} missing VCLibs exports: {sorted(missing)}')


def read_pe(path, arch, subsystem, container=True, *, record_ordinals=False):
    data = path.read_bytes()
    pe, directory, flags, wide, read, u32, offset, name_at = pe_tables(data, arch)
    require(flags & 0x2002 == 2, 'Expected executable, not a DLL')
    expected = tuple(map(int, subsystem.split('.')))
    require(read('HH', pe+64) == read('HH', pe+72) == expected, f'Expected {subsystem} OS and subsystem')
    kind, attributes = read('HH', pe+92)
    require(kind == 2 and attributes & 0x1140 == (0x1140 if container else 0x140),
            'Incorrect Windows GUI/AppContainer/ASLR/NX flags')
    require(read('II', directory+14*8) == (0, 0), 'Unexpected CLR directory')
    entry = u32(pe+40)
    if arch == 'arm32':
        require(entry & 1, 'Expected Thumb entry')
        entry -= 1
    offset(entry, code=True)
    if arch != 'x86':
        unwind, size = read('II', directory+3*8)
        require(size and size % (12 if arch == 'x64' else 8) == 0, 'Missing exception table')
        offset(unwind, size)

    imports = {}
    for index, step in ((1, 20), (13, 32)):
        rva, size = read('II', directory+index*8)
        if not rva and not size:
            continue
        start = offset(rva, size)
        for pos in range(start, start + size - step + 1, step):
            if not any(data[pos:pos+step]):
                break
            if index == 13:
                raise ValueError(f'Unexpected delay import: {name_at(u32(pos+4))}')
            dll = name_at(u32(pos+12)).lower()
            require(dll not in imports, f'Duplicate descriptor: {dll}')
            imports[dll] = names = []
            table = u32(pos) or u32(pos+16)
            stride = 8 if wide else 4
            for i in range(65536):
                slot = offset(table + stride*i, stride)
                value = read('Q' if wide else 'I', slot)[0]
                if not value:
                    break
                if value & (1 << (stride*8-1)):
                    require(record_ordinals and value & ~65535 == 1 << (stride*8-1),
                            f'Unaudited or malformed ordinal import from {dll}')
                    names.append(f'#{value & 65535}')
                else:
                    names.append(name_at(value+2))
            else:
                raise ValueError('Unterminated PE import table')
            require(names, f'Empty import descriptor: {dll}')
        else:
            raise ValueError('Unterminated PE import directory')
    require(imports, 'Expected native imports')
    return dict(machine=hex(MACHINES[arch]), subsystem=subsystem, dllCharacteristics=hex(attributes),
                sha256=digest(path), imports=imports)


def library_symbols(lib, arch, *, code=False, ordinals=None):
    # COFF short import members carry the DLL name and the linker decoration
    # rule. Matching just the public C symbol can admit a desktop CRT.
    data = lib.read_bytes()
    require(data[:8] == b'!<arch>\n', f'Invalid import library {lib.name}')
    pos = 8
    while pos < len(data):
        require(pos + 60 <= len(data) and data[pos+58:pos+60] == b'\x60\n', f'Invalid member header in {lib.name}')
        size = int(data[pos+48:pos+58])
        pos += 60
        require(size >= 0 and pos+size <= len(data), f'Malformed member in {lib.name}')
        if size >= 20 and data[pos:pos+6] == b'\0\0\xff\xff\0\0':
            machine, length, ordinal, flags = unpack_from('<H4xIHH', data, pos+6)
            # Recent ARM64 SDK archives also carry ARM64EC members. Their
            # symbols cannot satisfy a native ARM64 import.
            if arch == 'arm64' and machine == 0xa641:
                pos += size + size % 2
                continue
            require(machine == MACHINES[arch] and 20+length <= size, f'Wrong machine in {lib.name}')
            kind = (flags >> 2) & 7
            fields = data[pos+20:pos+20+length].split(b'\0')
            count = 3 if kind == 4 else 2
            require(len(fields) > count and all(fields[:count]), f'Invalid import name in {lib.name}')
            symbol, dll = fields[0].decode('ascii'), fields[1].decode('ascii').lower()
            # Some SDK libraries (notably OLE Automation) encode imports by
            # ordinal only. Resolve these from this CPU's short COFF import
            # member. Never use the host OS export table for a target build.
            if kind == 0 and flags & 3 == 0 and (code or ordinals is not None):
                name = re.sub(r'@\d+$', '', symbol.removeprefix('_')) if arch == 'x86' else symbol
                if ordinal and re.fullmatch(r'[a-zA-Z_]\w*', name):
                    if code:
                        yield dll, name, symbol
                    else:
                        key = dll, f'#{ordinal}'
                        ordinals.setdefault(key, set()).add(name)
                        yield key
            if kind in (2, 3) and symbol.startswith(('?', '@', '_')):
                symbol = symbol[1:]
            if kind == 3:
                symbol = symbol.split('@')[0]
            if kind == 4:
                symbol = fields[2].decode('ascii')
            if 1 <= kind <= 4 and (not code or (flags & 3) == 0):
                if code:
                    yield dll, symbol, fields[0].decode('ascii')
                else:
                    yield dll, symbol
        pos += size + size % 2


def verify(tools, exe, allowlist=None):
    # Some imports (including Phone Winsock) use ordinals. Resolve only
    # against the selected target libraries and check the app API list.
    store = tools.model == 'store'
    info = read_pe(exe, tools.arch, tools.subsystem, tools.model != 'phone80', record_ordinals=True)
    imports = {(dll, symbol) for dll, symbols in info['imports'].items() for symbol in symbols}
    libraries = [tools.um / lib for lib in tools.link]
    if tools.modern:
        libraries += [tools.ucrt / 'ucrt.lib', tools.crt / 'vcruntime.lib', tools.crt / 'concrt.lib']
    elif not tools.phone and (tools.sdk != '8.0' or (tools.um / 'synchronization.lib').is_file()):
        # Some 8.0 kits omit this library. Every actual PE import must
        # still be matched to the selected SDK and pass the API list below.
        libraries += [tools.um / 'synchronization.lib']
    if not tools.modern:
        libraries += [tools.um / 'd3d11.lib', tools.um / 'dxgi.lib']
    libraries += [tools.crt / 'msvcprt.lib', tools.crt / 'msvcrt.lib']
    receipts = info['libraries'] = {}
    ordinals = {}
    pending = imports.copy()
    for lib in libraries:
        resolve = (tools.modern or (store and lib.name.lower() == 'xaudio2.lib')
                   or (tools.phone and lib.name.lower() == 'ws2_32.lib'))
        audit = ordinals if resolve and lib.parent == tools.um else None
        # Exhaust the iterator even after the last pending match. A later
        # short import can assign another name to the same DLL and ordinal.
        matches = {symbol for symbol in library_symbols(lib, tools.arch, ordinals=audit) if symbol in pending}
        if matches:
            receipts[lib.name] = dict(sha256=digest(lib), symbols=len(matches))
            pending -= matches
    require(not pending, f'Imports absent from the selected SDK and CRT: {sorted(pending)}')
    named = set()
    numbers = {}
    for dll, name in sorted(imports):
        if name.startswith('#'):
            require(not tools.phone or dll == 'ws2_32.dll', f'Unaudited Phone ordinal: {dll}!{name}')
            choices = ordinals.get((dll, name), set())
            require(len(choices) == 1, f'Unknown or ambiguous SDK ordinal: {dll}!{name}')
            symbol = next(iter(choices))
            info.setdefault('ordinalNames', {}).setdefault(dll, {})[name] = symbol
            require((dll, symbol) not in numbers, f'Conflicting SDK ordinals: {dll}!{symbol}')
            numbers[dll, symbol] = name[1:]
            name = symbol
        named.add((dll, name))
    if tools.modern:
        # WindowsApp.lib and the PC WACK lists can both admit desktop names.
        # The app partitions of fileapi.h, securitybaseapi.h, wincrypt.h and
        # sspi.h in the 22621 and 26100 SDKs still exclude these calls.
        desktop = {
            'CreateFileW', 'CancelSynchronousIo', 'ImpersonateLoggedOnUser', 'RevertToSelf',
            'CryptAcquireContextW', 'CryptCreateHash', 'CryptDecrypt', 'CryptDeriveKey',
            'CryptDestroyHash', 'CryptDestroyKey', 'CryptDuplicateKey', 'CryptEncrypt',
            'CryptExportKey', 'CryptGenKey', 'CryptGenRandom', 'CryptGetDefaultProviderW',
            'CryptGetHashParam', 'CryptGetKeyParam', 'CryptGetProvParam', 'CryptGetUserKey',
            'CryptHashData', 'CryptImportKey', 'CryptSetHashParam', 'CryptSetKeyParam',
            'CryptSetProvParam', 'CryptSignHashW', 'CryptVerifySignatureW',
            'AcquireCredentialsHandleW', 'AcceptSecurityContext', 'ApplyControlToken',
            'DecryptMessage', 'DeleteSecurityContext', 'EncryptMessage', 'FreeContextBuffer',
            'FreeCredentialsHandle', 'InitializeSecurityContextW', 'QueryContextAttributesW',
            'SetCredentialsAttributesW',
        }
        outside = {(dll, name) for dll, name in named if name in desktop}
        require(not outside, f'Outside the UWP SDK application partition: {sorted(outside)}')
    crt = {dll for dll in info['imports'] if re.fullmatch(r'(?:msvc[pr]|vcruntime|concrt)\d+(?:_\d+)?(?:_app)?\.dll', dll)}
    suffix = '140_app.dll' if tools.modern else '120_app.dll' if tools.sdk == '8.1' else '110.dll'
    require('msvcp' + suffix in crt, f'Expected Store CRT msvcp{suffix}, found {sorted(crt)}')
    kit = Path(os.environ['ProgramFiles(x86)']) / 'Windows Kits/10/App Certification Kit'
    if tools.model in ('uwp', 'store'):
        if not tools.modern and allowlist is None:
            allowlist = kit / f'SupportedAPIsXML-{tools.subsystem}.0.xml'
        elif allowlist is None and tools.cpu in ('x86', 'x64'):
            candidate = kit / f'SupportedAPIs-{tools.cpu}.xml'
            if candidate.is_file():
                allowlist = candidate
    elif tools.model == 'phone80' and allowlist is None:
        allowlist = tools.kits / 'Microsoft SDKs/Windows Phone/v8.0/Tools/Marketplace/AllowList.xml'
    elif tools.model == 'phone81' and allowlist is None:
        allowlist = kit / 'AllowList81.xml'
    if allowlist is not None:
        rules = ET.parse(allowlist)
        if tools.phone:
            # Public and restricted entries can name the same DLL. Never
            # merge the two sections. VC11 on Phone 8.0 is an OS component.
            libraries = rules.findall('./PublicAPI/Library')
            allowed, whole = set(), set()
            for lib in libraries:
                dll = lib.get('Name').lower()
                if lib.get('AcceptAll') == 'true' and dll != 'ws2_32.dll':
                    whole.add(dll)
                for fn in lib.findall('Export'):
                    key = dll, fn.get('Name')
                    if key not in numbers or fn.get('Ordinal') == numbers[key]:
                        allowed.add(key)
            disallowed = {(dll, name) for dll, name in named if dll not in whole} - allowed
            # Both Phone 8.x PublicAPI tables and WindowsPhoneCore.lib
            # contain these exports. The same kits' minwin/memoryapi.h
            # explicitly limits them to PC apps. Direct P/Invokes do not
            # see the header's family guard, so check the final PE as well.
            pc_mapping = {'CreateFileMappingFromApp', 'MapViewOfFileFromApp',
                          'FlushViewOfFile', 'UnmapViewOfFile'}
            outside = {(dll, name) for dll, name in named if name in pc_mapping}
            require(not outside, f'PC-only memory mapping imports on {tools.model}: {sorted(outside)}')
        else:
            allowed = set()
            for api in rules.iter('API'):
                key = api.get('ModuleName').lower(), api.get('Name')
                if key not in numbers or api.get('Ordinal') in (None, numbers[key]):
                    allowed.add(key)
            disallowed = {(dll, name) for dll, name in named if dll not in crt} - allowed
        require(not disallowed, f'Outside the {tools.model} {tools.sdk} API list: {sorted(disallowed)}')
        info['apiList'] = allowlist.name
        info['apiListSha256'] = digest(allowlist)
    return info
