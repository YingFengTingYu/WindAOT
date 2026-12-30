# Array checks and heap reference retention

Build once and run the same assembly with .NET and the tool under test.
Use an x64 MSVC developer PowerShell with CMake and Ninja for the native steps.

```powershell
$root = "$PWD/artifacts/array-gc"
dotnet build ./evaluation/ArrayGcChecks -c Release -o "$root/il"
dotnet "$root/il/ArrayGcChecks.dll"
dotnet ./artifacts/tool/windaot.dll "$root/il/ArrayGcChecks.dll" --platform windows --target x64 -o "$root/project"
cmake -S "$root/project" -B "$root/native" -G Ninja -DCMAKE_BUILD_TYPE=Release -DWINDAOT_BUILD_ARCH=x64 -DDN2CPP_GC_BACKEND=unity -DDN2CPP_USE_CURL=OFF
cmake --build "$root/native" --target app --parallel 4
$env:DN2CPP_GC_STATS = '1'
foreach ($mode in '0','1') {
    $env:DN2CPP_GC_INCREMENTAL = $mode
    & "$root/native/bin/ArrayGcChecks.exe"
    if ($LASTEXITCODE) { throw "Failure in GC mode $mode" }
}
```

Require all 92 checks, 65,536 links and 4,096 separately stored references in
both modes. Check stderr for the actual collector and mode. The allocating
thread terminates before the pressure phase. Only live heap paths should
retain its list and entries. Requested bytes depend on pointer size and
runtime object headers. Verify stable counts on repeated runs of each
WindAOT target.

The native-sized tests use indices 4,294,967,297 and −4,294,967,295 on
64-bit targets. Truncating either value to 32 bits would alias element 1.
Reads, writes and interior references must fail with IndexOutOfRangeException.
Null receivers must still raise NullReferenceException. Array construction
must raise OverflowException. The 32-bit runs use negative native operands.

The allocation sweep repeatedly creates byte arrays of lengths 0 through
512 and reference arrays of lengths 0 through 128. This spans all tiny
free-list sizes on both x86 and x64. It checks zero initialization, the
last element, and the survival of both aged and replaced arrays and their
referents across explicit collections.

For a second collector, configure into another directory with
`-DDN2CPP_GC_BACKEND=upstream`. For x86, use the matching developer shell,
re-export with `--target x86` and set `-DWINDAOT_BUILD_ARCH=x86`.
Rebuild an imported runtime when its core headers change. The verifier
rejects a mismatched header before compilation.
