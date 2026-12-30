# Android JavaMarshal bridge probe

## Windows x64 host checks

In an MSVC developer shell, the following builds the existing probe and an
independent dependent-handle chain against both real collectors. Each runs
in ordinary and incremental mode.

```powershell
foreach ($gc in 'unity', 'upstream') {
    $build = "artifacts/bridge-$gc"
    cmake -S evaluation/JavaMarshal/windows -B $build -G Ninja -DCMAKE_BUILD_TYPE=Release "-DDN2CPP_GC_BACKEND=$gc"
    cmake --build $build --target host dependent --parallel 3
    ctest --test-dir $build --output-on-failure
}
```

The test-only adapters use Windows virtual memory and a process-local semaphore.
Both probes use empty managed images. The second probe verifies that two dependent
handles preserve a peer edge, including during a nested collection, and release
the chain when the bridge clears its key. This covers the native callback ABI
on a Windows host. It does not exercise Android, JNI or ART.

## Linux host check

Run this on Linux x64 with Bash, a C compiler, a C++11 compiler and GNU
`timeout`. Supply a fresh output directory outside the checkout.

```sh
bash evaluation/JavaMarshal/run.sh /tmp/wind-java-probe
```

The script compiles both vendored collectors with the WindAOT runtime and
runs each in ordinary and incremental mode. The test executable has an empty
managed image. Its native callback reads the SDK ABI, checks the graph and
returns an explicit unreachable set. It does not run ART, JNI or an emulator.

The expected line for each run is

```text
PASS JavaMarshal SCC=2 edges=1 batches=3 weak=short,long wait=1 finalizers=1
```

The first callback collects again and finishes synchronously with no dead
peers. The second sees a cycle A ↔ B, an edge from B through ordinary objects
to C, and no edge back through C's atomic buffer. A fourth peer D has a strong
managed root. A concurrent weak reader waits while a second GC runs. Returning
A and B releases the cycle and preserves C's identity. Returning C in the
last batch clears both short and long weak handles before its finalizer runs.
The test also checks a null context, retargeting and explicit release.

## Version and ownership

The reference combination is .NET 11.0.1 with Android SDK 37.2.31.
The [CoreCLR implementation](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/System.Private.CoreLib/src/System/Runtime/InteropServices/Java/JavaMarshal.CoreCLR.cs)
uses four QCalls. The [NativeAOT implementation](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/InteropServices/Java/JavaMarshal.NativeAot.cs)
uses runtime handle imports for creation and context lookup. WindAOT keeps
the public IL and adapts these boundaries in `dn2cpp_java_marshal.h`.

| CoreCLR boundary | WindAOT contract |
| --- | --- |
| `JavaMarshal_Initialize` | Install one unmanaged callback for the process. Zero means failure. |
| `JavaMarshal_CreateReferenceTrackingHandle` | Dereference the managed object stack slot and pass the target and opaque context. Return a regular pointer-sized GCHandle token. |
| `JavaMarshal_GetContext` | Only a live tracking token succeeds. Its context may be null. |
| `JavaMarshal_FinishCrossReferenceProcessing` | Pass the original argument pointer, count and array of dead GCHandle values. A synchronous or asynchronous finish consumes the batch once. |

The [SDK peer registry](https://github.com/dotnet/android/blob/c6663f24d64147d204525b3ba0c2762c6176bfc9/src/Mono.Android/Microsoft.Android.Runtime/JavaMarshalRegisteredPeers.cs)
owns the context and its JNI control block. The
[native SDK worker](https://github.com/dotnet/android/blob/c6663f24d64147d204525b3ba0c2762c6176bfc9/src/native/clr/host/gc-bridge.cc)
performs Java reference transitions and collection. WindAOT supplies the
managed graph and never holds a JNI local reference. The callback receives
four pointer-width fields in order, component count, component array,
edge count and edge array. Components hold a count and context array. Edges
hold source and destination component indices. The callback must arrange
exactly one finish and must not wait for its own batch.

## Collector boundary

Both collectors issue `GC_EVENT_MARK_END` under the allocator lock before
mutators resume or weak links and finalizers run. WindAOT snapshots unmarked
peers and marks their closure using ordinary scanned and atomic block kinds.
The snapshot uses anonymous mappings. A registered worker waits for the lock
to be released, contracts ordinary paths, computes strongly connected
components and invokes the SDK callback outside the collector. Further
collections preserve the graph without starting an overlapping batch.

The [11.0.1 bridge](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/Runtime/interoplibinterface_java.cpp)
uses a process-wide wait for `InternalGetBridgeWait`. Ordinary handle
reads remain available to the SDK. The
[reference handle table](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/gc/objecthandle.cpp)
clears short and long weak handles when Java returns their target.
WindAOT records that clear under the allocation lock. Old weak reads observe
null immediately. New weak assignments receive a new generation. A Boehm
long link retires each clear when the object actually leaves the heap, so
address reuse cannot invalidate another object. Expired records are pruned
at the next registration or finish.

The graph remains conservative. Pointer-shaped data in scanned blocks and
stale machine roots can postpone collection. Adding a custom GC allocation
kind requires reviewing the traversal. Recheck bridge-wait names and locking
when updating the reference packs. The newer upstream runtime and Android
sources use per-object pending state and different bridge synchronization.
