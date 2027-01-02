"""Phone Winsock ordinal checks using the same short COFF fixtures as test_imports.py."""
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
import os
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from test_imports import audit, member


class PhoneImports(unittest.TestCase):
    def verify(self, *, ordinal='2', section='PublicAPI', dll='WS2_32.dll', extra=b''):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            tools = SimpleNamespace(arch='x86', cpu='x86', model='phone80', sdk='8.0',
                                    modern=False, phone=True, subsystem='6.2', um=root, crt=root,
                                    link=['ws2_32.lib'])
            for lib in ('msvcrt.lib', 'd3d11.lib', 'dxgi.lib'):
                (root / lib).write_bytes(b'!<arch>\n')
            (root / 'msvcprt.lib').write_bytes(b'!<arch>\n' + member('Example', 'msvcp110.dll', machine=0x14c))
            (root / 'ws2_32.lib').write_bytes(b'!<arch>\n' + member('_bind@12', dll, machine=0x14c, kind=0,
                                                                    ordinal=2) + extra)
            rules = root / 'AllowList.xml'
            rules.write_text(f'<Rules><PublicAPI><Library Name="msvcp110.dll" AcceptAll="true"/></PublicAPI>'
                             f'<{section}><Library Name="{dll}"><Export Name="bind" Ordinal="{ordinal}"/>'
                             f'</Library></{section}></Rules>')
            image = dict(imports={dll.lower(): ['#2'], 'msvcp110.dll': ['Example']})
            with patch.object(audit, 'read_pe', return_value=image), patch.dict(os.environ, {'ProgramFiles(x86)': '.'}):
                return audit.verify(tools, None, rules)

    def test_public_exact_match(self):
        self.assertEqual(self.verify()['ordinalNames'], {'ws2_32.dll': {'#2': 'bind'}})

    def test_reject_wrong_number_or_restricted_api(self):
        for options in [dict(ordinal='3'), dict(section='RestrictedAPI')]:
            with self.subTest(options=options), self.assertRaisesRegex(ValueError, 'Outside'):
                self.verify(**options)

    def test_reject_foreign_dll_or_ambiguous_ordinal(self):
        with self.assertRaisesRegex(ValueError, 'Unaudited Phone ordinal'):
            self.verify(dll='other.dll')
        with self.assertRaisesRegex(ValueError, 'ambiguous'):
            self.verify(extra=member('_socket@12', 'ws2_32.dll', machine=0x14c, kind=0, ordinal=2))


if __name__ == '__main__':
    unittest.main()
