# Run the JNI probe on Android Runtime

This debug application packages the original [JniProbe.java](../JniProbe.java) and the
four libraries from [check.py](../check.py). No native compilation takes place in Gradle.
Use a JDK 21 installation, Gradle 9.3.1, the Android 37 SDK and Build Tools 36.0.0.
The native probe must already have passed the [host check](../README.md) with `--ndk`.

From the repository root, set `$probeDir` to the directory containing `report.json`
and the four `libprobe-<abi>.so` files. The project uses the standard Android debug key.

~~~powershell
$project = 'evaluation/AndroidJni/Android'
$probeDir = (Resolve-Path 'path/to/check-output').Path
gradle -p $project --max-workers=1 "-PprobeDir=$probeDir" :app:assembleDebug
if ($LASTEXITCODE) { throw 'APK build failed' }
$apk = "$project/app/build/outputs/apk/debug/app-debug.apk"
python "$project/verify.py" $probeDir $apk
~~~

Use `--offline` if the Gradle plugin and its dependencies are already cached.
The build checks the Java and native inputs against the report. The verification
script compares the packaged libraries byte for byte. Keeping debug symbols
prevents stripping, and legacy JNI packaging makes the libraries available under
the installed app's native library directory.

Launch `org.windaot.jniart335/.MainActivity` on a test device or emulator running
API 24 or newer. The activity invokes the original default-package probe on a
background thread. The probe loads the extracted library by absolute path,
observes a weak reference during GC and checks exceptions and both worker modes.
The activity serializes runs across recreation because the probe shares one
static observation slot.

[Android 7 System.gc()](https://android.googlesource.com/platform/libcore/+/refs/tags/android-7.0.0_r1/ojluni/src/main/java/java/lang/System.java#1405)
can defer a request until finalization. The probe calls
[Runtime.gc()](https://android.googlesource.com/platform/libcore/+/refs/tags/android-7.0.0_r1/ojluni/src/main/java/java/lang/Runtime.java#764)
directly and checks that the object survives while a promoted local reference
is held and becomes collectible once it is released. Collection is still a
request. A VM that ignores explicit GC may fail this observation.

Count a run only when the screen displays `PASS JNI` and the library path.
A Java exception displays `FAIL JNI` and its cause. A failed native assertion
aborts the process. In that case inspect the native log and treat the run as a
failure. A successful package check alone establishes no ART runtime result.
