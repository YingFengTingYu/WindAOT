# Win32 compatibility evidence

Run the collectors on a verified WindAOT pack, the exact libraries used
by the build and a reference installation of each target OS. Keep the
raw files for that run. A declaration, a member of a static library,
an import of a linked image and a call made at runtime are four
different observations.

Use the [managed import review](Managed.md) to interpret framework and
adapter declarations and the [native source inventory](Native.md) to
include conditional C/C++ paths and dynamic resolution sites. Both
reviews apply to desktop framework defaults. Always inspect the final
link for explicit binding or toolchain choices.

## Managed input

```powershell
py -B tools/Bcl/pack.py verify $pack
dotnet run -c Release --project evaluation/WindowsLegacy/Audit -- $pack "$out/managed.jsonl" $toolDirectory
```

Each JSON line identifies a file by its assembly name, target list and
SHA-256. Identical layers shared by several RIDs are scanned once.
The optional last argument adds the six managed adapters from the CLI
build. The scanner uses `PEReader` and checks the count against the
entire `ImplMap` table. It reads `LibraryImportAttribute` separately,
including wrappers that call generated imports with a different ABI.
The effective `searchPath` is the method-level policy, then the assembly
default, or null when neither has a search path attribute. Check the
generated import itself before applying any System32-only rule.
The two counts overlap. The output includes metadata tokens, signatures,
immediate callers by local MethodDef, annotations, platform checks,
relevant catch regions and evidence from one more level of callers.
Indirect calls, symbol lookups and module loads have separate records
including IL offsets. A string in `nearbyLiterals` is only a candidate.
A nearby OS check does not establish that it guards a call. Calls across
assembly boundaries, delegates and runtime-supplied names may need manual
review. These records do not establish AOT reachability.

## Object files and import libraries

```powershell
$archives = @("$build/native/runtime/dn2cpp_runtime.lib", "$vc/lib/x86/libcmt.lib", "$ucrt/x86/libucrt.lib")
py -B evaluation/WindowsLegacy/Audit/coff.py --arch x86 --out "$out/coff-x86" --sdk "$sdk/um/x86" @archives
```

Supply all selected archives, including the GC, compression, network,
security, CRT, STL, vcruntime and delay-load libraries. Run separately
for each toolset, architecture, runtime variant and SDK. The reader
handles ordinary COFF, bigobj, short import objects and alias-only
members. It preserves SDK hashes, object identities, symbol decoration,
directives and string candidates in members with `GetProcAddress`.
`sdk-symbols.tsv` contains the complete name index of the selected SDK
libraries before any project references or definitions are applied.
Provider alternatives in SDK import libraries are ambiguous until
linking. A static reference may be removed by the linker or resolved
within the build. Review any `unverified` member, including an unsupported
LTCG representation. Use the [Microsoft PE/COFF specification](https://learn.microsoft.com/windows/win32/debug/pe-format)
for the archive and short import formats.

## Guest reference tables

```powershell
# In an XP-capable x86 developer shell with a matching static CRT
& evaluation/WindowsLegacy/Audit/CompileCatalog.ps1 -Arch x86 -Out "$out/catalog-x86"
# Inside the reference guest, in a local copy of the resulting bin folder
cmd /c "ExportCatalog.exe > catalog.tsv"
# Back on the host
py -B evaluation/WindowsLegacy/Audit/catalog.py "$out/xp-x86/catalog.tsv" --arch x86
```

Repeat from an x64 developer shell for x64 guests. The x86 reader on
64-bit Windows uses the normal WOW64 system-directory redirection. The
file machine field is checked before any exports are accepted. Keep the
OS build, service pack and architecture with each result. The legacy
guest runner can record these and collect two independent logs from
the same `bin` payload. Require identical results on a stable system.
For an independent check on the *same* installation, pass `--compare`
with the matching System32 or SysWOW64 directory to the Python reader.

`modules.txt` is an input list, not a minimum-version table. Add new
providers here when extending the audit. The collector opens only
system-directory files as data and follows forwarder module names.
It preserves ordinal-only exports, aliases and holes. A missing file,
an export absent from an available file, an unreadable image and a
missing reference are distinct. API-set contracts may be resolved by
the OS loader without a physical DLL. SxS providers can also require
an independent loader check. Never substitute the host's DLLs or claim
execution based on the presence of an export.

## Optional loader evidence

```powershell
Get-Content "$out/xp-x86/catalog.tsv" | Where-Object { $_ -match '^module\s+(api|ext)-ms-win-' } |
    ForEach-Object { $_.Split("`t")[1] } | Sort-Object -Unique | Set-Content "$out/contracts.txt" -Encoding Ascii
& evaluation/WindowsLegacy/Audit/CompileCatalog.ps1 -Arch x86 -Out "$out/map-x86" -Contracts "$out/contracts.txt"
# In this probe's bin directory inside the same guest
cmd /c "ContractHosts.exe > hosts.tsv"
# Back on the host
py -B evaluation/WindowsLegacy/Audit/catalog.py "$out/xp-x86/catalog.tsv" --arch x86 --contracts "$out/xp-x86/hosts.tsv"
```

The separate probe asks the system loader to map only API-set names,
with `LOAD_LIBRARY_SEARCH_SYSTEM32`. If the loader rejects the flag with
`ERROR_INVALID_PARAMETER`, the probe first checks for an already loaded
host by contract name. Otherwise it retries the absolute system path and
records the resulting mapping or error. No relative search is used.
Even a successful mapping still needs
the exact entry point in the corresponding exported table. Check for
uncollected hosts and add them to the input list before drawing conclusions.

On Windows 7, a forwarder originating in Kernel32 can resolve to a
different module from a direct query for the API-set contract. Use
the following steps on each architecture when a catalog has such entries.

```powershell
py -B evaluation/WindowsLegacy/Audit/catalog.py $table --arch x86 --queries "$out/names.txt"
& evaluation/WindowsLegacy/Audit/CompileCatalog.ps1 x86 "$out/edges" -Forwarders "$out/names.txt"
# From the new bin directory in that guest
cmd /c "SystemLookups.exe > owners.tsv"
# Back on the host
py -B evaluation/WindowsLegacy/Audit/catalog.py $table --arch x86 --contracts $hosts --forwarders $owners
```

Skip the probe for an empty list. It compares the address obtained from
Kernel32 with the same named export of its owning module. No target
function is called. A successful result must match a terminal export
in the reference data. Only that named forwarder uses the observed host.

On XP Professional x64 SP2, `winhttp.dll` may be absent from System32
while the loader supplies a side-by-side assembly. Build a separate
`-WinHttpMapping` probe, run `ExportCatalog.exe` from its own bin directory
in that guest, and pass the result via `--winhttp`. This probe asks the
loader for the absolute system WinHTTP path and reads the PE table at
the selected location. It never loads a module named by the input file.
The parser rejects replacement of an existing System32 table.

Run `py -B -m unittest discover -s evaluation/WindowsLegacy -v` to check
offline fixtures, including delay imports and forwarding by ordinal.
