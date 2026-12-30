# Dependent handle reachability

Build `dotnet build evaluation/DependentReachability -c Release` and convert
the resulting managed DLL with WindAOT. Run both the managed program and the
native executable. Expect the same 16 PASS lines and exit 100. Run the native
program with `DN2CPP_GC_INCREMENTAL=0` and `1`. For a development comparison
configure a second native directory with `-DDN2CPP_GC_BACKEND=upstream` when
both vendored source trees are available.

The worker creating the weak graph exits before the collection checks. This
keeps stale conservative roots from becoming the oracle. Checks include a
self-retaining cycle, a ConditionalWeakTable cycle, loss of an unrelated
dependent, replacement, two dependent edges in reverse scan order and the
loss of their last external root. A second worker reads the live chain. The
large-root and concurrent mutation cases run after the weak checks.

The collector scans atomic handle cells conditionally at the end of marking.
An object that the conservative scanner mistakes for a root can still delay
collection. A configuration that disables GC cannot test collection semantics.
The [Java bridge probes](../JavaMarshal/README.md) cover roots added after
ordinary marking.
