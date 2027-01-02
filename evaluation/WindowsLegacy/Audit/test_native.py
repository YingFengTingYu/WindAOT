"""Offline fixtures for source evidence. Run separately from the guest tests."""
from contextlib import redirect_stdout
import csv
from io import StringIO
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import native


ROOT = Path(__file__).resolve().parents[3]
NAMES = {name: [("kernel32.dll", name, "sdk")] for name in
         ("GetModuleHandleW", "GetProcAddress", "CloseHandle", "GetLastError")}


def rows(src, file="runtime/test.cpp"):
    return list(native.source_rows(file, src, NAMES))


class NativeTests(unittest.TestCase):
    def test_declarations_comments_and_branch_history(self):
        records = rows(r'''#if defined(WIN32) && \
    !defined(APP)
__declspec(dllimport) HMODULE WINAPI GetModuleHandleW(LPCWSTR);
// GetProcAddress(handle, "ignored");
/* CloseHandle(NULL); */
auto text = R"api(GetLastError())api";
const char* note = "GetProcAddress(handle, \"skipped\")";
obj->CloseHandle(handle);
#ifdef _M_IX86
CloseHandle(handle);
#elif _M_X64
::GetLastError();
#else
return GetModuleHandleW(L"Foo.DLL");
#endif
#endif
auto link = &::CloseHandle;
using Type = decltype(&::CloseHandle);
''')
        self.assertEqual([(r[0], r[4]) for r in records],
                         [("declaration", 3), ("call", 10), ("call", 12), ("call", 14),
                          ("load", 14), ("reference", 17)])
        self.assertEqual(records[4][1], "foo.dll")
        self.assertEqual(records[4][5], "#if defined(WIN32) && !defined(APP) / #ifdef _M_IX86 > #elif _M_X64 > #else")
        self.assertEqual(records[-1][5], "")

    def test_loads_and_unverified_values(self):
        records = rows('''HMODULE h = GetModuleHandle(TEXT("KERNEL32"));
GetProcAddress(h, a ? "One" : (b ? "Two" : dynamicName));
GetProcAddress(::LoadLibraryExW(L"Ke" L"rnel32.dll", nullptr, 0), MAKEINTRESOURCEA(12));
GetProcAddress(unknown, "UnresolvedModule");
GetProcAddress(h, decorated.c_str());
GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, ptr, &h);
''')
        self.assertEqual([(r[1], r[2]) for r in records if r[0] == "lookup"],
                         [("kernel32.dll", v) for v in ("One", "Two", "", "#12")] +
                         [("", "UnresolvedModule"), ("kernel32.dll", "")])
        self.assertEqual([r[4] for r in records if r[8] == "unverified"], [2, 4, 5, 6])
        self.assertTrue(any("decorated.c_str()" in r[6] for r in records if r[8] == "unverified"))

    def test_macro_stringification(self):
        records = rows(r'''#define LIB L"mod.dll"
#define FIND(library, symbol) \
    GetProcAddress(GetModuleHandleW(library), #symbol)
#define RESOLVE GetProcAddress
FIND(LIB, FooW);
RESOLVE(GetModuleHandleW(LIB), "BarA");
#define STRINGIFY(symbol) #symbol
GetProcAddress(GetModuleHandleW(LIB), STRINGIFY(Baz));
''')
        self.assertEqual([(r[1], r[2], r[4]) for r in records if r[0] == "lookup" and r[2]],
                         [("mod.dll", "FooW", 5), ("mod.dll", "BarA", 6), ("mod.dll", "Baz", 8)])
        self.assertTrue(any(r[6] == "FIND(LIB, FooW)" and r[7] == "FIND->GetProcAddress" for r in records))

    def test_loader_address_is_not_a_lookup(self):
        records = rows("VirtualQuery((void*)(word)GetProcAddress, &memInfo, n);\nauto p = &::GetProcAddress;")
        self.assertEqual(sorted((r[0], r[2], r[4]) for r in records),
                         [("reference", "GetProcAddress", 1), ("reference", "GetProcAddress", 2)])

    def test_no_guess_for_changed_or_branch_local_handle(self):
        records = rows('''#ifdef FEATURE
#define MODULE "branch"
auto h = LoadLibrary("test");
#endif
GetModuleHandleW(MODULE);
GetProcAddress(h, "Outside");
auto m = LoadLibraryW(L"test");
m = resolver();
GetProcAddress(m, "Changed");
using Alias = decltype(::GetLastError());
''')
        self.assertEqual([(r[1], r[2], r[8]) for r in records if r[0] == "lookup"],
                         [("", "Outside", "unverified"), ("", "Changed", "unverified")])
        self.assertFalse(any(r[0] == "call" and r[2] == "GetLastError" for r in records))
        self.assertTrue(any(r[0] == "load" and r[4] == 5 and r[8] == "unverified" for r in records))

    def test_wrappers_are_not_direct_imports(self):
        records = rows('''dn2cpp_xp::kernel<void (WINAPI*)()>("A");
psapi<Enum>("B"); winsock<F>("C"); bcrypt_entry("D");
dn2cpp_win_require_bcrypt("E"); interface_conversion("F");
sspi_address("G"); load<Api::Locale>(module, "uloc_getName", major);
Module mod = ::GetModuleHandleW(L"kernel32.dll");
load<Compare>(mod, "CompareStringEx", 0);
''', "runtime/dn2cpp_icu_locale.cpp")
        self.assertEqual([(r[1], r[2]) for r in records if r[0] == "lookup"], [
            ("kernel32.dll", "A"), ("psapi.dll", "B"), ("ws2_32.dll", "C"),
            ("bcrypt.dll", "D"), ("bcrypt.dll", "E"), ("iphlpapi.dll", "F"),
            ("sspicli.dll", "G"), ("secur32.dll", "G"), ("icu.dll", "uloc_getName"),
            ("kernel32.dll", "CompareStringEx")])
        self.assertEqual([r[2] for r in records if r[0] == "call"], ["GetModuleHandleW"])

    def test_delay_flags_and_cmake_generated_code(self):
        records = rows('''if(WIN32)
# /DELAYLOAD:ignored.dll
target_link_options(app PRIVATE "/DELAYLOAD:${asset}")
set(src [=[
GetLastError();
]=])
endif()
''', "runtime/CMakeLists.txt")
        self.assertEqual([(r[0], r[4], r[5]) for r in records],
                         [("delay", 3, "if(WIN32)"), ("call", 5, "if(WIN32)")])
        check = rows('#pragma comment(linker, "/DELAYLOAD:Example.DLL")')
        self.assertEqual(check[0][:3], ("delay", "example.dll", ""))

    def test_real_dispatch_and_third_party_spellings(self):
        def matches(file):
            return {(r[1], r[2]) for r in rows((ROOT / file).read_text(encoding="utf-8"), file)
                    if r[0] == "lookup" and r[2]}
        windows = "runtime/core/platform/windows/"
        self.assertIn(("kernel32.dll", "EnumTimeFormatsEx"), matches(windows + "dn2cpp_desktop_calendar.cpp"))
        self.assertIn(("advapi32.dll", "SystemFunction041"), matches(windows + "dn2cpp_xp_memory.h"))
        self.assertIn(("shell32.dll", "SHGetFolderPathW"), matches(windows + "dn2cpp_desktop_shell.cpp"))
        self.assertIn(("ntdll.dll", "RtlVerifyVersionInfo"), matches("third_party/curl/lib/curlx/version_win32.c"))
        self.assertIn(("kernel32.dll", "GetWriteWatch"), matches("third_party/bdwgc/os_dep.c"))
        self.assertIn(("iphlpapi.dll", "GetIfEntry2"), matches("runtime/core/platform/windows/dn2cpp_xp_network.cpp"))
        self.assertIn(("advapi32.dll", "RegDeleteTreeW"),
                      matches("runtime/core/platform/windows/dn2cpp_desktop_registry.cpp"))

    def test_repeated_inputs_and_source_hashes(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            for name in native.ROOTS:
                (root / name).mkdir(parents=True)
            source = root / "runtime/demo.c"
            source.write_bytes(b"Foo(); Socket(); Bar(); Fallback(); FD_ISSET(fd, &s);\r\n")
            (root / "third_party/empty.h").touch()
            (root / "sdk.tsv").write_text("library\tsha256\tshort_imports\n", encoding="utf-8")
            (root / "sdk-symbols.tsv").write_text("symbol\tmodule\tentry\n_FooW@4\tKernel32.dll\tFooW\n"
                                                 "_FooA@4\tKernel32.dll\tFooA\n_Socket@4\tws.dll\t#7\n"
                                                 "___WSAFDIsSet@8\tws2_32.dll\t#151\n")
            (root / "candidates.tsv").write_text("archive\tsymbol\tmodule\tentry\nc.lib\t__imp__Bar@0\tb.dll\tBar\n")
            extra = root / "second.tsv"
            extra.write_text("module\tentry\nx.dll\tBar\n")
            cat = root / "catalog.tsv"
            cat.write_text("catalog\t1\tx86\nmodule\tc.dll\tok\t00000000\t1\n1\tBar\t\n2\tFallback\t\nend\t1\n")
            out = root / "out"
            with redirect_stdout(StringIO()):
                native.scan(root, out, [root / "sdk.tsv", extra], [cat])
                original = {p.name: p.read_bytes() for p in out.iterdir()}
                native.scan(root, out, [extra, root / "sdk.tsv"], [cat])
                self.assertEqual(original, {p.name: p.read_bytes() for p in out.iterdir()})
            with (out / "native.tsv").open(encoding="utf-8") as f:
                records = list(csv.DictReader(f, delimiter="\t"))
            self.assertTrue(all(r["sha256"] == native.digest(source) for r in records))
            self.assertEqual({(r["module"], r["entry"]) for r in records},
                             {("kernel32.dll", "FooA"), ("kernel32.dll", "FooW"), ("ws.dll", "#7"),
                              ("b.dll", "Bar"), ("x.dll", "Bar"), ("c.dll", "Fallback"),
                              ("ws2_32.dll", "#151")})
            self.assertIn("third_party/empty.h", (out / "sources.tsv").read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
