# Exceptions on Windows x64

The original [Exceptions project](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/Exceptions)
**still returns 42 on this eight-processor machine**. It explicitly requests Server GC and checks that
prerequisite on multiple processors before running any exception assertions. WindAOT uses Boehm GC.
With real Windows process affinity restricted to one processor the unchanged project reached both event
handlers and returned **100**. This is supplemental coverage, separate from the default smoke result.

## Observed exits

| Child process affinity | CoreCLR | SDK NativeAOT | WindAOT GC 0 | WindAOT GC 1 |
| --- | ---: | ---: | ---: | ---: |
| Full `0xff` | 100 | 100 | 42 | 42 |
| Two processors `0x05` | 100 | 100 | 42 | 42 |
| One processor `0x01` | 100 | 100 | 100 | 100 |

The [Windows runner](../windows.py) built the managed and SDK controls from the pinned archive using
`--project Exceptions/Exceptions`. Source hashes matched after execution. These were Release net11.0 builds
using SDK 11.0.101, runtime 11.0.1 and WindAOT's locked win-x64 CoreCLR pack. The managed DLL SHA-256 was
`16ae1ab47393d0b9dfce30127f00a253d8c447b440159631181e1c5cc9b1f23b`.
The SDK NativeAOT executable SHA-256 was `2f9d7610681bf7ffff11df3eba2c7c5b391a386ff0dc7d2cc92232cc39149cfb`.
The WindAOT export used `--reflection-discovery retained --reflection-members roots`, MSVC and Ninja.
Each executable inherited its mask from a separate PowerShell process that set and checked its own affinity
before launch and restored the initial mask in a finally block. No processor-count or GC configuration
override was used. WindAOT ran with `DN2CPP_GC_INCREMENTAL` set to 0 and 1.

The original [test](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/Exceptions/Exceptions.cs)
checks that the first-chance callback receives the thrown exception before the filter runs.
Its final exception is deliberately unhandled. The test's own handler validates the exception and calls
`Environment.Exit(100)`. WindAOT now prints both handler messages with one CPU. The diagnostic stack
printed from the filter still has fewer frames and less signature information than SDK NativeAOT.

## Dispatch and independent controls

The [NativeAOT dispatcher](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/Runtime.Base/src/System/Runtime/ExceptionHandling.cs)
notifies the class library before the first handler search, including a managed rethrow.
The [NativeAOT callback](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/AppContext.NativeAot.cs)
passes a null sender. WindAOT wires the CoreCLR registration import to that managed overload.
The unhandled callback runs at the entry or worker boundary before the existing diagnostic and abort.
CoreLib's [AppContext](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/AppContext.cs#L110-L148)
owns subscriber lists, removal, event arguments and isolation of observer failures.

Build [ExceptionEvents](../../ExceptionEvents/ExceptionEvents.csproj) in Release. Its no-argument case
is part of CheckRuntime.ps1. For the two terminating cases invoke the executable directly in separate
processes with the indicated single argument. The assertions require both the output and the exit status.

| Arguments | Standard output | SDK NativeAOT and WindAOT | CoreCLR |
| --- | --- | --- | --- |
| none | `ABFABCBCC` | 0 | 0 |
| `main` | `ABFABCBCC` then `Terminating with marker` | `0xC0000409` | `0xE0434352` |
| `worker` | `ABFABCBCC` then `Terminating with marker` | `0xC0000409` | `0xE0434352` |

The trace records observers A and B, filter F and catches C. The test makes the first observer throw,
rethrows the original exception and removes observers in stages. Both terminating cases also remove an
unhandled observer and throw from another one. The surviving handler must see the original object with
IsTerminating set. Both WindAOT GC modes matched the SDK control for all three cases, including the first
stderr line naming InvalidOperationException and its original message. Native hosting modes, crash
serialization and event delivery on other architectures were outside this comparison.
