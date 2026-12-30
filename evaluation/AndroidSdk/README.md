# Capture .NET Android SDK inputs before NativeAOT compilation

Use an isolated project copy, including referenced projects, with fresh bin and
obj directories. This probe imports a build target through MSBuild properties.
It leaves the project file and sources unchanged. It runs the SDK's managed
compiler, trimmable type map generator, manifest merger, AAPT2 and Java compiler.
It also uses the workload's native assembler for two per-application tables.
It stops before ILC, native linking, DEX, signing or installation.

## Build with WindAOT

The 0.3.0-preview.2 kit includes the experimental capture tools under
`tools/AndroidSdk`. Run the [project wrapper](PROJECT.md) from there or
from `evaluation/AndroidSdk` in a source checkout. The commands below
assume the native launcher is on PATH. A managed development build can
use `dotnet /tools/windaot.dll` instead. Keep the capture separate so
you can export it again without rebuilding the project.

~~~text
windaot --android-sdk /work/live --check --report /work/report
windaot --android-sdk /work/live --android-project /work/gradle
gradle -p /work/gradle --offline --no-daemon --max-workers=1 assembleRelease
python -B verify_project.py /work/live /work/gradle --report /work/report --apk /work/gradle/build/outputs/apk/release/app-release-unsigned.apk
~~~

For a custom NuGet cache, add `--runtime-pack /path/to/microsoft.netcore.app.runtime.android-x64/11.0.1`
to both WindAOT commands, with the actual captured RID and version. The pack
must contain the CoreCLR implementation for the target. This path keeps
Mono.Android, Java.Interop, the generated static marshal methods, type maps
and Microsoft.Android.Runtime.NativeAOT IL. The framework assemblies for
the ILC backend are replaced with those from the matching target pack.
WindAOT supplies its own C++11 runtime, collector and Java reference bridge.
The build uses neither ILC's generated application object nor a hosted CLR.

To verify the exported JNI library's symbol policy and unwind sections,
pass `--readelf /path/to/llvm-readelf` to verify_project.py with `--apk`.
For the optional Gradle property `-PwindaotSymbols=keep` or `separate`,
supply the same value with `--symbols`. Use `--configuration debug` for a
renamed debug APK. A separate .dbg belongs in the native build's symbols
directory and must stay out of the APK.

The build instructions in the exported project's `BUILD.md`
cover tool locations, native symbols and signing. Release APKs need a developer
signature before installation. Use `assembleDebug` for a disposable test key. Use one SDK inner build per
project and ABI. The SDK 37.2.31 path accepts android-x64, android-arm64
and android-arm. Its ARM32 calling convention is armel. The standalone
Android exporter has a separate ABI matrix. There is no SDK android-x86
NativeAOT reference for this workload. Captured archives without native
link inputs can be used with `--check` only. A successful analysis does
not establish that binding, packaging or runtime behavior is correct.

See the [Android SDK peer test](https://github.com/YingFengTingYu/WindAOT/blob/main/evaluation/AndroidSdkPeer/README.md) for a small
executable comparison. On an API 24 x86_64 emulator the SDK template showed
the same UI after launch, resize and restart. With the separate peer test,
both the official APK and the WindAOT APK preserved the Java/managed peer
through collections, delivered three button callbacks around a background
transition and caught and cleared the Java exception as its exact type.
These checks do not establish full binding or cross-heap collection coverage.

## Capture one RID

Tested with SDK 11.0.101, Microsoft.Android.Sdk.Windows 37.2.31, the Android 37
platform and Build Tools 37.0.0, JDK 21, NDK r27d and Python 3.11+. Start from
this directory in PowerShell 7. Set the project path to the **copy**, with
the Android SDK and JDK configured as for a regular Android build. Run the
restore against the project's normal trusted sources or a local feed.

~~~powershell
$tools = (Get-Location).Path
$project = (Resolve-Path 'path/to/copy/Example.csproj').Path
$obj = Join-Path (Split-Path $project) 'obj/Release/net11.0-android/android-x64'
$capture = Join-Path $env:TEMP "android-sdk-$([guid]::NewGuid())"
$options = @(
    $project, '-m:1', '-nr:false', '-p:Configuration=Release',
    '-p:RuntimeIdentifier=android-x64', '-p:RuntimeIdentifiers=android-x64',
    '-p:PublishAot=true', '-p:AndroidPackageFormats=apk', '-p:StripSymbols=false',
    '-p:AndroidSdkBuildToolsVersion=37.0.0', '-p:AndroidSdkBuildToolsVersionForCompile=37.0.0',
    "-p:CustomAfterMicrosoftCommonTargets=$tools/Capture.targets",
    '-p:_AndroidRunNativeCompileDependsOn=WriteIlcRspFileForCompilation',
    '-p:_ComputeFilesToPublishDependsOn=ComputeResolvedFilesToPublishList',
    '-p:_AndroidTrimmableTypemapTrimJavaCode=false'
)
dotnet msbuild @options -t:Restore
if ($LASTEXITCODE) { throw 'Restore failed' }
dotnet msbuild @options -t:WindAOTCaptureAndroid
if ($LASTEXITCODE) { throw 'SDK capture target failed' }
python capture.py --abi x86_64 --project $project --obj $obj $capture
if ($LASTEXITCODE) { throw 'Input verification failed' }
~~~

Choose the actual RID-specific intermediate directory if the project changes
the default path. The ABI must match both the ILC target and RUNTIME_IDENTIFIER.
The SDK also defines android-arm64 (arm64-v8a) and android-arm (armeabi-v7a).
Only android-x64 was exercised here. This workload has no NativeAOT x86 pack.

The .NET 11 Android workload schedules NativeCompile after
ComputeResolvedFilesToPublishList. The SDK publish chain also requests it
directly. The first override selects WriteIlcRspFileForCompilation for the
Android hook. The second ends the publish dependency list after the resolved
files. The third disables the Java shrinking path that needs an ILC scan graph.
Capture.targets rejects accidental ILC execution or APK publishing.
These private MSBuild targets can change with SDK updates. Verify the response,
wrapper list and packaged resources again after changing the SDK.

## Input contract

The new directory contains capture.json and SHA256SUMS. All payload paths
are relative to that directory. The format is windaot-android-sdk-v1.

* assembly names the main managed assembly. module and soname identify the
  library selected by the generated Java loader. packageName, minSdk, targetSdk
  and permissions come from the merged manifest. Consult the original manifest
  for component declarations, export policy and conditional permissions.
* typeMapEntryAssembly, roots, unmanagedEntrypoints and hiddenUnmanagedEntrypoints
  come from separate ILC options. Preserve this distinction when selecting
  callbacks. Referenced framework type maps have conditional associations.
  The capture validates runtime-only peer references and generated wrapper paths.
* assemblies lists unique managed inputs with SHA256. The bcl entries identify
  the exact RID-specific NativeAOT pack for comparison. They carry no path and
  are excluded from managed/. Select a matching WindAOT target implementation
  independently. The remaining entries include path, MVID, assembly version and
  P/Invoke imports grouped by module. Inspect.cs reads PE metadata without
  loading the assemblies. imports describes declarations, including unreachable
  members. directPInvokes is the separate ILC direct-link policy. In particular
  xa-internal-api requires Android runtime services. The capture omits the
  NativeAOT GC, runtime, bootstrap object and ILC output.
* features and runtimeKnobs retain response values as strings. initAssemblies
  includes NativeAOT startup contracts for comparison. A backend must map these
  contracts explicitly before treating the capture as executable.
* java/ contains generated Java sources, including the SDK provider, proxy
  wrappers and generated resource classes. bindings/ contains R.txt and the
  Android callable wrapper map. res/ contains processed SDK project resources.
  resourcePackage points to the compiled base resource archive with assets.
  jars, referenceJars, optional additionalJava and nativeLibraries list SDK
  build inputs. SDK native items retain the workload's ABI selection, including
  Abi, Link and RuntimeIdentifier metadata. Only libraries for the current ABI
  are packaged. ArchiveFileName determines the APK basename when provided.
  Mislabeled ELF files and distinct inputs with the same destination are errors.
  Do not feed reference-only jars to the DEX compiler or assign a new resource ID table.

## Native inputs

In the live SDK capture, nativeLink records androidCodegenTarget, nativeApi,
compileSdk and lists of objects, sources, archives and licenses. The inner RID
build invokes the SDK's _GenerateNativeAotAndroidAppAssemblerSources immediately
after writing the response. It uses the same resolved assemblies, environment
items and custom JNI registrations that the SDK ordinarily reads after ILC.
The two generated LLVM sources and corresponding relocatable objects matched
the full x86_64 reference build byte for byte. Link the objects once. The
sources are retained for diagnostics. The workload's nativeApi is its API
baseline. The host compiler must still target the application's minSdk.

Use the captured object paths with CMake target_sources and the archive paths
with target_link_libraries, followed by log, dl and z. Keep a static C++
runtime and the NDK flexible page size option. Validate the output ELF, its
deployment note and dependencies for each ABI. The included XA host and crypto
PAL are implementation-specific binaries. Retain their matching notices.

| Input | Role observed on Android 37.2.31 x86_64 |
| --- | --- |
| libnaot-android.release-static-release.a | Defines all 28 xa-internal-api imports declared by Mono.Android.Runtime and Microsoft.Android.Runtime.NativeAOT. |
| environment.<abi>.o | Supplies six __naot_android_app_* table symbols. |
| jni_init_funcs.<abi>.o | Supplies three __jni_on_load_* table symbols and references the registered JNI initialization handlers. |
| libSystem.Security.Cryptography.Native.Android.a | Supplies AndroidCryptoNative_InitLibraryOnLoad for the default app. Its JAR also participates in DEX generation. |

The managed SDK host supplies JNI_OnLoad, JNI_OnUnload and
Java_net_dot_jni_nativeaot_JavaInteropRuntime_init through unmanaged entry
points. These are separate from the XA archive. The host uses the workload's JnienvInitializeArgs
layout and WindAOT's managed cross-heap tracing bridge. The SDK's static
crypto PAL handles direct framework imports and the JNI initializer. Custom JNI initialization handlers
require their own matching native definitions. A strict linker should reject
any unresolved handler.

The [Gradle template](https://github.com/YingFengTingYu/WindAOT/blob/main/src/WindAOT/templates/android-sdk/BUILD.md) uses
the original compiled resource archive and builds the wrappers without R8.
Its debug signature is disposable. A packaging smoke test with an existing
official shared library checks the package path only.

## Comparison and tests

For an existing frozen reference containing link/*.ilc.rsp, link/ld.*.rsp,
origin/ilc-inputs.csv, managed/, manifest/, bindings/, java/ and res/, use
the comparison mode. Its CSV records file, sha256 and source for each unique
reference. The script checks original paths and hashes against the response.
It reads files only from the archive. This archive has no packaged_resources
or full MSBuild Java dependency list. Its resourcePackage is null and any
extra jars are retained separately as reference material.

~~~powershell
python capture.py --reference path/to/reference --abi x86_64 path/to/new-output
# In the source checkout under evaluation/AndroidSdk
python -B -m unittest discover
~~~

On the SDK 37.2.31 default Android application, the independent capture and
the official build agreed on all 327 generated Java files, five type map DLLs,
38 feature values, 40 runtime knobs, manifest, R.txt and explicit export roots.
195 of 197 unique managed inputs were byte-identical. The rebuilt application
and resource designer DLLs differed. The live Java input list included
java_runtime_trimmable.jar and libSystem.Security.Cryptography.Native.Android.jar.
The frozen archive contained the runtime jar and mono.android.jar instead.
This comparison establishes SDK input coverage only. JNI startup, peer tracking,
cross-heap GC, actual package assembly and device behavior require separate tests.
