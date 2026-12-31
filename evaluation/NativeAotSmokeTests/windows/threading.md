# UnitTests threading on Windows x64

The [integrated run at 6c217496](verification.md) passed all nine UnitTests groups, including the threading checks below.

The original [BasicThreading](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/UnitTests/BasicThreading.cs)
and [Threading](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/UnitTests/Threading.cs)
groups passed in all six runs of the original UnitTests executable. Each run executed all 14 enabled registered-wait tests.
The project still **exited 1** against the required 100 on this isolated change set based on WindAOT `4a4e63f4`.
Generics, Interfaces, StackTraces and Ordering failed. Delegates, Devirtualization and MiscTests passed.
The latter two were unreachable in the [previous round](round.md).

## Controls and inputs

The [Windows runner](../windows.py) built the unmodified project for net11.0, win-x64, Release.
The SDK NativeAOT 11.0.1 control returned 100. Its MSBuild process used the linker in the x64 Visual Studio developer shell
with `IlcUseEnvironmentalTools=true` after the SDK's second vcvarsall invocation lost the system path.
The ordinary CoreCLR control returned 1. In BasicThreading it threw ThreadStateException when starting a resurrected
unstarted thread, a difference called out in the upstream test itself. Its Threading group passed.

| Input or executable | SHA-256 |
| --- | --- |
| Pinned runtime archive | `ff91e86727a1ce1cf744b25797ef7ae2046dc4c652ff8211647022d1e254fa86` |
| Managed UnitTests.dll | `6cac66952515992989f15c206c823faf424f4cf64d8221ee3c49a149b746c9ab` |
| Locked source pack manifest | `e842fb7a55cf9ae41a8b322c78dd567833495b433fba36f393703664048a0f2c` |
| SDK NativeAOT control | `f41206b2baee6ca61dc3b0dcd071415c408f9088dd79270d0051a1d024508db2` |
| WindAOT final native image | `6e6d4c4ea379666eba6192f9bfa407dbcbb6e5eee032c79060bc6d5ae02b4ee3` |

The final export used the runner's managed assembly, default ILDiet, `--reflection-discovery retained --reflection-members roots`
and the locked 11.0.1 source pack. CMake and Ninja built the Release application using an incremental MSVC runtime build.
The five changed runtime source and header files in that build matched the final export by SHA-256.
The original source hashes and managed IL hash were rechecked after each execution.

| DN2CPP_GC_INCREMENTAL | Seconds for the three native runs | Matching groups | Process exits |
| --- | --- | --- | --- |
| 0 | 11.61, 10.65, 10.21 | BasicThreading and Threading in 3/3 | 1, 1, 1 |
| 1 | 11.99, 13.74, 14.78 | BasicThreading and Threading in 3/3 | 1, 1, 1 |

## Observed progression

1. A thread could still report Unstarted when Start returned. Following [NativeAOT StartCore and StartThread](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Threading/Thread.NativeAot.cs#L356-L451),
   the creator waits for the child to publish startup after thread registration and apartment initialization.
   A fast exit also satisfies that wait. BasicThreading passed through timers and finalization.
   Threading still aborted with `0xC0000409` in a worker's CheckedWait.
2. The blocked workers used WaitOne, so none had registered a pending Task wait. A lazily started monitor
   now checks for a nonempty global queue with no dequeue for a 500 ms interval. It admits one additional dequeue
   at a time within the existing native stack limit. This borrows the progress check from the
   [portable gate](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/PortableThreadPool.GateThread.cs#L133-L185).
   WindAOT retains its own scheduling policy. It does not implement the SDK's full hill-climbing or CPU heuristic.
   The starvation test and 100,000-item chain advanced to a worker priority assertion, Normal versus AboveNormal.
3. Restoring a changed Windows thread priority between work items, as in
   [Thread.ResetThreadPoolThreadSlow](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/Thread.cs#L429-L461),
   passed WorkerThreadStateReset. The first registration then raised PlatformNotSupportedException.
4. WindAOT selects the portable pool. The public CoreLib overloads now perform timeout validation and pass their
   execution-context choice to [PortableThreadPool](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/PortableThreadPool.cs#L509-L529).
   [WaitThread](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/PortableThreadPool.WaitThread.cs)
   and [RegisteredWaitHandle](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/RegisteredWaitHandle.Portable.cs)
   own grouping, timeouts, repeated callbacks, callback counts and unregistration.
   The native runtime supplies thread identity, waits over a span of SafeWaitHandle references and high-priority dispatch.
   Host quiescence asks idle wait threads to retire and joins them before unload. Hosts must still unregister active waits.

## Focused regression runs

[ThreadIds](../../ThreadIds/Program.cs), [BlockingPool](../../BlockingPool/Program.cs) and
[RegisteredWaits](../../RegisteredWaits/Program.cs) passed on CoreCLR and SDK NativeAOT.
At each corresponding stage the focused WindAOT executable passed three times per GC setting.
BlockingPool covers two consecutive rounds where a worker beyond the original pool size also blocks before the releaser runs.
RegisteredWaits covers context flow, unsafe registration, timeouts, repeated callbacks, a semaphore and unregistration.

For host coverage, build the RegisteredWaits export in a separate CMake directory with `-DDN2CPP_SHARED=ON`.
Compile [WaitHost.cpp](../../RegisteredWaits/WaitHost.cpp) with MSVC and pass the absolute path of the resulting DLL.
The host calls the generated entry point twice, verifies bounded quiescence and a second idempotent stop after each call,
then unloads the DLL. With both GC settings the two shutdowns each joined 10 threads, both repeat stops returned 0 and unload succeeded.

The host's `--idle` option sets CoreLib's `DOTNET_ThreadPool_ThreadTimeoutMs` before loading the DLL.
It compares one entry with 20 fresh registrations separated by 200 ms, without stopping the runtime between waves.
Before native waiter cleanup the second stop joined 29 threads. The next wait thread start now reaps completed peers,
leaving at most the last retired group until the next start or quiescence. Existing Join calls pin their signal while
later calls use a shared completed signal. Failed spawns release their signal without entering the list.
The test entry collects unreachable managed change events before handle sampling, since each
[WaitThread](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/PortableThreadPool.WaitThread.cs)
owns a finalizable event. Both GC modes measured 120 handles at the first and twentieth waves, 10 joins per stop
and successful unload. CoreCLR, SDK NativeAOT and the standalone WindAOT tests passed again.
The unchanged UnitTests threading groups passed again in both modes. OS thread creation failure was reviewed in code
and was not fault-injected. Ordinary user-thread signal lifetime is unchanged.

These host runs exercised Windows x64. The upstream disabled outer-loop cases remain unverified.

## Windows process affinity and x86

MSVC Hostx64/x86 and the locked win-x86 pack built ThreadIds, BlockingPool and RegisteredWaits.
All 18 runs passed, three per GC setting for each application. `dumpbin /headers` identified all three as
`14C machine (x86)`. This was a targeted WindAOT check. The SDK controls used Windows x64.

The desktop runtime now snapshots the Windows process affinity mask at startup, following
[InitializeCurrentProcessCpuCount](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/Runtime/windows/PalMinWin.cpp#L94-L172).
Environment.ProcessorCount and the initial Task worker count use that value. An empty processor-group mask
falls back to hardware concurrency. This does not implement NativeAOT's processor-count configuration override,
full CPU-group policy or job-object rate limits. Legacy, CE and packaged Windows retain their existing path.

For the follow-up runs a separate PowerShell process set its own ProcessorAffinity before starting each
child, checked the mask, then restored the starting affinity in a finally block. The masks were `0x01`,
`0x05` and the full `0xff`. No environment override was set. BlockingPool's optional first argument checked
counts 1, 2 and 8 respectively before exercising the pool. CoreCLR and SDK NativeAOT passed on x64.
WindAOT passed all three masks under both GC settings on x64 and x86. RegisteredWaits also passed both
x86 GC settings again at full affinity.

The original [Exceptions](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/Exceptions)
entry point explicitly returns 42 on multiple processors without Server GC. CoreCLR and SDK NativeAOT
11.0.1 returned 100 with each mask. The previous WindAOT executable returned 42 even with a one-processor mask.
After the affinity change, both multi-processor configurations still returned 42. The one-processor case
reached exception filters and finally blocks, then failed on the missing AppContext_SetFirstChanceExceptionHandler
QCall in both GC modes. The GC implementation and Server GC setting were unchanged.
The [exception event follow-up](exceptions.md) covers the subsequent one-processor pass and the remaining
multi-processor prerequisite.
