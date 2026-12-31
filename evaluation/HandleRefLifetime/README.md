# HandleRef marshalling

In an x64 MSVC developer shell, build the managed test and native companion.

```powershell
$out = New-Item -ItemType Directory -Force artifacts/handle-ref
dotnet build evaluation/HandleRefLifetime -c Release -o $out
$source = Resolve-Path evaluation/HandleRefLifetime/Native.cpp
Push-Location $out
try {
    cl /nologo /LD /O2 /EHsc $source /Fe:HandleInterop.dll
    dotnet HandleRefLifetime.dll
} finally { Pop-Location }
```

Convert the same DLL with WindAOT for win-x64. Copy HandleInterop.dll next to the native executable. The Microsoft NativeAOT control also needs this companion next to its published executable. Expect seven PASS lines and exit code 100.

The two native callbacks force collections and check weak references to both owners. The test covers by-value parameters, including a null wrapper, pointer-width high bits, a void return and Win32 last-error capture. No check requires an object to become collectible immediately after the call.
