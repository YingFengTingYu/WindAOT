# Win32 compatibility evidence

See the [desktop audit and execution results](Results.md) for the tested
toolchain, guest architectures, counts and open issues.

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

## Check the generated resolver sites

Collect before pruning exported sources. Each input is an export directory
containing `windaot.json`. Keep the project name equal to the case name
in the suite when the program has private DLLs.

```powershell
$audit = "evaluation/WindowsLegacy/Audit"
$projects = Get-ChildItem $suite -Filter windaot.json -Recurse |
    Where-Object { $_.Directory.Name -eq "generated" } | ForEach-Object DirectoryName
py -B "$audit/emitted.py" --arch x86 --out "$out/calls.tsv" @projects
```

The index preserves name spelling, effective library search flags, assembly,
code location, generated source SHA-256 and the expression. Parameterized
names stay unresolved. For x86 WinAPI and stdcall, the runtime tries the
original export, then `_name@bytes` for each spelling. The byte count uses
the **marshalled** signature. The optional layout check handles structures
passed by value. Run it separately for each such project in the x86
development environment. Use the include paths, preprocessor definitions
and packing flags of its generated C++ compilation, excluding PCH options.

```powershell
py -B "$audit/emitted.py" --arch x86 --out "$out/raw.tsv" --layout-source "$out/layout.cpp" $project
cl /nologo /c @flags "$out/layout.cpp" "/Fo$out/layout.obj"
py -B "$audit/emitted.py" --arch x86 --out "$out/typed.tsv" --layout-object "$out/layout.obj" $project
```

This reads the sizes from a dedicated COFF section without linking or
executing the program. The section includes a digest of `generated.h` and
the ordered type names. Keep the object, flags and logs with the report.
An unknown size never authorizes a match on decoration alone. Use the
typed rows in place of the same project's raw rows.

## Compare with the matching reference systems

Build a UTF-8 JSON manifest next to the inputs. All paths are relative
to the manifest. This minimal example uses a single system. Add a profile
for each OS and architecture, and include the applicable `contracts`,
`forwarders` and `winhttp` files from the collection steps above. Set
`receipt` to the guest runner's result and `system` to its first line
for a check of the OS, collector name and both process exits. The collector
header validates the **process** architecture, which may differ from
the native architecture recorded in a WOW64 receipt.

```json
{
  "schema": 1,
  "profiles": [
    {
      "name": "xp-x86", "arch": "x86", "version": "5.1",
      "system": "version=5.1.2600 sp=3 arch=0", "receipt": "xp-x86/catalog.result",
      "catalog": "xp-x86/catalog.tsv", "contracts": "xp-x86/hosts.tsv"
    }
  ],
  "managed": "managed.jsonl",
  "native": { "x86": "native/x86/native.tsv" },
  "archives": [
    { "name": "v141_xp", "arch": "x86", "directory": "coff-x86" }
  ],
  "suites": [
    { "name": "legacy86", "results": "legacy86/results.json", "calls": "calls.tsv" }
  ]
}
```

```powershell
py -B "$audit/reconcile.py" "$out/manifest.json" --out "$out/comparison"
py -B -m unittest discover -s evaluation/WindowsLegacy/Audit
```

* A `suites` entry expands every selected `run.py` case, including
  companions. Incomplete builds fail the check. Omit `calls` to inspect
  just the linked binaries.
* For other builds, `images` takes an array of objects with `name`,
  `arch`, `minimum`, `path` and `sha256`. A `companions` array can list
  additional files with `path` and `sha256`. Use a unique `group/app`
  name so a separate `calls` entry with `name` equal to `group`, `arch`,
  `minimum` and `path` can see only that app's private exports. A companion
  cannot replace a system reference.
* Omit uncollected sections for a partial audit. All evidence is compared
  against same-architecture profiles at or above its minimum. Archives
  without a `minimum` also get compared with earlier systems, which can
  identify incompatible library members. A COFF candidate is not evidence
  that the linker selected that member. For example, the MSVC 14.16
  static STL contains a `sharedmutex.obj` referencing six SRW functions
  missing on XP. Check the selected objects and PE before drawing a
  conclusion about a C++11 application.

`inventory.tsv` records every observation. Join it by `id` to
`resolutions.tsv` for each profile's chain and result. For a side-by-side
view, open `managed-matrix.tsv`. It groups named framework declarations
and lookups by assembly, normalized DLL and requested entry. Each profile
column retains every distinct classification for that spelling. A blank
cell means no matching observation. Follow the comma-separated `ids`
to see the individual signatures, spellings and lookup chains. Opaque
calls and internal providers remain in the full inventory.

`summary.tsv` and `groups.tsv` count observations, including overlapping generated methods,
repeated sites, optional calls and alternate providers. `gaps.tsv` keeps
named discrepancies. `direct` means that this spelling resolves on that
profile. It does not establish reachability or behavior. Read `guarded`,
`unsupported`, `required` and `unverified` with the rationale from the
[managed](Managed.md) and [native](Native.md) policies. Internal modules,
opaque function pointers, unrelated CRT spellings and unresolved
provider candidates must not be promoted to loader dependencies.

The check returns nonzero for unresolved direct PE imports (`blockers.tsv`),
uncovered target groups, changed reviewed inputs or new untriaged
framework, resolved native lookup and SDK/COFF source gaps
(`pending.tsv`). The [direct source reviews](source-policy.tsv) and
[dynamic probe reviews](native-policy.tsv) are independent even when
both reference the same symbol in one file. Missing delay
imports remain visible for individual review. A clean exit does not
establish complete support. In particular, inspect each `unverified`
result, test applicable guards on the target, and retain the actual
execution logs separately.

`inputs.tsv` hashes the supplied evidence and review tables.
`observed.tsv` and `unreviewed.tsv` identify review inputs by owner and
SHA-256. Verify changed files, new overloads, branches and adapters
before editing `reviewed.tsv`. Never automatically accept the observed
table. Emitted framework policies additionally require a matching
assembly, module spelling, entry, architecture, search policy and
character set in a reviewed ImplMap. No policy can waive a missing
direct PE import.
