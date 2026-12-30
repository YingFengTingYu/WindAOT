# Managed provider integration tests

These tests exercise public .NET 11 certificate and stream APIs. See the [provider contract](../../../docs/MANAGED-TLS.md) for policy limits and tested targets. The native files in the sibling Chain and TLS experiments are excluded.

## Build the fixture and test application

Use a fresh, private test directory. Fixtures generates temporary RSA and EC keys and certificates. Keep the files local, exclude them from source control and delete the directory after testing. Do not install a test root into any trust store.

```powershell
$tool = (Resolve-Path artifacts/tool/windaot.dll).Path
$test = "evaluation/PortableTLS/Managed"
$dir = "artifacts/managed-checks"
dotnet run --project "$test/Fixtures" -c Release -- "$dir/tls-fixtures"
dotnet build "$test/Probe" -c Release -o "$dir/il"
dotnet "$dir/il/Probe.dll" "$dir/tls-fixtures" stock chain
dotnet $tool "$dir/il/Probe.dll" --platform windows --target x64 --invariant-globalization true --tls-provider mbedtls -o "$dir/project"
& "$dir/project/Build.ps1" -Arch x64 -Jobs 3 -Configuration Release -BuildDirectory "$PWD/$dir/native"
$exe = "$dir/native/bin/Probe.exe"
& $exe "$dir/tls-fixtures" portable chain
& $exe "$dir/tls-fixtures" portable policy
& $exe "$dir/tls-fixtures" portable keys
python -B "$test/check_wire.py" "$dir/tls-fixtures" "$dir/il/Probe.dll" $exe
```

Repeat in new directories with `--no-ildiet`. With `--tls-provider system`, use `stock chain` and add `--native-mode stock` to the wire command. With `--tls-provider disabled`, run `disabled chain` and `disabled policy`. For the curl guard, build `Http/Http.csproj`, export its DLL with `--portable-http --tls-provider disabled`, compile it and run `python -B evaluation/PortableTLS/Managed/check_http.py <path-to-Http.exe>`. The test server binds only to an ephemeral IPv4 loopback port and counts actual connections.

The wire test connects two child processes with anonymous pipes. The first name in `--pair` identifies the client. Filter individual cases with `--version 12`, `--key rsa`, `--mode async` or `--case name`. The harness checks exit codes, payloads, peer identity and specific rejection reasons. `--pair stock-stock` can establish a reference with the same fixtures. Test keys generated on Windows are loaded via a temporary user key container when required by Schannel. No key persistence is requested.

For Linux, export with `--platform linux --target x64 --crypto-backend portable --tls-provider mbedtls`, then follow the generated BUILD.md. Run the same chain, policy, keys and wire commands with the resulting executable. Report missing primitive support separately. A successful static provider check alone does not establish successful TLS.

## Android

Use the locked package to export the same Probe.dll with `--platform android --abi x86_64 --min-os 24 --tls-provider mbedtls --invariant-globalization true`. Build target `app` following the generated BUILD.md. Use a fresh x86_64 emulator with API 35, Android build tools 37.0.0 and JDK 21. Set `$project` and `$build` to this export and its CMake build directory. The isolated shell host uses the generated JNI entry and Android cryptography library. Use only a disposable emulator because the fixture contains unencrypted test keys.

```powershell
$serial = "emulator-5576" # select the disposable AVD
$remote = "/data/local/tmp/wa-probe"
$pal = "$project/pal/libSystem.Security.Cryptography.Native.Android"
javac --release 11 -d "$dir/classes" "$test/Android/MainActivity.java"
java -cp "$env:ANDROID_HOME/build-tools/37.0.0/lib/d8.jar" com.android.tools.r8.D8 --min-api 24 --lib "$env:ANDROID_HOME/platforms/android-37.0/android.jar" --output "$dir/host.jar" "$dir/classes/org/windaot/host/MainActivity.class" "$pal.jar"
adb -s $serial shell mkdir -m 700 $remote
adb -s $serial push "$dir/host.jar" "$pal.so" "$build/native/runtime/libwindaot_app.so" "$dir/tls-fixtures" "$remote/"
foreach ($op in "chain","policy","keys") {
    adb -s $serial shell -T "CLASSPATH=$remote/host.jar LD_LIBRARY_PATH=$remote app_process /system/bin org.windaot.host.MainActivity $remote $remote/tls-fixtures portable $op"
}
python -B "$test/check_wire.py" "$dir/tls-fixtures" "$dir/il/Probe.dll" $remote --adb-serial $serial
```

The numeric file descriptors and hex framing are limited to the test transport. They preserve binary data through Windows adb without modifying the TLS engine. For an Activity smoke test, create a folder named `public-fixtures` containing only the generated DER certificates. Export with `--android-project` in place of `-o`, adding `--content <path-to-public-fixtures> --android-argument public-fixtures --android-argument portable --android-argument chain`. Assemble and install the debug APK, then check the Activity for the result and zero exit code. Stop and remove the disposable AVD.

Run [check_android_crypto.py](../../RuntimePacks/check_android_crypto.py) to check the three locked ABIs, a relocated external pack and missing capabilities. Run [check_crypto.py](../../RuntimePacks/check_crypto.py) to inspect the Linux dispatch and native import inventory with no target execution.
