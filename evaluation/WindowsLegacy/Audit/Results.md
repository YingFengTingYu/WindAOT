# Win32 desktop compatibility evidence

This snapshot covers the portable .NET 11.0.1 pack and the desktop
runtime. Reproduce the [test builds and guest runs](../README.md) and
the [static inventory](README.md) separately. The integrated suite used
the CLI at `a561a86d`, MSVC 19.16, C++11, `/MT`, SDK 10.0.26100 and the
10.0.17763 static UCRT. A subsequent check of the same images used the
deployment rules at `e6bc5617`. The optional XP Mbed TLS build and
the dynamic DLL and callback probes are separate from the main counts.

## Builds and loader checks

For each architecture, all selected programs completed the managed build,
C++ export, configuration, compilation, link and PE checks. The image
count includes the P/Invoke companion DLL and excludes linker fixtures.
Catalog resolutions count one check per import for each applicable guest.
Both architectures used four matching process profiles. The x86 catalogs
on 64-bit hosts used WOW64.

| CPU | Minimum | Programs | Images | Direct imports | Delay imports | Catalog resolutions |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| x86 | 5.1 | 84 | 85 | 12,619 | 0 | 50,476 |
| x64 | 5.2 | 84 | 85 | 12,874 | 0 | 51,496 |

All direct imports in these images resolved. The comparison includes
forwarders and the collected API set mappings. It cannot establish
that an API behaves correctly or that an optional path ran. The XP
builds use the explicit minimum. The default desktop floors remain
6.1 on x86 and x64, 6.2 on ARM32 and 10.0 on ARM64.

## Execution

Each row counts the 84 programs plus a single-processor run of the same
`Exceptions` executable. Each pair covers incremental collection off and
on. The five guests ran 680 pairs and passed 641. The modern host ran
another 170 pairs with the same XP-targeted images and passed 164.
The two XP guests each ran their native architecture.

| System and process | Pass | Unsupported | GC prerequisite | No privilege | Timed out | Other failures |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Windows host (26300), x86 | 82 | 0 | 1 | 1 | 0 | 1 |
| XP SP3, x86 | 77 | 6 | 1 | 0 | 0 | 1 |
| Vista SP2, x86 | 80 | 1 | 1 | 1 | 1 | 1 |
| Windows 7 SP1, x86 | 81 | 1 | 1 | 1 | 0 | 1 |
| Windows 8, x86 | 82 | 0 | 1 | 1 | 0 | 1 |
| Windows host (26300), x64 | 82 | 0 | 1 | 1 | 0 | 1 |
| XP Professional x64 SP2, x64 | 77 | 6 | 1 | 0 | 0 | 1 |
| Vista SP2, x64 | 81 | 1 | 1 | 1 | 0 | 1 |
| Windows 7 SP1, x64 | 81 | 1 | 1 | 1 | 0 | 1 |
| Windows 8, x64 | 82 | 0 | 1 | 1 | 0 | 1 |

All eight guest profiles passed the dynamic generics, reflection,
thread-local, socket event, protected memory and overlapped cancellation
checks. The storage test used a 4,295,098,369-byte sparse file, an
unaligned view across 4 GiB, truncation and a mapping that grew a
17-byte file past 4 GiB. The separate native callback probes passed on
both architectures. The dynamic DLL test covered x64 only.

* `Exceptions` can require Server GC on multiprocessor systems. A 42
  exit is recorded separately. The affinity-limited checks verify the
  exception handlers without changing the multiprocessor result.
* The upstream [preinitialization case](../../NativeAotSmokeTests/windows/preinit.md)
  fails while checking private CoreLib implementation details. Its null
  reference also occurs on the modern host. The failure is retained.
* XP reports unavailable synchronous pipe cancellation, symbolic links,
  stable unicast notifications, CNG key storage for signatures, extended
  DNS record queries and HTTP Server API v2. The named DNS record probe
  also reports unsupported on Vista and Windows 7. The tests check specific
  diagnostics as well as exit 77. Ordinary host resolution, portable hashing
  and the local interface snapshot are separate checks.
* When the token cannot create a symbolic link, the test records a missing
  privilege even if the process exits successfully. No OS policy was changed.
* The Vista x86 stable unicast address query reached the launcher's
  300-second wait limit in both modes. A native x86 control found
  one of seven addresses outside the preferred state. The native
  `NotifyStableUnicastIpAddressTable` call returned `ERROR_IO_PENDING`.
  After 120 seconds without a notification, cancellation succeeded.
  After a cold boot, the unchanged x86 `LegacyUnicast` program completed
  in 140 ms and 62 ms. This retry is outside the table. The initial
  failure remains unresolved.
  The Vista x64 query completed in both modes.
* On Windows 7 the same query took 65,115 ms on x86 and 65,099 ms on x64
  on the first run. The second runs took 31 ms and 15 ms respectively.
  These measurements cover a long wait as well as a quick return.
* The optional Mbed TLS tests used the functional changes in `09b947fb`.
  Both XP guests exercised system entropy, a forced failure and address
  parsing. Each ran 36 client scenarios in each GC mode over relayed byte
  streams with a host peer. Across both guests there were 32 valid
  exchanges and 112 expected rejections, covering TLS 1.2 and TLS 1.3.
  These runs do not measure the capabilities of the system TLS provider.

## Managed inventory

For each desktop RID the scan covered 181 assemblies and six WindAOT
adapters. It found 1,291 x86 and 1,290 x64 ImplMap entries and 1,238
x86 and 1,237 x64 LibraryImport declarations. These totals overlap.
The table counts the distinct combinations of assembly, normalized DLL
and requested name, including identified dynamic lookups. Internal
providers, anonymous function pointers and unknown names remain in
the full inventory. Use `managed-matrix.tsv` for the underlying names
and `resolutions.tsv` for the lookup chains.

| System and process | Names | Direct | Guarded | Unsupported | Required | Unverified |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| XP SP3, x86 | 721 | 515 | 113 | 87 | 0 | 6 |
| XP Professional x64 SP2, x64 | 720 | 522 | 105 | 87 | 0 | 6 |
| Vista SP2, x86 | 721 | 653 | 42 | 26 | 0 | 0 |
| Vista SP2, x64 | 720 | 652 | 42 | 26 | 0 | 0 |
| Windows 7 SP1, x86 | 721 | 691 | 7 | 23 | 0 | 0 |
| Windows 7 SP1, x64 | 720 | 690 | 7 | 23 | 0 | 0 |
| Windows 8, x86 | 721 | 711 | 3 | 7 | 0 | 0 |
| Windows 8, x64 | 720 | 710 | 3 | 7 | 0 | 0 |

Direct means the requested name resolves. Guarded includes alternate
providers, version branches and optional probes. Unsupported refers to
the particular operation when the provider is missing. The
[managed review](Managed.md) explains the boundaries. Six CoreLib
names remain unverified on XP. They are `CreateThreadpoolTimer`,
`SetThreadpoolTimer`, `CreateThreadpoolWork`, `SubmitThreadpoolWork`,
`CloseThreadpoolWork` and `GetQueuedCompletionStatusEx`. Successful
ordinary worker and wait tests do not establish the reachability of
every native thread pool branch. Separate `ThreadPool.BindHandle(IntPtr)`
and `UnsafeQueueNativeOverlapped` probes stopped at export due to absent
intrinsic mappings, including with a modern target.

## All static checks

The complete inventory also includes earlier builds, targeted probes and
their companion DLLs. It covers 251 images with 0 delay imports. An
observation is one recorded reference or candidate. Each check compares
one observation with one applicable system and process architecture.
Repeated sites, overlapping metadata and alternative providers can
contribute multiple rows for the same name.

| Layer | Observations | Checks | Direct | Guarded | Unsupported | Required | Unverified |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| BCL declarations | 5,056 | 20,224 | 11,116 | 664 | 548 | 0 | 7,896 |
| BCL lookups and call sites | 502 | 2,008 | 58 | 32 | 30 | 0 | 1,888 |
| Archive candidates | 32,421 | 129,684 | 48,687 | 0 | 0 | 0 | 80,997 |
| Generated calls | 4,489 | 16,304 | 13,661 | 1,821 | 399 | 0 | 423 |
| PE imports | 39,266 | 154,554 | 154,554 | 0 | 0 | 0 | 0 |
| Native sources | 21,841 | 87,364 | 79,091 | 733 | 140 | 0 | 7,400 |
| Total | 103,575 | 410,138 | 307,167 | 3,250 | 1,117 | 0 | 98,604 |

The unverified column includes internal modules, names supplied at runtime,
indirect calls, application imports and ambiguous archive references.
The audit identified no remaining WindAOT loader dependency requiring
an implementation in this set. Unverified paths and application-owned
code still need separate review. Match `inventory.tsv` IDs to
`resolutions.tsv` to inspect individual results and forwarders.

## Native source and archives

The [source review](Native.md) covered 1,432 files per architecture,
including conditional branches, templates and bundled components.
The 13 archive configurations contain 141 inputs (97 distinct hashes)
and 25,993 object occurrences. They include the v141 XP desktop
runtime, invariant globalization, dynamic TLS for a desktop DLL, v143
Windows 7 builds, optional Mbed TLS and the v145 CRT inventory.
Archive strings and SDK symbol matches can be ambiguous. A symbol in a
discarded object is not evidence of a loader dependency.

For example, v141 `libcpmt.lib` contains `sharedmutex.obj`. XP lacks
the six SRW lock names it references. Vista provides the shared and
exclusive pairs but lacks the two try-acquire functions. The
[deployment fixtures](../../DeploymentWindows/Check.cmake) check the
version boundaries. Final PE imports and optional runtime probes are
evaluated independently.

There was no Windows 8.1, ARM32, ARM64 or phone guest execution in this
matrix. Win32 desktop evidence does not certify other Windows app models.
