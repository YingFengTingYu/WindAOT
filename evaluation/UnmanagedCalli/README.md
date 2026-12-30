# Native function pointer widths

This test checks the width of parameters and results at an unmanaged
`calli` boundary, including enums with a small underlying type. It also checks
that a managed function pointer keeps WindAOT's normal promoted calling
convention. The first native sum wraps to zero. Reading the complete return
register can instead yield 256 on x64.

Run these commands in a Windows x64 developer shell from this directory.
Use an empty work directory and a current WindAOT build.

~~~powershell
$out = Join-Path $env:TEMP "calli-$([guid]::NewGuid())"
New-Item -ItemType Directory $out | Out-Null
cl /nologo /LD /O2 /EHsc CalliProbe.cpp "/Fo$out/CalliProbe.obj" "/Fe$out/CalliProbe.dll"
dotnet build UnmanagedCalli.csproj -c Release -o "$out/il"
Copy-Item "$out/CalliProbe.dll" "$out/il"
dotnet "$out/il/UnmanagedCalli.dll"
windaot "$out/il/UnmanagedCalli.dll" -o "$out/project"
./Verify.ps1 -Project "$out/project"
cmake -S "$out/project" -B "$out/build" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "$out/build" --target app
Copy-Item "$out/CalliProbe.dll" "$out/build/bin"
& "$out/build/bin/UnmanagedCalli.exe"
~~~

For a NativeAOT reference use `dotnet publish -r win-x64 -c Release -p:PublishAot=true`
and place the helper next to that executable as well. For an exact IL comparison
use the application assembly from the NativeAOT response file for all three
runs. Each program must print the same ten values and return zero.
Verify.ps1 checks the generated signatures separately. Some native compilers
happen to extend a narrow return on their own, hiding an incorrect caller.
