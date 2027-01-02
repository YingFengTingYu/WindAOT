# Win32 downlevel regression runs

The [desktop results](Audit/Results.md) separate build and loader checks
from the two GC runs on each guest. They also list unsupported operations,
the Vista timeout and the remaining gaps in the [API audit](Audit/README.md).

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
The default selection includes the NativeAOT smoke projects, managed waits,
thread-local storage, independent cancellation on the same pipe handle,
HTTP callbacks, UI culture, archive operations and the `TypeSerializable`
and `TypeGenericVirtual` reflection probes. The AppContext projects compare
switches and module-initializer output, including non-ASCII keys and values,
against the .NET 11 control. `TaskWaitAllArray` checks timeouts, faults,
cancellation and invalid arguments. `InheritedStreamMemberRef` checks that
an override on a MemoryStream subclass calls Stream's inherited asynchronous
read and write methods, including the callback and state. `UnmanagedCallbackReachability` calls
an unmanaged function pointer in the presence of an unused callback and
a named export. The driver also checks the exact export name in the
linked executable. `ScalarFrames` runs with `--dispatch-trace` on the host and
guest to check the original frames after repeated and nested exception
dispatch. Collection requires both argument records from the current guest
runner. All four probes require the full .NET 11 transcript.
`LegacyFloatOrder` checks both value-producing and branching comparisons
of Single and Double, including unordered operands, infinities and signed
zero. Run it with optimization enabled. MSVC 19.16 on x86 can fold an
ordered comparison into the negation of its opposite under `/O2 /fp:strict`,
which yields the wrong result for NaN.
`LegacyImports` checks that
application P/Invokes with the same entry point as a framework import
remain bound to the requested module, even when XP lacks that entry point.
On a sparse-capable volume, `LegacyStorage` checks both an unaligned view
across the 4 GiB boundary and growth of a 17-byte file by a writable mapping.
It checks the length before opening a view and reads the final byte after
closing it. `LegacyProviders` round-trips a public X.500 name and checks
System32-only lookup of Crypt32, Secur32, WinHTTP, User32, Shell32,
Version, Mswsock, OleAut32, Httpapi, Dnsapi and XoleHlp exports against
.NET 11. The fallback uses absolute paths for recognized system modules
on Windows versions that reject the System32 search flag.

`LegacyShell` checks the Windows, profile, desktop and app data paths,
reads a real version resource from Kernel32, and checks an empty file.
For CoreLib's exact System32 lookup on XP the adapter maps filesystem
known folders to their CSIDLs and uses
[SHGetFolderPathW](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shgetfolderpathw)
with its MAX_PATH limit. Virtual folders have no directory. For
System.Diagnostics.FileVersionInfo, the localized size and combined
version queries use the file's original resource through
[GetFileVersionInfoW](https://learn.microsoft.com/en-us/windows/win32/api/winver/nf-winver-getfileversioninfow).
The adapters prefer the newer exports when present. Application-defined
imports, explicit library resolvers and NativeLibrary.GetExport retain
their existing behavior.
The [Win32 audit tools](Audit/README.md) cover the framework metadata,
archive members and reference export tables beyond the linked probes.

`LegacyHandles` checks that `Environment.WorkingSet` reports a positive,
page-aligned size. The XP and Vista targets use the original Psapi entry
point. A direct Kernel32 import of the K32 name requires Windows 7.
The test also creates and removes a local NTFS junction and verifies the
identity of its final target through a marker file. CoreLib uses
[GetFinalPathNameByHandleW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlew)
on Vista and later. On XP the adapter supports normalized DOS paths on
local fixed or RAM drives. It checks the volume and file index when
reopening the long path. Other formats and unidentifiable volumes fail
explicitly.

`LegacyProcesses` compares the main module against the executable on disk,
checks the module list for the executable and Kernel32, and reads back the
working set limits after reapplying the current maximum. Vista and earlier
use Psapi for module information. Where
[EnumProcessModulesEx](https://learn.microsoft.com/en-us/windows/win32/api/psapi/nf-psapi-enumprocessmodulesex)
is unavailable, the adapter uses the original enumeration for the default
view and for same-bitness queries. An unsupported filter or an all-modules
query from x64 into WOW64 fails explicitly in that fallback. The basic
working set setter on XP x86 has no equivalent for extended limit flags.

`LegacyProcessIO` uses bounded child processes to exercise the .NET 11
output readers. It checks that a timeout returns before the child exits,
that a line iterator can be disposed on another thread, and that repeated
reads preserve output and error bytes through EOF. On XP the event-based
pipe reads suppress IOCP using the low bit of the event handle. The PAL
issues each pending operation on its own thread so that CancelIo targets
only that operation, then retires it on a terminal GetOverlappedResult.
This does not add general cancellation of synchronous I/O on XP.

`LegacyProtectedMemory` appends, edits, copies and clears a `SecureString`
with public sample text across multiple protection blocks. It compares the
unmarshalled result with the expected text and checks the original copy.
On XP x86 SP3, CoreLib's same-process calls use the system
[RtlEncryptMemory](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-rtlencryptmemory)
and [RtlDecryptMemory](https://learn.microsoft.com/en-us/windows/win32/api/ntsecapi/nf-ntsecapi-rtldecryptmemory)
functions when Crypt32 lacks the corresponding exports. The adapter keeps
the 16-byte block constraint and rejects other protection scopes. XP
Professional x64 SP2 provides the Crypt32 exports.
\`LegacyCipher\` checks public AES test vectors, chained and in-place
transforms, overlapping key lifetimes and padded round trips. Test both
the XP and the 6.0 builds on Vista. Its
[BCryptImportKey](https://learn.microsoft.com/en-us/windows/win32/api/bcrypt/nf-bcrypt-bcryptimportkey)
requires an object buffer that stays alive until the associated key has
been destroyed. The XP fallback uses the system CSP when CNG is absent.
Each run uses a fresh runtime per globalization setting, shared only within
that build. `results.json` records managed build, export, configuration, native
compile, link, PE audit, executable hash and host exits independently.
The smoke driver's `export-only` denotes successful C++ generation. A linker
failure can still have a successful compile. Look in the case directory for
dumpbin headers and imports, including any imports requiring manual review.
Only binaries with a completed verification stamp are staged. If a selected
image is missing, staging stops before publishing the batch. To run a
verified subset, pass the same repeated `--case` arguments to stage and collect.

The PInvoke smoke project builds the original `PInvokeNative.dll` for the
selected architecture. Its wrapper uses static CRT and the same subsystem
floor. On x86 it also uses `/Gz` for the otherwise unannotated `CheckString`
callback assigned to a stdcall function pointer. Check both the executable
and DLL PE logs. The driver verifies both hashes at staging and collection.
For the x86 CoreCLR control install a matching .NET 11 x86 runtime or set
`DOTNET_ROOT_X86` to its directory. An x64 apphost cannot load the x86 DLL.

For the [native DLL test](../WindowsNativeLibrary) export x64 with
`--windows-library --min-os 5.2`. Build its own runtime, then build
`Driver.cpp` with the XP toolset and a 5.02 subsystem. Check both images
and run the driver twice with `DN2CPP_GC_INCREMENTAL` set to 0 and 1.
Each run must return 100. Two native threads enter the same module and
use separate scalar and reference thread statics. The original thread
checks both the shared count and its own fresh slots after a second load.
Eight additional workers register with the library before a barrier and
then access the canceled token, empty array pool, invariant number format
and en-US culture concurrently. Repeat with fresh processes to exercise
first use.

The ILC-specific `HardwareIntrinsics/X64Baseline` executable-size and
instruction-set policy test is outside the default selection. Keep separate
results for any policy comparisons with ILC.

For the additional upstream [native export selection test](../NativeAotSmokeTests/windows/README.md#native-export-selection),
use a fresh output directory and `--case GenerateUnmanagedEntryPoints`.
It needs the offline xUnit 4.0.2 packages and dependencies described there.
The driver uses the upstream generator, checks that every Fact was discovered
and inspects the PE for the two requested exports. The other reference must
stay unexported. The executable must then find and invoke the selected
functions and return 100 in both GC modes on the test machine.

### Provider boundaries

* `LegacyCng` hashes a message and signs and verifies it with a transient
  ECDsaCng key. XP can compute the SHA-256 digest but lacks the native
  key storage provider. The signature operation reports unsupported (77).
* `LegacyDnsRecords` first resolves localhost through the ordinary DNS API.
  It then requests an IPv4 address record with the .NET 11 resolver.
  XP through Windows 7 lack DnsQueryEx. A list of IP addresses cannot supply
  the record metadata. The second call reports unsupported (77).
* `LegacyHttpApi` reads HttpListener.TimeoutManager to initialize the HTTP
  Server API v2 session without adding any URL or starting the listener.
  This operation reports unsupported (77) on XP. HTTP client requests
  and socket-based loopback servers have separate coverage.

Both GC modes must produce the expected prerequisite output and a reason
for every unsupported operation. Keep the provider-dependent cases separate
from the portable hash, cipher, local resolution and network tests.

### XP network information

`LegacyInterfaces` checks the actual IPv4 loopback address, prefix, interface
index, APIPA state and byte counters. XP reports IP-bound IPv4 interfaces.
The adapter uses XP address, mask and configuration records and the nominal
`dwSpeed`. Its twelve DWORD statistics can wrap at 32 bits. The projection
is private to the fields consumed by System.Net.NetworkInformation.
Unbound NDIS devices and a complete Vista interface row are outside its scope.
An IPv6 binding or inconsistent required metadata fails the query explicitly.
XP omits per-adapter settings for software loopback. Only a matching
`GetIfEntry` type permits deriving the two APIPA flags for this interface.

`LegacyUnicast` requests a stable unicast snapshot. XP lacks the registration,
cancellation and table-release contract. A single instantaneous list would
give a different guarantee, so the probe expects unsupported (77) on XP.
Both tests require diagnostics from both GC modes for an unsupported result.
On Windows 7 run `LegacyUnicast` immediately after a cold boot and again
after address assignment. A stable table can return synchronously. A pending
one must keep the task scheduler waiting for the native callback until the
thread-pool worker takes over. Record the elapsed time and the result of
each run. A quick success alone does not exercise that scheduling path.
The in-memory checks also cover registration failure, cancellation failure,
two pending handles and a notification before registration returns.

Run the in-memory layout and error tests in each architecture's developer
shell. For x64 substitute `0x0502` for both version defines.

```powershell
cl /nologo /W4 /WX /O2 /EHsc /MT /D_WIN32_WINNT=0x0501 /DWINVER=0x0501 evaluation/WindowsLegacy/NetworkLayout.cpp /Fo:"$out/NetworkLayout.obj" /Fe:"$out/NetworkLayout.exe"
& "$out/NetworkLayout.exe"
```

## Verify imports against offline DLLs

For an independent check, supply DLLs from the exact OS build and CPU.
For XP Professional x64 SP2 the [Microsoft service pack CD](https://www.microsoft.com/en-us/download/details.aspx?id=18242)
contains the signed update package. Verify its signature before extracting
the native AMD64 files. Use the AMD64 system DLLs, including Ntdll for
forwarders, and keep the WOW64 payload separate. Record the file versions
alongside the hashes in the report.

```powershell
$images = Get-ChildItem "$out/images/*" -File -Include *.exe,*.dll | Select-Object -ExpandProperty FullName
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

To check late-bound framework SSPI names, compile the standalone probe
in the x86 developer shell. Use 0x0502 and 5.02 for x64. Run the resulting
executable on each test OS. The probe compares addresses with the exports
of the system DLLs. It requires the 14 common entries, reports three
version-dependent entries individually and verifies a missing name. It
does not authenticate, send traffic or imply support for a TLS version.

```powershell
cl /nologo /EHsc /O1 /MT /D_WIN32_WINNT=0x0501 /DWINVER=0x0501 evaluation/WindowsLegacy/ProviderBindings.cpp /Fo:"$out/ProviderBindings.obj" /Fe:"$out/ProviderBindings.exe" /link /subsystem:console,5.01
cl /nologo /EHsc /O1 /MT /D_WIN32_WINNT=0x0501 /DWINVER=0x0501 evaluation/WindowsLegacy/ProtectedMemory.cpp /Fo:"$out/ProtectedMemory.obj" /Fe:"$out/ProtectedMemory.exe" /link /subsystem:console,5.01
cl /nologo /EHsc /O1 /MT /D_WIN32_WINNT=0x0501 /DWINVER=0x0501 evaluation/WindowsLegacy/FinalPath.cpp /Fo:"$out/FinalPath.obj" /Fe:"$out/FinalPath.exe" /link /subsystem:console,5.01
```

`FinalPath.exe` exercises the XP implementation directly, including on
newer hosts. It verifies a size query, insufficient and exact buffers,
the DOS prefix, unsupported flags, null output and an invalid handle.

`ProtectedMemory.exe` additionally checks that the legacy operation changes
the bytes and restores them on decryption, rejects an 8-byte input and an
unsupported scope, and selects the native export when present. Neither
probe reads user data.

On Vista and later, compare native key import with and without a caller
buffer. The first call reports `c000000d` on Vista SP2. The second call must
succeed in both architectures. This native control imports `bcrypt.dll`
directly and must stay out of the XP test directory.

```powershell
cl /nologo /EHsc /O1 /MT /D_WIN32_WINNT=0x0600 /DWINVER=0x0600 evaluation/WindowsLegacy/VistaKey.cpp /Fo:"$out/VistaKey.obj" /Fe:"$out/VistaKey.exe" /link bcrypt.lib /subsystem:console,6.00
```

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
For a wait error the pair stays failed. The affected mode has a null
exit code and its wait result in `wait_error` (258 for timeout). The
two elapsed times and the other mode's position are preserved. Use a
new label for a cold-boot retry and keep the original receipt.
Collection checks the staged hashes, image names, run modes and OS. The
profiles are XP x86 SP3 (`xp`), XP Professional x64 SP2 build 3790 (`xp64`),
Vista x64 SP2 build 6002 (`vista`),
Windows 7 x64 SP1 (`win7`) and Windows 8 x64
(`win8`). The launcher queries RtlGetVersion. Rebuild it before testing
Windows 8 because GetVersionEx in an unmanifested executable can also
report 6.2.9200 on newer Windows. Collection rejects ambiguous receipts.
The AppContext property probe explicitly selects UTF-8 before its first
write so that even an English XP guest can log all Chinese keys and values.
The launcher also records the guest ANSI code page. For earlier images
whose transcript differs from the UTF-8 control, collection can decode
that recorded code page and still requires exactly the same text line by
line. Invalid byte sequences or lossy conversions fail the check.
A host execution provides no evidence of an XP x64 run.
Create an empty `stop` file in the share, wait for `running` to disappear,
then unshare it. Preserve the logs and JSON before cleaning generated files.

## Interpreting results

Smoke projects and GenericReflectionCalls expect 100. Other BCL probes
expect 0. Numeric and type reflection output must match the .NET 11 reference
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
* `LegacyEvents` checks named event creation, a second open with different
  flags, and both reset modes with an explicit descriptor. `LegacyRegistry`
  deletes only its own temporary tree under HKCU, checks the sibling value
  and exercises the empty-subkey form of the framework deletion path.
* `LegacyLinks` checks that XP reports unsupported (77). On Vista or later
  `privilege-unavailable` records a missing symbolic link privilege (1314)
  separately from creating and reading a link. The test never elevates.

Run `py -B -m unittest discover -s evaluation/WindowsLegacy -v` to check
offline PE parsing and guest receipt validation without a VM.
