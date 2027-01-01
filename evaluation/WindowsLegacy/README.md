# Win32 downlevel regression runs

Use an x86 or x64 VS developer shell with Python 3.11+, Ninja, CMake, dumpbin,
the .NET 11 SDK, the locked WindAOT portable pack for that architecture and a
Release build of the CLI. See [Windows builds](../../src/WindAOT/templates/build-windows.md)
for toolset and CRT selection. For the XP runs we used MSVC 19.16, SDK 10.0.26100
headers and import libraries, and static UCRT libraries from 10.0.17763 ahead
of the newer UCRT on LIB. The x86 launcher uses the same XP-compatible environment.

## Build and inspect

Set the three paths below to the CLI executable, pack directory and pinned
[runtime source archive](https://github.com/dotnet/runtime/archive/ee358105ac01d75539f3b08a5afd8230664af4ff.tar.gz).
The [smoke driver](../NativeAotSmokeTests/windows.py) verifies the archive
digest and records hashes of the unchanged projects.

```powershell
$suite = 'evaluation/WindowsLegacy/run.py'
$out = 'artifacts/legacy-x86'
py -B $suite build --out $out --tool $cli --runtime-pack $pack --archive $archive --arch x86 --min-os 5.1 --jobs 1
```

Repeat with a fresh output path in an x64 shell and `--arch x64 --min-os 5.2`.
Omit `--min-os` to check the 6.1 default. Repeat `--case` to limit the cases.
The full selection includes the NativeAOT smoke projects, managed waits,
thread-local storage, cancellation, UI culture, archive operations and the
`TypeSerializable` reflection probe.
Each run uses a fresh runtime per globalization setting, shared only within
that build. `results.json` records managed build, export, configuration, native
compile, link, PE audit, executable hash and host exits independently.
The smoke driver's `export-only` denotes successful C++ generation. A linker
failure can still have a successful compile. Look in the case directory for
dumpbin headers and imports, including any imports requiring manual review.
Only binaries with a completed verification stamp are staged.

## Verify imports against offline DLLs

For an independent check, supply DLLs from the exact OS build and CPU.
For XP Professional x64 SP2 the [Microsoft service pack CD](https://www.microsoft.com/en-us/download/details.aspx?id=18242)
contains the signed update package. Verify its signature before extracting
the native AMD64 files. Use the AMD64 system DLLs, including Ntdll for
forwarders, and keep the WOW64 payload separate. Record the file versions
alongside the hashes in the report.

```powershell
$images = Get-ChildItem "$out/images" -File -Filter *.exe | Select-Object -ExpandProperty FullName
py -B evaluation/WindowsLegacy/verify_exports.py --arch x64 --reference $systemDlls --out "$out/exports.json" @images
py -B evaluation/WindowsLegacy/test_exports.py
```

The checker reads PE tables without loading the images. It checks direct and
delay imports by exact name or ordinal, follows forwarded exports and never
searches the host path. Repeat `--reference` for a separate application DLL
directory if needed. Unavailable DLLs, missing symbols and forwarder cycles
produce a nonzero exit. An incomplete update or an API set with no file can
leave a reference unresolved. The check covers the supplied images' static
dependencies. Loading by name at runtime and actual OS behavior still need
separate tests.

## Run on a guest

Use a new, **trusted**, writable test directory shared only with the test VM.
Do not expose it over a public network. The launcher executes programs from
this directory under the guest user's account. Build it once in the x86
developer shell, then start it from the guest's shared folder.

```powershell
cl /nologo /EHsc /O1 /MT /D_WIN32_WINNT=0x0501 /DWINVER=0x0501 /D_CRT_SECURE_NO_WARNINGS evaluation/WindowsLegacy/Guest.cpp /Fo:"$out/Guest.obj" /Fe:"$share/Guest.exe" /link /subsystem:windows,5.01
py -B $suite stage --out $out --share $share --label xp86
py -B $suite collect --out $out --share $share --label xp86 --system xp
```

Use a new label per run. The launcher processes one ready directory at a time
on the guest's own temporary volume. It runs with `DN2CPP_GC_INCREMENTAL` set
to 0 and 1 and preserves separate logs and a result file with OS version, CPU,
elapsed times and exit codes. Re-run collect after pending cases finish.
Collection checks the staged hashes, image names, run modes and OS. The
profiles are XP x86 SP3, Windows 7 x64 SP1 (`win7`) and Windows 8 x64
(`win8`). The launcher queries RtlGetVersion. Rebuild it before testing
Windows 8 because GetVersionEx in an unmanifested executable can also
report 6.2.9200 on newer Windows. Collection rejects ambiguous receipts.
A host execution provides no evidence of an XP x64 run.
Create an empty `stop` file in the share, wait for `running` to disappear,
then unshare it. Preserve the logs and JSON before cleaning generated files.

## Interpreting results

Smoke projects and GenericReflectionCalls expect 100. Other BCL probes
expect 0. Numeric and type-attribute output must match the .NET 11 reference
line by line. The guest's default UI language can differ from the host's.
Build and collect return nonzero for
nonpassing cases even when other cases completed. Keep the following separate.

* [Exceptions](../NativeAotSmokeTests/windows/exceptions.md) checks Server GC
  on multiprocessor systems. The extra single-CPU run records its event
  handlers without changing the test or replacing the default result.
* [Preinitialization](../NativeAotSmokeTests/windows/preinit.md) exercises
  NativeAOT-specific private CoreLib details. Keep the original failure log.
* On XP, synchronous pipe cancellation reports unsupported (77). Both the
  read and write diagnostics must be present. Overlapped I/O and pipe
  connection cancellation have independent tests.
