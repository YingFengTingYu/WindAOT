# By-reference P/Invoke

Run in a Windows x64 developer shell with a .NET 11 SDK.

```powershell
$out = New-Item -ItemType Directory -Force artifacts/char-interop
dotnet build evaluation/ByRefChar -c Release -o $out
$source = Resolve-Path evaluation/ByRefChar/Native.cpp
Push-Location $out
try {
    cl /nologo /LD /O2 /EHsc $source /Fe:CharInterop.dll
    dotnet ByRefChar.dll
} finally { Pop-Location }
```

Convert the same ByRefChar.dll through WindAOT and copy CharInterop.dll next to
the native executable. Each run must print the same 15 PASS lines and exit 100.
The code-unit checks include two arguments aliasing one local, a null byref,
explicit widths, independent array neighbours, and an unpaired surrogate. The
native storage test mutates the original struct through a returned reference.

Auto selects the target character width. The one-byte cases use ASCII with the
default ANSI conversion policy. Non-default best-fit or throw-on-unmappable
policies for narrow byrefs are outside this probe. This fixture does not
establish native ABI compatibility on any other architecture.
