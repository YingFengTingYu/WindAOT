# Managed Boolean reference join

WindAOT is based on [dn2cpp](https://github.com/takuma-komatsu/dn2cpp). Its sole purpose is to support older platforms.

Pass a local Acornima 1.9.0 assembly to this probe. The DLL is not included.
Run these commands from the repository root, with a built Windows x64 tool
and a fresh output directory. The last step can reuse an AOT-only runtime
export by passing `-RuntimeExport <path-to-dn2cpp-targets.cmake>`.

```powershell
$dll = (Resolve-Path 'path/to/Acornima.dll').Path
$out = (New-Item -ItemType Directory artifacts/parse-join).FullName
$tool = (Resolve-Path src/WindAOT/bin/Release/net11.0/windaot.dll).Path
dotnet build evaluation/ILStack/Parser -c Release -m:1 "-p:AcornimaPath=$dll" -o "$out/input"
dotnet "$out/input/Parser.dll" > "$out/managed.txt"
dotnet $tool "$out/input/Parser.dll" --jobs 1 --platform windows --target x64 --no-ildiet --check --report "$out/report"
if (!$? -or !(Select-String "$out/report/s0-bodies.tsv" -SimpleMatch "Acornima.Parser`tParseExprAtom`t")) { throw 'Missing parser coverage' }
dotnet $tool "$out/input/Parser.dll" --jobs 1 --platform windows --target x64 --no-ildiet -o "$out/cpp"
& "$out/cpp/Build.ps1" -Arch x64 -Jobs 1 -BuildDirectory "$out/native"
& "$out/native/bin/Parser.exe" > "$out/native.txt"
if (!$? -or (Get-FileHash "$out/managed.txt").Hash -ne (Get-FileHash "$out/native.txt").Hash) { throw 'Parser output mismatch' }
```

In Acornima 1.9.0, `ParseExprAtom` selects a reference to a Boolean local
or to a Boolean field when parsing an array. The CLI branches at offsets
`062a` and `062f` join at `0634` and save the reference in a Boolean byref
local. The next instructions read and write a single byte. Both incoming
addresses therefore require the Boolean storage width, including when
the compiler keeps a local as a promoted 32-bit integer. The local's low
byte is at the opposite end of that slot on a big-endian machine.

The external parser exercises sparse arrays, nested arrays and assignment
patterns. The probe only parses source text.
