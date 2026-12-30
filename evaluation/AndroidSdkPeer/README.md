# Android SDK peer and callback probe

This ordinary .NET Android project uses the SDK-generated Java wrappers for
`MainActivity` and `ProbePeer`. It requires no custom Java code, permissions,
native libraries or WindAOT APIs.

## Build the comparison pair

Use an isolated copy of this directory with no bin or obj folders. The first
build used .NET SDK 11.0.101, Android workload 37.2.31, Android platform 37,
Build Tools 37.0.0, NDK r27d and JDK 21. From the copy in PowerShell, with
the Android SDK, NDK and Java locations configured, run

~~~powershell
$project = (Resolve-Path ./AndroidSdkPeer.csproj).Path
$obj = Join-Path $PWD 'obj/Release/net11.0-android/android-x64'
$options = @(
    $project, '-m:1', '-nr:false', '-p:Configuration=Release',
    '-p:RuntimeIdentifier=android-x64', '-p:RuntimeIdentifiers=android-x64',
    '-p:PublishAot=true', '-p:AndroidPackageFormats=apk', '-p:StripSymbols=false',
    '-p:AndroidSdkBuildToolsVersion=37.0.0', '-p:AndroidSdkBuildToolsVersionForCompile=37.0.0'
)
dotnet msbuild @options -restore -t:Publish
if ($LASTEXITCODE) { throw 'NativeAOT publish failed' }
$hash = (Get-FileHash "$obj/AndroidSdkPeer.dll").Hash
~~~

Save the signed APK under `bin/Release/net11.0-android/android-x64/publish/`
and the official ILC response under `$obj/native/`. Then follow the
[SDK capture guide](../AndroidSdk/README.md) against this same copy. Keep
the configuration and RID unchanged and use a fresh capture directory.
Compare `$hash` with the SHA-256 of `managed/AndroidSdkPeer.dll` there. For
full input comparison, hash the unique `-r:` files in the official response
before capture, resolving relative paths against the project directory.
Match filenames and hashes to the `assemblies` entries in `capture.json`.

## Exercise each APK

Use a disposable Android guest matching the captured RID at API 24 or higher. Both APKs use
`org.windaot.samples.sdkpeer`. Use a fresh install for each build if signing
keys differ. Record the official NativeAOT result first. Compare the screen
after each action, including any unexpected values, exceptions or stalls.

1. Launch **SDK peer checks**. Look for `state=resumed`, `clicks=0` and
   both checks pending.
2. Tap **Run peer checks** twice, waiting for each result. The Java listener
   calls the generated managed callback. Look for `state=clicked`, one click
   per tap, `peer=same` and `java=caught + cleared`.
3. Go Home, wait until the activity stops, then return through Recents.
   For the same activity instance, resume, pause and stop should have
   advanced and the previous click count and results should remain.
   Tap once more and check that the count reaches three.
4. Finish the activity with Back. Destruction releases the JNI global
   reference. Relaunch to start a new probe.

The activity stores one explicit global JNI reference and a managed weak
reference to the peer. After two managed collections around a finalizer wait,
`PeekValue` must return that same managed instance with its counter intact.
The exception check calls Java's integer parser with invalid text, catches
`Java.Lang.NumberFormatException`, then calls the parser successfully.
The probe does not measure collection after release or detect reference leaks.
Counters are per activity instance and reset on configuration recreation
or process death.
