# Windows deployment checks

Run the small linker tests from an x64 Visual Studio developer shell in the repository
root. Use an unused scratch directory. The tests inspect the images without running them.
They need CMake 3.20+, MSVC and a current Windows SDK.

```powershell
cmake "-DOUT=$PWD/artifacts/windows-pe" -P evaluation/DeploymentWindows/Check.cmake
```

The fixtures cover PE32+ architecture, OS and subsystem versions, an object file,
a program with no imports, direct and delay imports, an API set, an ordinal and
a private DLL exporting a familiar function name. The test also checks
the installed template's import table against [Sources.tsv](Sources.tsv) offline.

For XP desktop DLLs the checker also examines the PE TLS directory. An image
with static TLS can pass all import checks and then fault when a thread first
accesses its data after [LoadLibraryW](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-loadlibraryw).
The same fixture must pass for Vista. This restriction does not apply to EXEs.

To check an existing executable in PowerShell, pass whole `-D` arguments in quotes.
Use `x86`, `x64`, `arm32`, `arm64` or `auto` for the target. The experimental
ARM32 desktop profile checks the Windows baseline (6.2 by default, also 6.3
or 10.0), ARMNT, a Thumb entry point and the exception
directory. Passing this check alone does not establish device or app model support.

For desktop exports the default is 6.1 on x86 and x64, 6.2 on ARM32 and 10.0 on
ARM64. Run `dotnet run --project evaluation/TargetProfiles -c Release` to check
the defaults and overrides, including `--target x86 --min-os 5.1` and
`--target x64 --min-os 5.2`. The selected version is recorded in
`windaot.json` and passed through the generated project to the PE checker.
The XP targets require SP3 for x86 and XP Professional x64 SP2 for x64.
The PE version cannot express this service pack requirement. See the
[desktop build options](../../src/WindAOT/templates/build-windows.md) and
[legacy regression procedure](../WindowsLegacy/README.md) for CRT selection,
offline DLL export checks and separate guest runs.

```powershell
cmake "-DWINDAOT_IMAGE=$PWD/app.exe" "-DWINDAOT_MIN_OS=6.1" "-DWINDAOT_CPU=x64" `
    "-DWINDAOT_DUMPBIN=$((Get-Command dumpbin.exe).Source)" -P src/WindAOT/templates/CheckWindows.cmake
```

## Interpretation

The checker reads the machine, optional header, OS version, subsystem version and
import directory presence from the [PE headers](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format).
It compares those directories with [DUMPBIN /IMPORTS](https://learn.microsoft.com/en-us/cpp/build/reference/imports-dumpbin).
Known requirements above the requested version block the build for both ordinary and
delay imports. Delay imports can affect paths that are first exercised after startup.

The table matches a case-insensitive DLL name and an exact procedure name. Its target
column records the [Windows version](https://learn.microsoft.com/en-us/windows/win32/sysinfo/operating-system-version)
at the granularity accepted by WindAOT. APIs available at or before XP are grouped
under 5.1. The checker warns about service packs and builds where major.minor alone
cannot express a requirement. Examples include
[GetEnabledXStateFeatures](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getenabledxstatefeatures)
on Windows 7 SP1 and
[GetTempPath2W](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-gettemppath2w)
on updated Windows 10 builds. Windows 10 and 11 both report 10.0.

An architecture prefix in the module column limits a row to the actual PE
machine. For example, `x64/kernel32.dll` covers `RtlLookupFunctionEntry`,
`RtlPcToFileHeader`, `RtlUnwindEx` and `RtlVirtualUnwind`. Microsoft Learn
identifies the DLL. The 5.2 entry comes from checking the XP Professional
x64 SP2 Kernel32 and Ntdll export tables (5.2.3790.3959) from the
[Microsoft x64 SP2 media](https://www.microsoft.com/en-us/download/details.aspx?id=18242).
All four forward to Ntdll on those media and in Vista x64 SP2. The x86
XP SP3 and Vista SP1/SP2 Kernel32 tables lack these exports. The checker
rejects them for those x86 targets and leaves later x86 targets unverified.
The two `unwind-*.dll` fixtures deliberately import the same names. Compare
them with the corresponding offline [DLL exports](../WindowsLegacy/README.md)
without loading either fixture.

API-set suffixes identify [contracts](https://learn.microsoft.com/en-us/windows/win32/apiindex/windows-apisets).
The table uses the documented module for each entry, including
[WaitOnAddress](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-waitonaddress).
A similarly named import from another module remains unverified.
[RemoveDllDirectory](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-removedlldirectory)
and related DLL search functions require Windows 8 for the ordinary link contract.
Microsoft describes a separate runtime lookup path on older systems with KB2533623.

The XP and Vista fixtures separate synchronous name resolution from the
extended Winsock APIs. The requirements section for
[GetAddrInfoExW](https://learn.microsoft.com/en-us/windows/win32/api/ws2tcpip/nf-ws2tcpip-getaddrinfoexw)
lists XP. For a static import we checked the actual Ws2_32.dll export
tables. XP SP3 x86 and XP Professional x64 SP2 export `GetAddrInfoW`,
`FreeAddrInfoW` and `GetNameInfoW`. Neither exports `GetAddrInfoExW`.
The Vista reference DLLs have the extended entry point. To repeat the
comparison, run the [offline export check](../WindowsLegacy/README.md)
on `xp.exe` and `vista.exe` from the linker tests with each x64 reference
directory. These fixtures are for inspection only.

The async fixture tests different requirements within one DLL. The desktop API
[FreeAddrInfoExW](https://learn.microsoft.com/en-us/windows/win32/api/ws2tcpip/nf-ws2tcpip-freeaddrinfoexw)
is available from Vista, while
[GetAddrInfoExCancel](https://learn.microsoft.com/en-us/windows/win32/api/ws2tcpip/nf-ws2tcpip-getaddrinfoexcancel)
requires Windows 8. The latter blocks a Windows 7 build even on a path the application
rarely calls. The fixture checks both direct and delay imports, and verifies the
Windows 8 floor for
[BCryptKeyDerivation](https://learn.microsoft.com/en-us/windows/win32/api/bcrypt/nf-bcrypt-bcryptkeyderivation).

The `limits` fixtures compare the actual exports for
[GetProcessWorkingSetSizeEx](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-getprocessworkingsetsizeex)
and [SetProcessWorkingSetSizeEx](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-setprocessworkingsetsizeex).
Both are present in Kernel32 on XP Professional x64 SP2 and absent on XP
SP3 x86. The desktop runtime probes the extended operations on XP and
uses the basic operations for ordinary limits. The `legacy` fixture checks
that the Kernel32 aliases of the four Psapi module queries require Windows 7.

Unknown imports, ordinal-only imports and unresolved version qualifications produce
warnings. For example, Microsoft documents
[RtlCaptureStackBackTrace](https://learn.microsoft.com/en-us/windows/win32/api/winnt/nf-winnt-rtlcapturestackbacktrace)
for user mode in Ntdll.dll. An import from Kernel32.dll remains unverified.
The checker covers the selected image only. Review separately shipped dependencies,
runtime lookups, feature probes and updates on the actual deployment system.
