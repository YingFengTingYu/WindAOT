# Managed Win32 import review

[managed-policy.tsv](managed-policy.tsv) records the evidence for the Windows
imports that need individual review. Use it with the [collector](README.md),
the [matching runtime sources](../README.md#build-and-inspect) and a catalog
from the target OS and architecture. The policy describes desktop WindAOT,
with the standard framework bindings, no application resolver taking over
an import, and no explicit direct binding overrides. Recheck it for a new
pack, a new emitter, another application model or a different CRT.

## Reading a result

Join on the case-folded module with a `.dll` extension, the case-sensitive
entry point and the assembly name. Keep the raw spelling, RID, method token
and signature in the inventory. Several rows can share a Win32 entry point,
and one row can cover multiple managed overloads. Where coverage differs
within a row, the evidence identifies the gap.

* A complete same-architecture export chain establishes symbol availability.
  Actual arguments, supported flags, status codes and behavior need separate
  checks. The table also covers unsuffixed declarations such as `MoveFile`.
* `guarded` identifies the named path where a managed branch, a compiler
  substitution or a runtime adapter handles the missing entry. Its limits
  matter. For example, the XP adapter can cancel tracked pipe and socket
  requests but cannot cancel ordinary disk I/O.
* `unsupported` identifies a feature explicitly excluded, a rejected
  signature, or an operation reporting an unavailable provider. Inspect the
  caller's handling of the failure separately.
* `required` means the selected path needs the missing operation or an
  equivalent implementation. Some paths require an optional provider only
  on first use. An eager binding can fail before any provider check runs.
* `unverified` retains unresolved questions about selection or behavior.
  A missing catalog, unreadable image, unresolved contract or incomplete
  forwarding chain also leaves availability unresolved.

The review covers 181 framework assemblies per Windows RID and the six CLI
adapters. The four RIDs share identical files. Counting each distinct file
once gives 3,228 `ImplMap` and 3,175 `LibraryImport` records in this pack.
The latter overlap the generated imports. Grouping the effective imports by
the three fields above gives 709 system and CRT keys and 588 module/name
pairs. The x86 subset has all 709 keys. The x64 subset has 708 and omits
`IsWow64Process` in CoreLib. The other 510 keys target QCall, hostpolicy, the
globalization and compression libraries, or WindAOT HTTP and security
adapters. Keep these in the inventory and follow their platform dependencies
on the native side.
Only x86 and x64 have downlevel reference systems in scope.

## Checking the binding

1. Start with the `ImplMap` token in the identified file, including generated
   `g____PInvoke` methods. Follow the wrapper and its callers to the branch
   which actually selects the call. Platform annotations and nearby version
   tests alone give no such guarantee.
2. Reproduce [Compilation.ReadPInvoke and IsDirectPInvoke](../../../src/Dn2Cpp.Transpiler/Compilation.cs)
   with the original module casing and framework identity. Desktop framework
   imports can bind eagerly to `kernel32.dll`, `ntdll.dll`, `ole32.dll`,
   `BCrypt.dll`, `ws2_32.dll`, `advapi32.dll`, `iphlpapi.dll` and `secur32.dll`.
   Check entry-specific rules for the CRT, address waits, calendar data and
   `BCryptHash`, `BCryptEncapsulate` and `BCryptDecapsulate`. A managed
   provider guard cannot protect a retained eager import.
3. For each [DesktopImportFloor](../../../src/Dn2Cpp.Transpiler/CppEmitter.WindowsDesktopImports.cs)
   match, check the target `_WIN32_WINNT`, convention, result and parameters
   against the generated native ABI. The desktop targets here use `0x0501`
   for XP x86, `0x0502` for XP x64, `0x0600` for Vista, `0x0601` for Windows 7
   and `0x0602` for Windows 8. Use the enum's `value__` field, parameter
   marshalling descriptors and `UnmanagedCallConvAttribute`. For example,
   `Interop.BOOL` is signed 32-bit, `FileCompletionNotificationModes` is a
   byte and the seven `ucrtbase.dll` calls specify Cdecl. Check x86 stack
   cleanup. For desktop MSVC with static CRT, inspect the final PE for
   dependencies brought in by the selected CRT objects.
4. For lazy imports check [resolve_pinvoke_import](../../../runtime/core/dn2cpp_marshal.cpp)
   and the [desktop loader](../../../runtime/core/platform/windows/dn2cpp_desktop_library.h).
   The framework SSPI, LSA, memory, shell, version and calendar adapters
   require the exact declarations and System32 policy. The reviewed generated
   imports carry `0x800`. Some other methods carry `0x802`, which includes the
   assembly-directory search. Below 6.2 a rejected System32-only load with
   `ERROR_INVALID_PARAMETER` can retry a known DLL by absolute system path.
   Windows Auto spelling probes the W name first. The VB declaration of
   `LCMapString` fails marshalling even though `LCMapStringW` exists.
5. Check ordinary and delay imports of every linked image independently.
   A retained direct reference can defeat a source-level fallback. Guest
   execution must cover the relevant branch before claiming runtime support.

## Named lookups and indirect calls

The eight literal `NativeLibrary` export names in this pack resolve as follows.
See `TryEmitNativeLibraryGetSymbol` for the lowering to the native resolver.

| Caller in the runtime sources | Lookup and behavior |
| --- | --- |
| `Path.Windows.cs`, `GetGetTempPathWFunc` | Try Kernel32 `GetTempPath2W` and require `GetTempPathW` on failure. |
| `DateTime.Windows.cs`, `GetGetSystemTimeAsFileTimeFnPtr` | Require Kernel32 `GetSystemTimeAsFileTime`. Try `GetSystemTimePreciseAsFileTime` and compare clocks before adopting it. |
| `RuntimeInformation.Windows.cs`, `OSArchitecture` | Try Kernel32 `IsWow64Process2`. Use `GetNativeSystemInfo` if the entry is absent. |
| `NameResolutionPal.Windows.cs`, `SupportsGetAddrInfoAsync` | Try Ws2_32 `GetAddrInfoExCancel` before selecting overlapped name resolution. Vista's `GetAddrInfoExW` alone is insufficient. `Dns.cs` can dispatch synchronous lookup on a worker. |
| `MsQuicApi.cs`, type initializer | Try the application provider `msquic.dll`. Missing library sets an unsupported reason. A loaded provider must supply `MsQuicOpenVersion` and `MsQuicClose`, then a compatible function table. |

`DynamicWinsockMethods.cs` obtains AcceptEx, GetAcceptExSockaddrs, ConnectEx,
DisconnectEx, WSARecvMsg and TransmitPackets through `WSAIoctl` with extension
GUIDs. The provider must return the requested pointer or the lookup throws.
`calli` also covers COM vtables, provider callbacks and runtime dispatch.
Computed names, application load contexts, configured ICU libraries and
provider dispatch tables need separate runtime evidence. Time-zone resource
loads use data files. The named-pipe impersonation error path can retry
after loading SspiCli and still reports failure if the retry fails.

## Boundaries to exercise

* `DnsResolverPal.Windows.cs` calls `DnsQueryEx` even for its synchronous
  method. The build 22000 test concerns completion timing. The separate
  `Dns` fallback above does not supply this API. The desktop adapter
  preserves the DNS import's assembly-directory and System32 search
  path, then reports an unavailable native operation explicitly.
* `HttpListener.Start` enters HTTP API v2 setup without requiring a prior
  `IsSupported` check. The WebSocket component checks for its DLL before
  creating handles. A partial provider would require individual checks.
  `LegacyHttpApi` exercises the v2 session via the timeout manager
  without reserving URLs or accepting traffic.
* Below 6.1 the SSPI adapter probes SspiCli then Secur32. Check the three
  exceptions in the table by target. `SetCredentialsAttributesW` is absent
  on XP x86, while the two identity helpers are absent on XP and Vista.
* `FoldCultureQuery` retains invariant behavior for many non-date paths.
  Windows date mode probes a limited set of calendar exports. Avoid inferring
  full NLS equivalence from successful initialization.
* A portable thread-pool choice does not prove that Windows worker or timer
  branches disappear from the image. Inspect `PortableThreadPool.IO.Windows.cs`
  independently for `GetQueuedCompletionStatusEx`. The public `ThreadPool`
  type is intrinsic. Its SafeHandle binding uses `dn2cpp_bind_io`. Do not
  assume the same lowering for the IntPtr overload or native overlapped queue.
* `Process.Multiplexing.Windows.cs` and `RandomAccess.Windows.cs` mark the low
  bit of the event handle for completion outside IOCP. On XP, the matching
  pipe calls pass an IntPtr byte-count argument to ReadFile or WriteFile.
  The [XP adapter](../../../runtime/core/platform/windows/dn2cpp_xp_io.cpp)
  tracks pending reads and writes and retires these requests on a terminal
  `GetOverlappedResult`. Check early disposal while a read is pending, normal
  completion, and cancellation on one of two requests sharing a pipe.
  Ordinary unmarked events and disk handles bypass this path.
* `HashProviderDispenser.Windows.cs` has an incremental fallback for ordinary
  hashes and HMAC. Extended providers, storage keys and other overloads
  require their own checks. Test the status from an absent provider and
  check the import table even if that feature is never invoked.

## Refreshing the table

Collect a new inventory and all matching reference catalogs. Preserve the
loader results for API sets, individual forwarders and the XP x64 WinHTTP
mapping. Group the Windows and CRT imports with a gap on any reference by
module, entry and assembly. Compare those keys and the named dynamic lookups
with the table. Review added or changed methods, including new overloads
under an existing key. Check each documented fallback's own export chain.
Update the tab-separated file by hand with a source file, symbol and reason
for each changed decision. Use `unverified` when evidence is incomplete.
Remove stale keys only after checking generated and indirect calls. Repeat
the linked-image and guest tests for the changed paths.
