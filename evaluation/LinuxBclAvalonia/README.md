# Linux x64 source BCL regression with AdvancedToDoList

Tested on Debian 13 Linux x64 with WindAOT main `07f3c7e3f4e6f8d684c3150e4f412931ddfde78e`,
plus the host-only offline MSBuild in-process fix. The upstream sample is
[AvaloniaUI/Avalonia.Samples 662a89ff168d6167e75c9fb516e036ae970c40f9](https://github.com/AvaloniaUI/Avalonia.Samples/tree/662a89ff168d6167e75c9fb516e036ae970c40f9/src/Avalonia.Samples/CompleteApps/AdvancedToDoList).
No changes to the sample repository or any of its compiled application assemblies.
Its Desktop project normally enables NativeAOT in Release; `PublishAot=false`
is a command-line override to obtain the original IL for both stock CoreCLR
and WindAOT conversion.

## Locked pack and basic native regression

The runtime archive, SDK 11.0.101, reference pack and ILLink 11.0.1 matched
the original repository lock. The Linux task host initially timed out with
MSB4216; in-process execution of the same two locked ILLink tasks succeeded.
All 1,863 CoreCLR source inputs were built and the resulting audited CoreLib
SHA-256 is exactly the **existing** locked SHA (no lock or upstream code changes):

`2e5433bfa80a3db4491a85c4dc41b2c65339ec67e7eb6975c7b8c080683e5764`

The source pack verified 187 files, two layers and linux-x64; the locked official
control verified 187 files in one layer. 57,081 CoreLib declarations matched the
official implementation. The selected source manifest SHA-256 and managed inventory
SHA-256 were identical for all exports tested:

* manifest: `139332ad0b27e808e6c140a4ef2e76d7480a6b66698017bc3d73eb3c60462ef9`
* managed: `3ec1311ad97ee7c5c165d58b1a6f51bba01ed5363f63b3df276aef761334113d`

The source pack was installed beside the tool in `packs/`. Host NuGet directory
and host user cache were empty throughout conversion. Both native Linux x64
probe executables were compiled, linked and run twice; outputs matched CoreCLR
byte-for-byte:

* BclAbi: `abi ptr=8 long=8 nfloat=8 little=True`, `PASS BCL ABI`
  (ELF machine x86-64, repository check_native.py passed).
* RuntimePlatform: `process=X64 os=X64 process64=True system64=True`,
  `ridData=linux-x64 rid=linux-x64 width=8 target=linux`.
  This is the non-invariant path; exported CMake selected the locked
  System.Globalization.Native PAL. The invariant runtime export from BclAbi
  was correctly rejected for the incompatible non-invariant build.

## Real model/database test, separate from desktop GUI

`DataProbe` is a standalone test driver that references the upstream compiled
sample projects. It exercises the sample's original DesktopDbService,
DefaultSettingsStorageService, Category and ToDoItem models, DatabaseHelper,
Dapper.AOT and source-generated JSON export. It is not an app-specific
compiler workaround or a replacement app. The actual two application DLLs
used in the driver and the normal Desktop entry were byte-identical:

* AdvancedToDoList.dll:
  `e315b41afa254c8f0ac9d1cb2c6fad0743925f120beb21f89a7e1cea09c13786`
* AdvancedToDoList.Desktop.dll:
  `ef6a71fb84a666156b12370ffb599779fe1b5d8ed7c22f36b9c4399507d13737`

The DataProbe entry was `db258c296b5a549f83b94fa61ab0131b78294fb59ac2c1c8e91cf5d765e0e57c`.
WindAOT generated 43,406 reachable methods, roughly 94 MiB of C++ in 78
translation units. The actual ELF executable SHA-256 was
`573bdeb7f8e7610267e37b1ccd4430eee72fef5a2e1dd18f3a7c0b2b341e0f14`.
Native SQLite, Skia and HarfBuzz dependencies from the original managed
Linux build must be deployed unmodified next to the ELF; without the native
libraries the initial application-level Category.SaveAsync returned false.
No change to WindAOT or sample code was required to deploy these files.

With separate isolated homes, XDG paths and working directories, two CoreCLR
processes and two actual WindAOT processes produced identical output.
Thirteen assertions passed: category save; todo save, category join,
update, completed filter, read completed, settings write/read; restart
read SQLite, restart read settings, JSON export, todo delete, category
delete and delete readback. Both actual SQLite files passed
`PRAGMA integrity_check` and had zero remaining Category/ToDoItem rows.
The settings files had the same SHA-256:
`2aa2fa6008b79960a08c4511332bd3bd73b6702ca26b14ed35ddf48e37d7f964`.

### Reproduce

Set `sample` to the original AdvancedToDoList directory at the revision above,
and `tool` to a prepared tool folder with verified source `packs/`.
Use a separate empty NuGet cache for conversion after the ordinary application
build finishes.

```sh
set -eu
out=$(mktemp -d)
dotnet build evaluation/LinuxBclAvalonia/DataProbe.csproj -c Release -r linux-x64 \
  --self-contained false -p:PublishAot=false -p:AvaloniaSampleRoot="$sample" \
  -o "$out/managed"
mkdir "$out/empty-nuget"
NUGET_PACKAGES="$out/empty-nuget" dotnet "$tool/windaot.dll" "$out/managed/DataProbe.dll" \
  --platform linux --target x64 -o "$out/project"
cmake -S "$out/project" -B "$out/build" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "$out/build" --target app
cp "$out/managed/"*.so "$out/build/bin/"
for kind in coreclr native; do
  mkdir -p "$out/$kind/home" "$out/$kind/share" "$out/$kind/config" "$out/$kind/work"
  (
    export HOME="$out/$kind/home" XDG_DATA_HOME="$out/$kind/share" XDG_CONFIG_HOME="$out/$kind/config"
    cd "$out/$kind/work"
    for mode in write read; do
      if [ "$kind" = coreclr ]; then
        dotnet "$out/managed/DataProbe.dll" "$mode"
      else
        LD_LIBRARY_PATH="$out/build/bin" "$out/build/bin/DataProbe" "$mode"
      fi
    done
  ) > "$out/$kind.stdout"
done
cmp "$out/coreclr.stdout" "$out/native.stdout"
```

## Desktop application boundary

The unmodified real Desktop entry exported successfully, with 368,633
reachable methods, 534 C++ files and 621 MiB generated source. The report
contains 211 unrecognized reflection sites (52 user, 159 framework) and
one bounded QCall returning a default, so generation alone is not complete
runtime acceptance. CMake correctly rejected a shared runtime missing the
required OpenSSL PAL. Configuration with independent, locked OpenSSL,
System.Native and Globalization PALs succeeded.

The full original generated Desktop project independently built and linked
successfully, with 1,003 Ninja tasks, zero compilation/link errors, and
5700.467 seconds elapsed (four build jobs, including the locked PAL runtime).
The native stripped x86-64 ELF is 162,456,144 bytes (154.9 MiB),
SHA-256 `beccffd4704709307eb1bcce046e0f8c35290c61d62979f4a8795a61281c7409`.
Every input DLL hash was rechecked after the build. The exact native application
was run with the upstream native libraries and reached
`Avalonia.X11.AvaloniaX11Platform.Initialize`, then reported the same
`System.Exception: XOpenDisplay failed` and exit status 134 as stock CoreCLR.

GUI acceptance is not claimed: the isolated cloud environment disallows
AF_UNIX socket creation (PermissionError 1), so Xvfb cannot establish a
listener. The stock CoreCLR desktop app reports `XOpenDisplay failed`.
The separate model/data regression above actually uses the original sample
methods but is not a GUI rendering or input claim.
