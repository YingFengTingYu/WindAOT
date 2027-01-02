# Android link and path checks

Use .NET 11 from the repository root. Choose a fresh absolute scratch directory
in `work` and point `pack` at the matching locked Android runtime pack or bundle.

```sh
dotnet build evaluation/AndroidBcl/Storage/Symlink/Symlink.csproj -c Release \
    --artifacts-path "$work/build" -o "$work/input"
app="$work/input/AndroidStorageSymlink.dll"
dotnet "$app"
windaot "$app" --platform android --abi x86 --min-os 24 \
    --runtime-pack "$pack" -o "$work/native"
```

Build according to the export's `BUILD.md`. Use a normal application UID or
a non-root [launcher](../../../AndroidLauncher/README.md) process with a
private writable working directory supporting symbolic links and Unix modes.
The probe takes no arguments. Require exit code zero and
`AndroidStorage PASS Symlink android 32` on x86, or `64` on a 64-bit ABI.

The probe removes a directory link without deleting its target, checks a
dangling link through `File.Exists`, `LinkTarget` and `File.Delete`, and checks
that a 300-byte UTF-8 component gives `PathTooLongException` when opened or
deleted. It removes write permission on its own temporary subdirectory and
expects `UnauthorizedAccessException` on create and unlink. It restores that
mode in a finally block and removes the probe directory. Root privileges,
shared emulated storage or a filesystem without Unix ownership semantics
can invalidate the permission test.

Windows runs only regular file and directory controls and prints
`windows-controls`. A non-root Linux host can run the Unix checks with
a suitable temp directory. Neither host result substitutes for the Android run.

The API 35 x86_64 emulator returned `AndroidStorage PASS Symlink android 64`
and exit code 0 under the unprivileged adb shell. The launcher and program
were checked against the NDK r27d API 24 stubs before running. This covers a
private Linux filesystem on Android. It does not assert behavior on a
document-provider URI or shared storage.
