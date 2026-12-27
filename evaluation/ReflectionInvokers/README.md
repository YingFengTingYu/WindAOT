# Cached reflection invocation

WindAOT is based on [dn2cpp](https://github.com/takuma-komatsu/dn2cpp). Its sole purpose is to support older platforms.

This probe exercises the public CoreLib `MethodInvoker` and
`ConstructorInvoker` factories, fixed-arity calls and `Span<object?>` calls.
It does not supply an explicit reflection root. The executable target must
be retained at `Create` even when the invoker is cached before use.

The target methods force collections and check that `GC.CollectionCount(0)`
advances. One call overwrites the source array while a reference, a byref
struct containing a reference and two byref reference slots are in flight.
The return path must keep the target's ordinary array write and publish
only the byref slots. Throwing calls must leave the caller's slots unchanged.

## Windows x64

Use a new output directory and build the matching native runtime from this
checkout. An older runtime export does not provide the cached invocation ABI.
From the repository root in PowerShell 7.4 or later, run the following.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$out = (New-Item -ItemType Directory artifacts/invoker-check).FullName
dotnet build src/WindAOT -c Release -m:1
dotnet build evaluation/ReflectionInvokers -c Release -m:1 -o "$out/input"
$tool = (Resolve-Path src/WindAOT/bin/Release/net11.0/windaot.dll).Path
$dll = "$out/input/ReflectionInvokers.dll"
$options = @('--platform','windows','--target','x64','--jobs','1')
dotnet $dll > "$out/managed.txt"
dotnet $tool $dll @options --check --report "$out/report"
dotnet $tool $dll @options --no-ildiet --check --report "$out/untrimmed"
dotnet $tool $dll @options -o "$out/project"
& "$out/project/Build.ps1" -Arch x64 -Jobs 1 -BuildDirectory "$out/build"
& "$out/build/bin/ReflectionInvokers.exe" > "$out/native.txt"
if ((Get-FileHash "$out/managed.txt").Hash -ne (Get-FileHash "$out/native.txt").Hash) {
    throw 'Reflection output mismatch'
}
```

## Boundaries

The invokers use retained method descriptors and the existing typed AOT
invocation plans. Their target exceptions propagate directly, and
`Type.Missing` is a literal argument. The same fixture checks the distinct
default-value and exception-wrapping behavior of ordinary reflection.
Invalid argument counts and types, incompatible or missing receivers,
null factory inputs and invocation of an open generic method must fail.

The implementation targets these public CoreLib entry points. It does not
implement CoreCLR's private GC frame chain, generated invocation stubs,
dynamic methods or arbitrary reflection over an invoker's private fields.
Targets discovered only at run time still require normal body retention.
