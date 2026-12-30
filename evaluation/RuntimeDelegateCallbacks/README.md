# Runtime delegate callbacks

These Windows x64 probes compare .NET 11.0.1 CoreCLR, official NativeAOT
and WindAOT on the same application DLL. The IL3050 warning is intentional.
The main probe calls the non-generic overload through one no-inline method
whose argument has static type `Delegate`. It checks simultaneous instance
callbacks, pointer reuse across GC and overloads, reverse identity, high
pointer bits, mixed integer and floating-point arguments, and an actual
Win32 thread entering managed code through a StdCall function pointer.

Use PowerShell 7 in a Visual Studio developer shell with .NET 11, CMake
and Ninja. Run from the repository root with a fresh output directory
and the path to the WindAOT tool.

```powershell
$tool = 'D:/tools/windaot.dll'
$root = 'D:/qa/callbacks'
foreach ($name in 'RuntimeDelegateCallbacks','Plain') {
    $dir = "$root/$name"
    $src = 'evaluation/RuntimeDelegateCallbacks'
    $project = if ($name -eq 'Plain') { "$src/Plain/Plain.csproj" } else { "$src/$name.csproj" }
    dotnet publish $project -c Release -r win-x64 -p:PublishAot=true --artifacts-path "$dir/artifacts" -o "$dir/aot"
    $il = "$dir/artifacts/bin/$name/release_win-x64/$name.dll"
    dotnet $tool $il --platform windows --target x64 --jobs 1 -o "$dir/cpp"
    cmake -S "$dir/cpp" -B "$dir/build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DDN2CPP_JAVA_MARSHAL=OFF
    cmake --build "$dir/build" --target program --parallel 1
    & "$src/Compare.ps1" $il "$dir/aot/$name.exe" "$dir/build/bin/$name.exe"
}
```

The main probe's 15 output lines agree between NativeAOT and WindAOT.
CoreCLR accepts an address for a callback taking `Span<int>`. Both AOT
tools reject this delegate with `NotSupportedException`. The probe never
invokes the unsupported signature. That delegate also lacks an explicit
calling-convention attribute, so the result does not isolate the reason
NativeAOT omitted its stub.

The isolated Plain project deliberately has no `UnmanagedFunctionPointer`
attribute, generic interop call or reverse lookup that could select an AOT
stub. On this input NativeAOT throws `NotSupportedException` when the address
is requested. CoreCLR and WindAOT successfully call the pointer using the
default unmanaged convention. The checks record these observations for
this toolchain. Windows x64 alone cannot establish x86 stack cleanup,
Android JNI attachment, or support for every delegate signature.
