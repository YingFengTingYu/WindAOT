"""Host-independent short COFF, SDK lookup and WACK cross-checks."""
from pathlib import Path
import os
import struct
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'src/WindAOT/templates/windows'))
import build
import verify_windows as audit


def member(symbol, dll, *, machine=0x8664, kind=1, ordinal=0, data=False, export=None):
    names = [symbol, dll] + ([export] if export else [])
    body = ('\0'.join(names) + '\0').encode('ascii')
    header = struct.pack('<HHHHIIHH', 0, 0xffff, 0, machine, 0, len(body), ordinal, kind << 2 | int(data))
    size = len(header) + len(body)
    return b'/0'.ljust(48) + str(size).encode('ascii').ljust(10) + b'\x60\n' + header + body + b'\n' * (size % 2)


class WindowsImports(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.tools = SimpleNamespace(arch='x64', cpu='x64', model='uwp', sdk='10.0.26100.0', modern=True,
                                     phone=False, subsystem='10.0', um=root / 'um', ucrt=root / 'ucrt',
                                     crt=root / 'crt', link=['WindowsApp.lib'])
        self.lib = self.tools.um / self.tools.link[0]
        for directory in (self.tools.um, self.tools.ucrt, self.tools.crt):
            directory.mkdir()
        for name in ('concrt', 'msvcrt', 'vcruntime'):
            (self.tools.crt / (name + '.lib')).write_bytes(b'!<arch>\n')
        (self.tools.ucrt / 'ucrt.lib').write_bytes(b'!<arch>\n')
        (self.tools.crt / 'msvcprt.lib').write_bytes(b'!<arch>\n' + member('Example', 'msvcp140_app.dll'))

    def write(self, *members):
        self.lib.write_bytes(b'!<arch>\n' + b''.join(members))

    def verify(self, ordinal='4'):
        rules = self.lib.parent / 'test.xml'
        rules.write_text(f'<APIs><API ModuleName="OleAut32.dll" Name="SysAllocStringLen" Ordinal="{ordinal}"/></APIs>')
        image = dict(imports={'oleaut32.dll': ['#4'], 'msvcp140_app.dll': ['Example']})
        with patch.object(audit, 'read_pe', return_value=image), patch.dict(os.environ, {'ProgramFiles(x86)': '.'}):
            return audit.verify(self.tools, None, rules)

    def test_uwp_sdk_partition_precedes_certification_list(self):
        for dll, name in [('kernel32.dll', 'CreateFileW'), ('advapi32.dll', 'CryptAcquireContextW'),
                          ('sspicli.dll', 'InitializeSecurityContextW'),
                          ('api-ms-win-security-base-l1-1-0.dll', 'ImpersonateLoggedOnUser')]:
            with self.subTest(dll=dll, name=name):
                self.write(member(name, dll))
                rules = self.lib.parent / 'test.xml'
                rules.write_text(f'<APIs><API ModuleName="{dll}" Name="{name}"/></APIs>')
                image = dict(imports={dll: [name], 'msvcp140_app.dll': ['Example']})
                with patch.object(audit, 'read_pe', return_value=image), self.assertRaisesRegex(
                        ValueError, 'UWP SDK application partition'):
                    audit.verify(self.tools, None, rules)

    def test_x86_stdcall_and_ordinal(self):
        self.write(member('_SysAllocStringLen@8', 'OLEAUT32.dll', kind=0, machine=0x14c, ordinal=4),
                   member('_CreateFile2@20', 'api-ms-win-core-file-l1-2-0.dll', kind=3, machine=0x14c))
        self.tools.arch = 'x86'
        imports = [('kernel32.dll', 'CreateFile2', 'exact'), ('oleaut32', 'SysAllocStringLen', 'exact')]
        self.assertEqual(build.sdk_imports(imports, self.tools),
                         {('kernel32.dll', 'CreateFile2'): '_CreateFile2@20',
                          ('oleaut32', 'SysAllocStringLen'): '_SysAllocStringLen@8'})
        with self.assertRaisesRegex(ValueError, 'Wrong machine'):
            list(audit.library_symbols(self.lib, 'arm32'))

    def test_ordinal_checked_against_sdk_and_wack(self):
        first = member('SysAllocStringLen', 'OLEAUT32.dll', kind=0, ordinal=4)
        self.write(first)
        self.assertEqual(self.verify()['ordinalNames'], {'oleaut32.dll': {'#4': 'SysAllocStringLen'}})
        with self.assertRaisesRegex(ValueError, 'Outside'):
            self.verify('5')
        self.write(first, member('OtherName', 'oleaut32.dll', kind=0, ordinal=4))
        with self.assertRaisesRegex(ValueError, 'ambiguous'):
            self.verify()
        self.write(member('SysAllocStringLen', 'oleaut32.dll', kind=0, ordinal=5))
        with self.assertRaisesRegex(ValueError, 'absent'):
            self.verify()

    def test_only_declared_module_and_family(self):
        self.write(member('OpenW', 'api-ms-win-core-file-l1-2-0.dll'),
                   member('OpenA', 'other.dll'), member('Open', 'kernel32.dll', data=True))
        requests = [('kernel32', 'Open', 'W'), ('kernel32', 'Open', 'A'), ('ole32', 'Open', 'W'),
                    ('combase.dll', 'Open', 'W'), ('arbitrary.dll', 'Open', 'W')]
        self.assertEqual(build.sdk_imports(requests, self.tools), {('kernel32', 'OpenW'): 'OpenW'})
        self.assertEqual(build.sdk_imports([('kernel32', 'Open', 'exact')], self.tools), {})
        self.tools.modern = False
        self.assertEqual(build.sdk_imports(requests, self.tools), {})
        with self.assertRaisesRegex(ValueError, 'Invalid Windows import request'):
            build.sdk_imports([('bad"name', 'Open', 'W')], self.tools)

    def test_exact_dll_wins_over_competing_contracts(self):
        first = member('Open1', 'api-ms-win-core-file-l1-2-0.dll', kind=4, export='Open')
        second = member('Open2', 'api-ms-win-core-file-l1-2-1.dll', kind=4, export='Open')
        self.write(first, second)
        request = [('kernel32', 'Open', 'exact')]
        with self.assertRaisesRegex(ValueError, 'Ambiguous'):
            build.sdk_imports(request, self.tools)
        self.write(first, second, member('Open', 'KERNEL32.DLL'))
        self.assertEqual(build.sdk_imports(request, self.tools), {('kernel32', 'Open'): 'Open'})

    def test_exclude_arm64ec_and_reject_malformed_members(self):
        self.write(member('Other', 'example.dll', machine=0xa641), member('Arm', 'example.dll', machine=0xaa64))
        self.assertEqual(list(audit.library_symbols(self.lib, 'arm64')), [('example.dll', 'Arm')])
        self.write(member('Broken', 'example.dll', kind=4))
        with self.assertRaisesRegex(ValueError, 'Invalid import name'):
            list(audit.library_symbols(self.lib, 'x64'))
        self.write(b'/0')
        with self.assertRaisesRegex(ValueError, 'Invalid member header'):
            list(audit.library_symbols(self.lib, 'x64'))

    def test_phone_header_partition_narrows_public_api(self):
        tools = self.tools
        tools.arch = tools.cpu = 'x86'
        tools.phone, tools.modern = True, False
        dll = 'api-ms-win-core-memory-l1-1-1.dll'
        functions = ['CreateFileMappingFromApp', 'MapViewOfFileFromApp',
                     'FlushViewOfFile', 'UnmapViewOfFile', 'VirtualQuery']
        self.write(*(member(name, dll, machine=0x14c) for name in functions))
        for lib in ('dxgi.lib', 'd3d11.lib'):
            (tools.um / lib).write_bytes(b'!<arch>\n')
        for sdk, crt in [('8.0', 'msvcp110.dll'), ('8.1', 'msvcp120_app.dll')]:
            tools.sdk = sdk
            tools.model = 'phone' + sdk.replace('.', '')
            (tools.crt / 'msvcprt.lib').write_bytes(b'!<arch>\n' + member('Example', crt, machine=0x14c))
            rules = self.lib.parent / 'phone.xml'
            exports = ''.join(f'<Export Name="{name}"/>' for name in functions)
            rules.write_text(f'<Root><PublicAPI><Library Name="{dll}">{exports}</Library>'
                             f'<Library Name="{crt}" AcceptAll="true"/></PublicAPI></Root>')
            for name in functions:
                image = dict(imports={dll: [name], crt: ['Example']})
                with self.subTest(sdk=sdk, name=name), patch.object(audit, 'read_pe', return_value=image), \
                        patch.dict(os.environ, {'ProgramFiles(x86)': '.'}):
                    if name == 'VirtualQuery':
                        self.assertEqual(audit.verify(tools, None, rules)['apiList'], 'phone.xml')
                    else:
                        with self.assertRaisesRegex(ValueError, 'PC-only'):
                            audit.verify(tools, None, rules)


if __name__ == '__main__':
    unittest.main()
