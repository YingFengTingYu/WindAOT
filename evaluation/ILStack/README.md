# IL stack and interpolation probes

WindAOT is based on [dn2cpp](https://github.com/takuma-komatsu/dn2cpp). Its sole purpose is to support older platforms.

[Parser](Parser/README.md) uses an external Acornima assembly to exercise a
Boolean reference selected from two different storage locations.

The interpolation probe covers a plain struct, nested and constructed type
names, a generic caller, alignment, an ignored format, nullable values, a
custom provider, a virtual override, an IFormattable implementation and a
side effect in the interpolated expression. The negative fixture declares an
external ToString override without a managed body. Only run static analysis
on that fixture.

From a Windows PowerShell 7.4 shell in the repository root, with a built
tool and an existing x64 AOT runtime export in `$runtimeExport`, run the following commands.

```powershell
$tool = (Resolve-Path src/WindAOT/bin/Release/net11.0/windaot.dll).Path
$out = (New-Item -ItemType Directory artifacts/interpolation-check).FullName
$flags = @('--platform','windows','--target','x64','--jobs','1','--no-ildiet')
foreach ($name in 'Interpolation','MissingOverride') {
    dotnet build "evaluation/ILStack/$name" -c Release -m:1 -o "$out/$name"
    if ($LASTEXITCODE) { throw "Build failed for $name" }
    dotnet $tool "$out/$name/$name.dll" @flags --check --report "$out/report-$name"
    if ($LASTEXITCODE -ne [int]($name -eq 'MissingOverride')) { throw "Wrong check result for $name" }
}
if (!(Select-String "$out/report-MissingOverride/s0-gaps.tsv" -SimpleMatch "ExternalValue.ToString() has no managed body")) {
    throw 'Expected a missing override diagnostic'
}
$dll = "$out/Interpolation/Interpolation.dll"
dotnet $dll > "$out/managed.txt"
if ($LASTEXITCODE) { throw 'Managed execution failed' }
dotnet $tool $dll @flags -o "$out/cpp"
if ($LASTEXITCODE) { throw 'Conversion failed' }
& "$out/cpp/Build.ps1" -Arch x64 -Jobs 1 -RuntimeExport $runtimeExport -BuildDirectory "$out/native"
& "$out/native/bin/Interpolation.exe" > "$out/native.txt"
if (!$? -or (Get-FileHash "$out/managed.txt").Hash -ne (Get-FileHash "$out/native.txt").Hash) {
    throw 'Interpolation output mismatch'
}
```
