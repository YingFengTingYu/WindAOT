# Windows desktop PE resources

**Pass.** The original `Win32Resources/Win32Resources` returned 100 on Windows
x64 under CoreCLR, SDK NativeAOT 11.0.1 and WindAOT. WindAOT also returned 100
on x86 with the same managed input. Both WindAOT programs passed with the
default collector and `DN2CPP_GC_INCREMENTAL=0` and `1`.

## Input and comparison

Use the [Windows runner](README.md) with `--project Win32Resources/Win32Resources`
and SDK controls. The source, project, resource and assertions from dotnet/runtime
`ee358105ac01d75539f3b08a5afd8230664af4ff` were unchanged. The evaluated
`Win32Resource` property selects the upstream `test.res`. No resource
compilation from `test.rc` is needed. The SDK publish compiled its own main
assembly and passed `--win32resourcemodule:Win32Resources` to ILC.
[Win32ResourcesRootProvider](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Win32ResourcesRootProvider.cs)
roots the resource data from that assembly. The
[resource reader](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/Compiler/Win32Resources/ResourceData.Reader.cs)
accepts named and numeric types and names, integer language IDs and
an RVA for each payload.

For WindAOT, export the runner's ordinary Release DLL with
`--platform windows --target x64 --runtime-pack $pack --reflection-discovery retained --reflection-members roots`
and repeat for `--target x86`. Use the corresponding MSVC developer shell
and build the generated Release CMake `app` target with Ninja. The checks
included the original input hashes and all exported files in `SHA256SUMS`.
Both desktop exports reported `win32Resources = 4`.

I decoded each RES header and walked each PE resource directory by type,
name and language, comparing the raw bytes independently of entry order.
The rows below were identical in `test.res`, the ordinary IL, its apphost,
the SDK compiler input, SDK native image, both exported `application.res`
files and both linked WindAOT images.

| Type | Name | Language | Payload |
| --- | --- | --- | --- |
| 10 | FUNNY | 0x041B | 01 00 00 00 |
| 10 | FUNNY | 0x0405 | 02 00 00 00 |
| 10 | 10 | 0x041B | 03 00 00 00 |
| 10 | 10 | 0x0405 | 04 00 00 00 |

The upstream program reads both 0x041B entries using the current module.
The earlier failing Windows image contained only the MSVC linker manifest
(type 24, name 1, language 0x0409). Both current WindAOT images retain that
additional default manifest. The SDK NativeAOT image contained just the four
application resources.

| Input or image | SHA-256 |
| --- | --- |
| Upstream test.res | `715fde6c148a7ffe6575f2881d6a59e8809abadc8b99b4353ee0638a243b974f` |
| Ordinary Release DLL | `fbe02da341c8bf16c216fd1acb97e9b99cb80ff4a9c4b112ddb5758b8800c3c9` |
| SDK compiler input DLL | `27bad3fb392839e0210db647117eb6866ae0e1eaaf9be54130c24b162f1dc144` |
| SDK NativeAOT x64 | `3c757864e7675f91bdd6bc7d49b43863c7f7936634d9d1ee994b2b0329a8ea25` |
| WindAOT application.res, x64 and x86 | `e2a8740daae10c8270d778ab5db582c1e42bad62163bf0568ba8a8f4842e56fa` |
| WindAOT x64 | `31a351a3b5add3bde78daa919623e5ffd01d70b45b28b4eaee04553332805c72` |
| WindAOT x86 | `31d81c63da1033c7d7c78fd8a4ba2a52293fd0d30533d271e2bde56939df4d83` |

## Additional desktop checks

Build [Win32ResourceNames](../../Win32ResourceNames/Program.cs) in Release
from a Windows developer shell with `rc.exe`. Export the resulting DLL as
above and run without arguments. It checks six entries including a named
custom type, a Chinese name, multiple languages and an odd payload length.
CoreCLR, SDK NativeAOT and WindAOT x64 returned 100. The source RES and
exported RES agreed on all six keys and payloads, as did the linked images.
The [HResultMappings](../../HResultMappings/Program.cs) DLL's version and
manifest produced a byte-identical RES before and after the change and
kept the existing MSVC `/MANIFEST:NO` switch.

These checks used MSVC desktop builds. MinGW and packaged applications
were outside this run.
