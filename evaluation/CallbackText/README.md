# Typed callback strings

Build the companion in an x64 MSVC developer shell.

```powershell
$out = New-Item -ItemType Directory -Force artifacts/callback-text
$src = Resolve-Path evaluation/CallbackText/Native.cpp
dotnet build evaluation/CallbackText -c Release -o "$out/il"
dotnet publish evaluation/CallbackText -c Release -r win-x64 -p:PublishAot=true -o "$out/sdk"
Push-Location $out
try {
    cl /nologo /LD /O2 /W4 /WX /EHsc $src /Fe:CallbackInterop.dll
    Copy-Item CallbackInterop.dll sdk
    Copy-Item CallbackInterop.dll il
    & ./sdk/CallbackText.exe
} finally { Pop-Location }
```

Export the IL for win-x64 with the pinned runtime pack. Copy the same DLL next to the WindAOT executable. SDK NativeAOT 11.0.1 and WindAOT passed 16 checks and returned 100. WindAOT also passed with ILDiet and reflection trimming off. Both GC modes were exercised.

The typed callback borrows its string argument, including stack storage and null. A single imported native function retains its address during export. A managed callback returned by native code resolves to the original delegate. The test covers an explicit UTF-8 override, a Unicode Cdecl signature, an ANSI StdCall signature, last-error capture and null propagation. The pinned NativeAOT `DelegateMarshaller` writes back a null delegate for a null pointer. CoreCLR 11.0.1 stopped at that assertion after 13 passes.
