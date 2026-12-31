# Native ref string ownership

Build in an x64 MSVC developer shell.

```powershell
$out = New-Item -ItemType Directory -Force artifacts/ref-buffers
dotnet build evaluation/ByRefBuffers -c Release -o $out
$source = Resolve-Path evaluation/ByRefBuffers/Native.cpp
Push-Location $out
try {
    cl /nologo /LD /O2 /W4 /WX /EHsc $source /Fe:BufferInterop.dll
    dotnet ByRefBuffers.dll
} finally { Pop-Location }
```

Export the same managed DLL for win-x64 with the locked runtime pack. Copy BufferInterop.dll next to each native executable. CoreCLR 11.0.1 and WindAOT with normal and incremental collection passed eight checks and exited 100. The SDK NativeAOT 11.0.1 control passed six and failed the seventh. After the native callee freed an empty UTF-16 string and wrote a null pointer, it returned 2 and the SDK executable observed an empty string. CoreCLR and WindAOT observed null. The assertion requires null.

The native side owns the incoming allocation when it replaces the pointer. It can release or reallocate that address with the platform interop allocator. The stub releases the final address even for input-only references, which suppress managed write-back. Array elements and inline fields use separate marshallers.
