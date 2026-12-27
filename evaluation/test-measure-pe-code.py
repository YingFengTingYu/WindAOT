"""Small, isolated tests for the optional MSVC MAP code estimates."""
from pathlib import Path
from tempfile import TemporaryDirectory
import json
import runpy
import struct
import unittest

tool = runpy.run_path(str(Path(__file__).with_name('measure-pe.py')))


def write_fixture(directory):
    image = directory / "test.bin"
    link_map = directory / "test.map"
    buf = bytearray(0x600)
    buf[:2] = b'MZ'
    struct.pack_into('<I', buf, 60, 0x40)
    struct.pack_into('<4sHHI8xH2x', buf, 0x40, b'PE\0\0', 0x8664, 2, 0xEE, 240)
    start = 0x40 + 24
    struct.pack_into('<H22xQ28xI', buf, start, 0x20b, 0x140000000, 512)
    struct.pack_into('<8sIIII16x', buf, start + 240, b'.text', 0x90, 0x1000, 512, 512)
    struct.pack_into('<8sIIII16x', buf, start + 280, b'.rdata', 0x20, 0x2000, 512, 1024)
    image.write_bytes(buf)
    link_map.write_bytes(b""" Timestamp is ee
 Preferred load address is 140000000
 0001:00000000 00000010H .text$di CODE
 0001:00000020 00000050H .text$mn CODE
 0001:00000070 00000020H .text$x CODE
 0002:00000000 00000020H .rdata DATA
 Address Publics by Value
 0001:00000020 ?Private_m1234@@ 140001020 f generated_b1.cpp.obj
 0001:00000030 ?fldget_hidden@@ 140001030 f generated_m1.cpp.obj
 0001:00000040 ?arrthunk_hidden@@ 140001040 f generated_data_1.cpp.obj
 0001:00000050 ?dn2cpp_gvm_hidden@@ 140001050 f i generated_data_1.cpp.obj
 0001:00000060 ?unknown@@ 140001060 f dn2cpp_gc:gc.obj
 0002:00000000 ?md_native_hidden@@ 140002000 generated_m2.cpp.obj
 Static symbols
 0001:00000000 ??__Emd_native_hidden@@ 140001000 f generated_m2.cpp.obj
 0001:00000024 $LN1 140001024 generated_b1.cpp.obj
 0001:00000030 ?fldget_other@@ 140001030 f generated_m3.cpp.obj
 0001:00000040 ?fldset_hidden@@ 140001040 f generated_m1.cpp.obj
 0001:00000070 ?catch$hidden 140001070 f generated_b1.cpp.obj
 0001:00000080 __catch$hidden 140001080 f generated_b1.cpp.obj
""")
    return image, link_map


class CodeTests(unittest.TestCase):
    def test_native_subsections_and_spaced_symbols(self):
        with TemporaryDirectory() as directory:
            image, link_map = write_fixture(Path(directory))
            data = link_map.read_bytes().replace(
                b"0001:00000020 00000050H .text$mn CODE",
                b"0001:00000020 00000040H .managedcode$I CODE\n"
                b" 0001:00000060 00000010H .unbox$A CODE")
            data = data.replace(b"?Private_m1234@@ 140001020 f generated_b1.cpp.obj",
                                b"Helper__<Calli>Convention, Static<Int32> 0000000140001020     app.obj")
            data = data.replace(b"?md_native_hidden@@", b"?md_native_hidden@@ With Spaces")
            data = data.replace(b"?catch$hidden", b"?catch$hidden more words")
            link_map.write_bytes(data)
            doc = tool['measure'](image, link_map, code=True)
            text, rdata = doc['sections']
            self.assertEqual(text['subsectionBytes']['.managedcode'], 0x40)
            self.assertEqual(text['estimatedSpans']['.unbox']['fileBytes'], 0x10)
            self.assertEqual(text['estimatedSpans']['exceptionHelper']['fileBytes'], 0x20)
            self.assertEqual(rdata['estimatedSpans']['md_native_']['fileBytes'], 0x20)
            self.assertNotIn("Helper__<Calli>", json.dumps(doc))
            for bad in (b"0000000140001021", b"missing", b"0000000140001020 0000000140001021"):
                link_map.write_bytes(data.replace(b"0000000140001020", bad))
                with self.subTest(address=bad), self.assertRaises(ValueError):
                    tool['measure'](image, link_map, code=True)

    def test_map(self):
        with TemporaryDirectory() as directory:
            image, link_map = write_fixture(Path(directory))
            old = tool['measure'](image, link_map)
            new = tool['measure'](image, link_map, code=True)
            self.assertNotIn('estimatedSpans', old['sections'][0])
            self.assertEqual(old['sections'][1], new['sections'][1])
            self.assertEqual(old['baseRelocations'], new['baseRelocations'])
            groups = new['sections'][0]['estimatedSpans']
            self.assertEqual(sum(row['spanBytes'] for row in groups.values()), 0x90)
            self.assertEqual(groups['generatedMethod']['spanBytes'], 0x10)
            self.assertEqual(groups['exceptionHelper']['spanBytes'], 0x20)
            self.assertEqual(groups['metadataInitializer']['spanBytes'], 0x10)
            self.assertEqual(groups['gvmDispatch']['spanBytes'], 0x10)
            self.assertEqual(groups['nativeRuntime']['spanBytes'], 0x10)
            self.assertEqual(groups['reflectionGet']['extraAliases'], 1)
            self.assertEqual(groups['mixedAliases']['extraAliases'], 1)
            self.assertEqual(groups['linkerGap']['spanBytes'], 0x10)
            for private in ('hidden', 'Private', 'generated_b1.cpp.obj', 'test.map'):
                self.assertNotIn(private, json.dumps(new))
            link_map.write_bytes(link_map.read_bytes().replace(b'140001020', b'140001021'))
            with self.assertRaises(ValueError):
                tool['measure'](image, link_map, code=True)

    def test_known_prefixes(self):
        family = tool['code_family']
        source = b'f generated.cpp.obj'
        self.assertEqual(family(b'??__Edn2cpp_gvm_row_dispatch@@', source), 'gvmInitializer')
        self.assertEqual(family(b'?arrthunk_x@@', source), 'arrayThunk')
        self.assertEqual(family(b'?mdarrthunk_1_0@@', source), 'arrayThunk')
        self.assertEqual(family(b'?method_m417@@', b'f dn2cpp_runtime.lib:unit.obj'), 'nativeRuntime')
        self.assertEqual(family(b'_test', b'f dn2cpp_zstd:unit.obj'), 'thirdParty')
        self.assertEqual(family(b'?dn2cpp_gvm_x@@', b'f libcurl:unit.obj'), 'thirdParty')
        self.assertEqual(family(b'?other@@', b'f libucrt:unit.obj'), 'crt')
        self.assertEqual(family(b'?unrecognized@@', source), 'generatedOther')


if __name__ == '__main__':
    unittest.main()
