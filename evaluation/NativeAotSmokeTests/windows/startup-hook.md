# StartupHook on Windows x64

The unmodified [StartupHook project](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/StartupHook)
printed `Running startup hook` once and returned **100** on SDK NativeAOT and WindAOT with the project's
`DOTNET_STARTUP_HOOKS=StartupHook` setting. WindAOT previously returned 0, the initial value of the field read by Main.
The managed DLL and test inputs were identical across the two WindAOT builds.

## Controls

Extract the project's two files from the [pinned archive](../check.py). Use the .NET 11.0.101 SDK in an
x64 Visual Studio environment with `TargetFramework=net11.0` and `DOTNET_STARTUP_HOOKS` unset during builds.
Set the hook variable only in child processes running the built applications.

```powershell
$flags = @('-c', 'Release', '-m:1', '-p:EnableDefaultCompileItems=false',
           '-p:EnableAggressiveTrimming=true', '-p:NuGetAudit=false')
dotnet build StartupHook.csproj @flags -p:PublishAot=false -o managed
dotnet publish StartupHook.csproj @flags -p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1 -r win-x64 -o sdk
windaot managed\StartupHook.dll --platform windows --target x64 --jobs 1 --runtime-pack $pack -o original
cmake -S original -B native -G Ninja -DCMAKE_BUILD_TYPE=Release -DWINDAOT_BUILD_ARCH=x64
cmake --build native --target app --parallel 2
```

The recorded runs used an empty local feed with the SDK packages already cached, the locked 11.0.1 CoreCLR
source pack and an incremental MSVC runtime build. The archived input hashes matched after all builds.

| Input | SHA-256 |
| --- | --- |
| StartupHook.cs | `4d0a8d1e67f488464109520fe7a37ec356ee0c7cd3f5daa6ae7c6a28327a75f7` |
| StartupHook.csproj | `de71ff15c35ca19819493981cbde68c3c081c91554c60f061621d1d88f35532f` |
| Managed DLL | `475cc5b6762762e8a7c937b691a07d32a968536335672075d9729ceca722e744` |

Both `DN2CPP_GC_INCREMENTAL=0` and `1` matched SDK NativeAOT for all ten settings.
The comparison checked the process exit code, stdout, the first exception line and any inner
FileNotFoundException or PlatformNotSupportedException. Unhandled exceptions exited with Windows status
`0xC0000409`. Stack frames and inner messages differ between runtimes.

| DOTNET_STARTUP_HOOKS | Printed lines | Outcome |
| --- | ---: | --- |
| absent | 0 | 0 |
| `;;;` | 0 | 0 |
| `StartupHook` | 1 | 100 |
| `STARTUPHOOK` | 1 | 100 |
| `;StartupHook;;StartupHook;` | 2 | 100 |
| `StartupHook.dll` | 0 | ArgumentException |
| `StartupHook;Bad.dll` | 0 | ArgumentException while parsing |
| `DoesNotExist` | 0 | ArgumentException with FileNotFoundException |
| `StartupHook;MissingName` | 1 | ArgumentException with FileNotFoundException |
| Absolute path to the managed DLL | 0 | ArgumentException with PlatformNotSupportedException |

CoreCLR loaded the DLL by path and returned 100. NativeAOT only resolves linked assemblies here.
The separate negative build passes `-p:StartupHookSupport=false` to both build commands, overriding the project's
explicit opt-in. With `DOTNET_STARTUP_HOOKS=StartupHook`, SDK NativeAOT and both WindAOT GC modes then
printed nothing and returned 0. A conflicting `--feature System.StartupHookProvider.IsSupported false` on the original enabled
runtimeconfig was rejected by WindAOT with exit 2.

## Startup and dependencies

The SDK's Microsoft.NET.ILLink.targets 11.0.1 disables startup hooks by default for trimmed apps.
On Windows desktop executables WindAOT now honors the target's `System.StartupHookProvider.IsSupported`.
With the switch enabled, the console entry follows [NativeAOT's CoreLib initializer](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/StartupHookProvider.NativeAot.cs).
After setting up AppContext and before application module initializers, it passes the target process environment
value to the [CoreLib provider](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/StartupHookProvider.cs).
That code parses all names first, validates the reflected method and invokes it. The error path reads
[Type.Delimiter](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Type.cs#L887).

[NativeAOT's AssemblyLoadContext](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/Loader/AssemblyLoadContext.NativeAot.cs)
forwards name lookup to Assembly.Load. WindAOT now shares that lookup over its linked assembly registry.
The existing registry compares ASCII simple names case-insensitively and ignores display-name versions,
cultures and tokens. WindAOT's static report still lists the two bounded load-context initialization and
release imports. The NativeAOT implementation returns zero and performs no release work for those operations.
There is no dynamic IL loading or collectible context support.

The environment alone cannot retain a hook assembly or its methods. Preserve each entry as the original test
does with DynamicDependency. The original WindAOT report flags three unresolved framework reflection sites.
The focused SDK build issues IL2026 about trimming the hook target.

Build [HookHost](../../StartupHooks/Host/HookHost.csproj) using normal SDK compile items and export its DLL
with `--reflection-members roots`. Its [library](../../StartupHooks/HookLibrary/Hook.cs) has a private hook.
The host has a public hook and a module initializer. Pass the expected trace as the first argument.
Both WindAOT GC modes passed the following traces, including the linked assembly identity and delimiter checks.

| Environment | WindAOT | SDK NativeAOT | CoreCLR |
| --- | --- | --- | --- |
| absent | M | M | M |
| `HookHost` | HM | HM | MH |
| `;hooklibrary;;HOOKHOST;HookLibrary;` | LHLM | LHLM | LMHL |

CoreCLR ran the host module initializer before the host hook. The SDK NativeAOT executable ran it after the last hook.

## Host boundary

The automatic call belongs to the desktop executable. A shared-library host owns startup and can invoke its
exported main more than once. The same enabled export was also built with `-DDN2CPP_SHARED=ON` and loaded by
a native x64 host using LoadLibraryW. Under each GC setting with `DOTNET_STARTUP_HOOKS=StartupHook`, two calls
to the exported main returned 0, no hook ran, quiescence succeeded between calls and FreeLibrary succeeded.
This is a WindAOT DLL hosting check. SDK NativeAOT DLL hosting was not compared.
Other platforms, packaged applications and alternate native entry points were outside this Windows desktop run.
