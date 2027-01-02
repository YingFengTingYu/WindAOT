# Native Win32 source inventory

Run from the repository root with Python 3.11 or newer. Use the
[COFF and guest collectors](README.md) first. The example reads an x86
SDK inventory and two x86 guest catalogs. Substitute the paths from
your run. Repeat for each SDK, architecture and selected archive set.

```powershell
$api = 'artifacts/legacy/api'
py -B evaluation/WindowsLegacy/Audit/native.py --root . --out "$api/native/x86" `
    --sdk "$api/coff-x86/sdk.tsv" `
    --catalog "$api/xp-x86/catalog.tsv" --catalog "$api/vista-x86/catalog.tsv"
py -B -m unittest discover -s evaluation/WindowsLegacy/Audit -p test_native.py -v
```

Both input switches are repeatable. Supply at least one name index.
`--sdk sdk.tsv` records the library manifest and reads its sibling
`sdk-symbols.tsv` and `candidates.tsv` when present. At least one sibling
must exist. To select individual indexes, pass their paths directly.
An older set containing only `candidates.tsv` covers only names found in
its selected archives. Optional `--catalog` input uses `Catalog.read` to
add names missing from those indexes. Combining architectures produces
a union for discovery. For compatibility decisions, keep each target's
inputs separate and follow forwarders with the matching guest catalog.

## Output

The three files use UTF-8 and tab-delimited CSV quoting. Read them with
`csv.DictReader(stream, delimiter="\t")`. `inputs.tsv` records SHA-256
hashes for the supplied indexes. `sources.tsv` records file hashes, byte
counts and row counts, including files with no matches. Each
`native.tsv` row contains the repository path, SHA-256, one-based line,
branch history, compact expression, resolver, evidence, module and
case-sensitive export name or ordinal. The expression omits comments
and folds whitespace. Use the corresponding source hash for review.

| Kind | Meaning |
| --- | --- |
| `call` | Source call with a possible provider in an input index. |
| `reference` | Address expression or bare loader function used as a pointer. |
| `declaration` | Recognized prototype or definition. Exclude these from call counts. |
| `lookup` | Dynamic symbol request, adapter dispatch candidate or Winsock extension request. |
| `load` | Loader, module handle request or candidate on the private system DLL list. |
| `delay` | Linker delay-load option, possibly parameterized by a package. |

A call to `GetProcAddress` may have both a `call` row for the resolver
and a `lookup` row for the requested symbol. Only the resolver is a
direct-call candidate. The requested symbol may be optional. Check its
failure path and version guard in the named source. For a load or delay
record the entry field is intentionally empty. Unresolved names or
modules retain the expression and `unverified` evidence.

* `sdk`, `coff` and `coff+sdk` describe spelling matches. The scanner
  preserves alternate providers, x86 public spellings and SDK ordinal
  imports. The `-aw` suffix marks an inferred ANSI or Unicode macro.
  The `-macro` suffix covers Winsock's `FD_ISSET` expansion to
  `__WSAFDIsSet` in curl and mbedTLS.
* `catalog` indicates only a guest export spelling. `catalog-crt`
  identifies names also exported by the CRT, including common functions
  such as `memcpy` that appear in other DLLs. Verify CRT linkage from the
  actual libraries, object members and linked image.
* `literal`, `handle`, `wrapper` and `macro` identify how a dynamic
  candidate was recovered. `handle-candidate` is the GC's inferred
  kernel handle, which can also come from `VirtualQuery`.
  `dispatch-name` marks the calendar, memory and shell adapters' string
  comparisons and the private system-library list. These are candidate
  names. A particular request may select a different path.

## Coverage and limits

The scan covers native source and headers in `runtime`,
`src/WindAOT/templates` and `third_party`, including both GC trees,
curl, mbedTLS, header templates, CMake bracket-quoted code and linker
delay options. File types are listed in `SOURCE` and `BUILD` in
[`native.py`](native.py). Source paths include unselected libraries,
non-Windows code, inactive branches and code for other app models.
Confirm selected components from build inputs and COFF evidence.
The CMake delay hook depends on the package's actual native assets.
Generated application imports, including the template build's
`WindowsImports.cpp`, require the corresponding build outputs.

This is a lexical scan. Branch history uses `/` for nesting and `>`
for successive alternatives. It records directives without evaluating
them. The scanner handles simple same-file macros, stringification,
conditional expressions, local handles and reviewed WindAOT wrappers.
It does not expand SDK headers or reconstruct arbitrary C++ data flow.
Names can collide with local functions, variables, macros or intrinsics.
Compiler-generated calls, imported code outside these roots, runtime
strings, cross-file macro expansion and indirect callbacks need further
evidence. Compare source candidates to selected COFF symbols, linked
direct and delay imports, and runtime loader paths. Record actual guest
execution separately.

## Reviewing dynamic requests

[`native-policy.tsv`](native-policy.tsv) records the reviewed behavior of
specific desktop source paths on a missing DLL or entry point. Join a
known `lookup` on lower-case DLL name, exact export spelling and
repository-relative source file. For a known `load` use `@load` as
the entry key. A single key may cover several calls. Keep their
individual lines, expressions and branch conditions in the report.

Check each DLL or export chain against its own guest catalog first.
An unresolved API-set contract, a missing reference table or a read
failure leaves availability uncertain even when source review found a
fallback. Conversely an exported function can still reject the flags or
input of a particular call. Recheck the policy after source changes.

| Category | Meaning when the request cannot be satisfied |
| --- | --- |
| `guarded` | The named caller can skip an optional operation or use the documented alternative within its limits. |
| `unsupported` | The named operation explicitly fails or a caller throws for lack of the feature. |
| `required` | The selected path needs the missing function or a compatible implementation. |
| `unverified` | Evidence is insufficient to establish how the request is handled. |

Keep unresolved expressions separate. Examples include the CLR-style
P/Invoke dispatcher, `NativeLibrary.GetExport`, decorated x86 names,
Winsock provider extension pointers and names supplied by the application.
A check for a null function pointer by itself establishes no substitute
behavior. These rules never apply to direct calls, declarations, COFF
references or delay imports.

* `load_library` retries an eligible System32 request by absolute path.
  A `load` with `dispatch-name` evidence describes that search list only.
  A listed name provides no guarantee of loading. In the same header the
  actual `sspi_address` load has a separate Secur32 alternative. Below 6.1
  `resolve_pinvoke_import` selects it only for exact System32 imports in
  System.Net.Security and System.Security.Principal.Windows after the
  application resolver declines. An entry absent from both libraries
  still fails. Review each managed spelling in [Managed.md](Managed.md).
* `portable_hashes` probes `BCryptKeyDerivation` to choose a handle family.
  That policy covers this probe only. Follow the [desktop import
  emitter](../../../src/Dn2Cpp.Transpiler/CppEmitter.WindowsDesktopImports.cs)
  for individual overloads and generated `dn2cpp_win_require_bcrypt` calls.
* Missing ICU core functions disable uncached locale queries that depend
  on ICU. The sorting path can still use NLS. On XP it uses LCIDs for
  invariant or matching default locales. Unsupported locale requests
  can end in ordinal comparison and hashing with different semantics.
* The native `QueryUnbiasedInterruptTime` adapter reports failure even
  though the compiler implements `Environment.TickCount64` separately.
  Likewise, the XP `FreeAddrInfoExW` adapter throws on a miss, while the
  normal DNS worker path uses `GetAddrInfoW` and needs no Ex release.
  Keep these distinctions when combining native and managed results.

## Direct calls in source

[source-policy.tsv](source-policy.tsv) covers calls and references with
SDK or COFF evidence. Each row names one file, a provider DLL and one or
more space-separated exact symbols sharing the same rationale. Review
the preprocessor branch and the selected build configuration together.
For example, `LoadPackagedLibrary` belongs to an app target. The bundled
curl transport is unavailable on XP even though the default desktop HTTP
path works there. These decisions are separate from the reviews of
runtime probes in [native-policy.tsv](native-policy.tsv).

The SDK index can match unrelated local identifiers such as `block`
or list an alternate provider for `BCryptGenRandom`. Keep ambiguous
matches and lexical CRT candidates unverified. Test each collector's
MSVC word-size selection with the [native word probe](../../UnityGCArchitecture/README.md).
Running both incremental collection settings alone does not exercise
the alternative build. Use archive and linked image evidence for the actual
toolchain. Source reviews cannot clear delay imports or loader failures.

The emitted `dn2cpp_win_require_bcrypt` helper throws when it cannot
resolve an entry. That classification requires the reviewed desktop
crypto adapter in the same architecture's native inputs. Inspect the
managed caller separately for a higher-level fallback.
