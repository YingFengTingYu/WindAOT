# Interface map regression

Build `dotnet build evaluation/InterfaceMap -c Release`. Run the managed DLL on
CoreCLR and convert the same DLL with WindAOT. Expect 23 identical PASS lines
and exit 100. Repeat with `--no-ildiet --reflection-trim-level none` and run
each native build with `DN2CPP_GC_INCREMENTAL=0` and `1`.

This checks method definitions, invocation, array identity and exceptions as
well as forwarded Type arguments. The compiler retains maps for observed
closed receiver and interface pairs, including pairs that cross direct calls.
A valid pair not retained by static analysis reports PlatformNotSupportedException.
The original FrameworkStrings/Baseline project separately checks the CoreLib
message for generic SZ-array interfaces through the full CLI.
