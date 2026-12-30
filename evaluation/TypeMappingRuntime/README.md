# Executable .NET 11 interop type maps

Run with PowerShell 7, the .NET 11 SDK, CMake, Ninja and a configured native
compiler. On Windows use a Visual Studio developer shell with Windows SDK
headers, libraries, `rc.exe` and `mt.exe` available.

```powershell
pwsh -File evaluation/TypeMappingRuntime/Verify.ps1 -Output D:/qa/maps-fresh
```

Add `-CompareNativeAot` to publish the separate CatchOracle test with the
installed NativeAOT toolchain and compare the same IL under CoreCLR and
WindAOT with and without ILDiet. The test uses the application DLL from
the ILC response file and checks both native results and generated rows.
The optional test requires the .NET 11 NativeAOT pack for the host RID.
The SDK reports IL2026 for conditional map attributes. The broader probe
uses a generic group parameter, which ILC diagnoses with IL2124, so only
the direct, closed group lookup is used for the NativeAOT comparison.
To add this comparison to a completed run without rebuilding the runtime,
run `CompareCatch.ps1 -Output` with the existing verification directory.

The output directory must be new. The driver calls
`TranspileDriver.RunConsole` with the probe assembly's name as
`TypeMapEntryAssembly`. This enables the same path as an SDK-supplied map
entry without requiring an Android project. The test runs a single DLL
under CoreCLR and through WindAOT with ILDiet and the C++11 runtime. It
compares the complete output and checks the generated map rows.

The probe covers closed generic groups, case-sensitive and Unicode keys,
empty and null keys, absent keys, array identity, a constructed generic base,
one-way queries, and unsupported dictionary members. The first proxy's
constructor allocates a second source. Its proxy has no direct reference
from the caller and is instantiated through `Activator.CreateInstance(Type)`.
Successful interface calls return 11, 22 and 33. An unallocated type token
must not add its associated proxy. A type used only in a catch clause
retains the conditional external entry for its exception proxy.
The same catch clause alone cannot enable a construction-dependent row.

The tested CoreCLR and Android CoreCLR 11.0.1 implementations dispatch
`TypeMapping.GetOrCreate…` to `TypeMapLazyDictionary.Create…`. WindAOT runs
the public generic IL. It replaces the module reader and factory below it
with a managed read-only view over native rows. The rows hold type-info
addresses and string pool indices. A hit materializes the corresponding
runtime Type. NativeAOT uses a different reader for its own native blob.

The general reflection analyzer may report unknown `Activator` inputs at
these sites. The map-specific dependency selects their public default
constructors and reflection invokers. No application preservation file
or extra reflection roots are used. This console test does not verify
Android packaging, JNI or on-device lifecycle.
