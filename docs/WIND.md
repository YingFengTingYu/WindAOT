# WindAOT 0.3 使用说明

本文对应 **0.3.0 Preview 2 分支源码**，尚未发布。已发布的自举包请按[对应版本随包的说明](../README.md#已发布的自举工具包)使用。源码新增的目标、模板和参数需要配套的转换器。

- [参数速查](OPTIONS.md)列出命令行、MSBuild 和原生构建选项。
- [Windows 打包应用 BCL 矩阵](WINDOWS-APP-BCL.md)区分 UWP、Store 和 Phone 的运行库能力、SDK 限制与测试层次。
- [平台支持与实测矩阵](PLATFORMS.md)按目标区分原生执行、模拟器运行和编译链接。[Preview 2 回归记录](../evaluation/Preview2/README.md)单列本轮验证范围。

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，目的仅为适配更老的平台。
本版本从 [上游提交 564fa476](https://github.com/takuma-komatsu/dn2cpp/tree/564fa476f8d61ed9456810187c5aa089b540f98d) 开始移植。
转换工具在进程内调用 ILDiet。原生编译阶段使用 CMake、C/C++ 编译器与链接器。应用本身不需要安装 .NET。

在 Mac 上使用 [Apple 构建指南](APPLE.md)选择 SDK、架构、最低系统版本和签名设置。六个平台都接受普通 `net11.0` DLL。macOS、iOS、Mac Catalyst 和 tvOS 也可通过原项目的 .NET 11 平台工作负载接入 MSBuild。visionOS 和 watchOS 使用原生宿主。

## Windows x64 快速试用

托管版转换工具需要 .NET 11 运行时。独立原生版使用随工具提供的框架 IL。从源码构建工具需要 .NET 11 SDK。编译原生程序需要 Visual Studio 的 C++ 桌面开发组件、Windows SDK、CMake 3.20 以上和 Ninja。以下命令使用 PowerShell 7.2 以上和 Python 3.11 以上，在源码根目录运行。

示例先准备锁定的 `win-x64` 目标包。`--download` 允许补齐缓存中缺少的包，离线时可去掉。已有完整目标包时跳过第一行，把 `$packs` 指向包含 `windaot-runtime.json` 的目录。示例应用 [Portability](../evaluation/Portability/Portability.csproj) 的项目目标为 `net10.0`，离线构建时还要准备对应引用包。

```powershell
python -B tools/Bcl/pack.py create --target win-x64 --download artifacts/bcl/packages --out artifacts/example-bcl
$packs = (Resolve-Path artifacts/example-bcl).ProviderPath
dotnet publish src/WindAOT -c Release -o artifacts/tool "-p:WindAOTBclBundle=$packs"
python -B tools/Bcl/pack.py verify artifacts/tool/packs
dotnet build evaluation/Portability -c Release -o artifacts/example
$tool = (Resolve-Path artifacts/tool/windaot.exe).Path
$il = (Resolve-Path artifacts/example/Portability.dll).Path
& $tool $il --check --report artifacts/example-check
& $tool $il --target x64 --windows-project artifacts/Example.zip
Expand-Archive artifacts/Example.zip artifacts/cpp
pwsh -NoProfile -File artifacts/cpp/Build.ps1 -Arch x64 -Jobs 2
& ./artifacts/cpp/build-x64/bin/Portability.exe
```

使用工具包时保留解压后的整个工具目录。用其中的 `windaot.exe` 和自己的入口 DLL 替换上述变量即可。
原生程序的部署单位是最后的整个 `bin` 目录，其中包括内容包和许可证。
同一输出路径不会自动覆盖。换一个空闲的路径即可重复导出。源码目录可直接用 `-o` 生成。

### 转换自己的应用

```powershell
& $tool D:/test/MyApp/MyApp.dll --target x64 -o artifacts/MyApp --content D:/test/MyApp/wind-assets --jobs 2
pwsh -NoProfile -File artifacts/MyApp/Build.ps1 -Arch x64 -Jobs 2
```

使用包含托管入口的程序集。建议同时保留 SDK 生成的同名 `.deps.json`。除了递归检查 `AssemblyRef`，工具还会从清单选定的目标中读取包、项目和直接引用的 `runtime` 项，按文件名查找入口目录下的托管 DLL。这样，即使某个实现只由程序集限定类型名引用，裁剪器也能分析它。清单不会自动保留每个成员，也不会把无关的相邻 DLL、原生库、编译用引用程序集或整个框架运行时包一并加载。清单明确指定的系统或架构与当前目标不符时，跳过清单发现。

无清单时仍可只提供入口 DLL 和其静态依赖。动态按名称加载的库可以显式传 `-r foo.dll`，显式文件优先。传 `-r path/to/libs` 仅增加搜索目录。外部内容、原生库、配置文件需要分别传 `--content`，文件或目录的最后一级名称会保留。不要把工程放入自己的内容目录，也不要把符号链接作为内容输入。

Windows GUI 子系统、图标、版本等来自输入程序集。程序内资源和文件系统上的内容分别处理。

普通 Win32 导出按 CPU 选择最低系统版本。省略 `--target` 时默认选择 x64。

| 目标 CPU | 默认最低系统 | 可显式指定的最低值 |
| --- | --- | --- |
| x86 | Windows 7（6.1） | Windows XP SP3（5.1） |
| x64 | Windows 7（6.1） | Windows XP Professional x64 SP2（5.2） |
| arm32 | Windows 8（6.2） | 6.2 |
| arm64 | Windows 10（10.0） | 10.0 |

Windows 7 的 x86 和 x64 构建建议安装 MSVC v143。生成的 [Build.ps1](../src/WindAOT/templates/build-windows.md) 在 v145 环境中会优先查找 v143，避免 v145 静态标准库的 Windows 8 取时依赖。显式工具集选项优先。

导出时可用 `--min-os` 或 MSBuild 的 `WindAOTMinOS` 选择适用于该架构的版本，例如 `--target x64 --min-os 5.2` 或 `--target arm32 --min-os 6.3`。生成的工程固定该版本，修改时需要重新导出。编译器、CRT、依赖库和实际使用的系统 API 也须兼容目标系统。PE 检查不能证实旧系统可启动。UWP、Store 和 Phone 使用各自的应用模型规则。

XP 与 Vista 建议使用 MSVC 14.16 和适合目标系统的静态 UCRT。XP 按位宽使用上表的 5.1 或 5.2，Vista 使用 `--min-os 6.0`。`--windows-toolset v141_xp` 只适用于桌面 x86 和 x64。生成的 Ninja 工程使用 v141 编译器系列，SDK、链接器和 CRT 可分别指定。详见[桌面构建选项](../src/WindAOT/templates/build-windows.md)与[旧版 Windows 验证步骤](../evaluation/WindowsLegacy/README.md)。

桌面适配只覆盖运行时和目标 BCL 的相应调用。应用自己的 `DllImport`、插件、引擎和第三方 DLL 仍需自行检查系统 API。XP 上可取消的管道操作请使用 `PipeOptions.Asynchronous`。同步管道的可取消读写、扩展进程属性和缺少系统提供程序的加密操作会明确报错。不要依赖 XP 上的通用 CNG 支持。

### 选择目标 BCL

当前源码的[目标版本锁](../src/WindAOT/Targets/net11.0.lock.json)固定 .NET 11.0.1。工具优先使用旁边的 `packs/`，也可用 `--runtime-pack` 或 `WindAOTRuntimePack` 指定锁定目录。`--external-runtime-pack` 或 `WindAOTExternalRuntimePack` 显式选用带自有清单的外部实现。这两种选择互斥。`-r` 不能替换 CoreLib 或为缺件的外部包补库。安装和封装步骤见[目标 BCL](../tools/Bcl/README.md)。

只有当工具旁没有 `packs/` 且未传入上述目录时，薄工具才尝试使用带目标 RID 标记的 `framework/` 或 NuGet 缓存中匹配版本锁的官方包。转换器不会自动下载缺包。快速试用生成的单目标包只含 `win-x64`。运行后面的跨架构示例时，请另备包含所需 RID 的完整包并显式传入。

同一应用可面向多个系统和架构，但每次转换先确定唯一目标。应用请求低于基线且允许重定向时，工具打印请求版本和实际版本。精确请求不匹配或版本过高时会失败。`windaot.json` 与 `--check --report` 的 `summary.json` 在 `runtimePack` 中记录实际实现版本、RID、来源、契约和摘要。编译器会在 ILDiet 前后核对 CoreLib 版本，并在导出时检查原生库。

目标机上的程序直接执行原生代码。用反射动态生成机器码、运行时安装插件、热更新等能力需要单独评估。

### 共享框架引用

未显式指定 BCL 目录并使用 `dotnet msbuild -t:WindAOT` 导出 `net11.0` 项目时，工具可以查找 `FrameworkReference` 指定的额外共享框架，例如 `Microsoft.AspNetCore.App`。这项查找仅限应用额外引用的共享框架，不能改变 `Microsoft.NETCore.App` 的选择。它优先使用 SDK 已解析的运行时包。依赖本机共享框架的项目还可使用与 SDK 宿主和目标包补丁版本一致的已安装实现。导出时按程序集引用加载依赖，避免整包引入。

当前自动查找支持 Windows 和 Linux x64 上的 `auto` 或本机 x64 目标，且除 `Microsoft.NETCore.App` 外只有一个共享框架。显式交叉目标、版本冲突或存在多个候选目录时，工具不会自动添加宿主目录。直接转换 DLL 时可用 `-r` 指定实际实现目录，例如 `dotnet/shared/Microsoft.AspNetCore.App/11.0.1`。用于编译的 `.Ref` 包缺少运行所需的方法体。

可用 `python -B evaluation/check_framework_reference.py --tool artifacts/tool/windaot.dll --out artifacts/framework-check --build-native` 验证 [配置热重载](../evaluation/ConfigReload/Program.cs)。脚本核对 CoreCLR 实际选择的程序集与导出清单，检查显式交叉目标，编译并运行三次。省略 `--build-native` 可只验证导出。

验证自包含部署时，另选一个空输出目录并加上 `--self-contained`。脚本会用宿主的 `win-x64` 或 `linux-x64` 运行时包构建应用，通过应用自己的可执行文件启动 CoreCLR，再逐项核对 MSBuild 的 `RuntimePackAsset`、宿主实际加载的本地 DLL 和 WindAOT 导出清单的 SHA-256。需要能还原对应的 .NET 和 ASP.NET Core 运行时包。

### 控制台与裁剪选项

Windows 默认通过微软的 `Console`、`TextWriter` 和宿主编码输出文本。继承 UTF‑8 控制台和以无窗口模式启动的进程可能获得不同的代码页。要固定日志文件的字节格式，应用可以使用显式编码的写入器，示例见 [ConsoleEncoding](../evaluation/ConsoleEncoding/README.md)。

`--compact-console` 仅适用于 Windows。它保留旧的固定 UTF‑8 快速输出路径，适合只用少量简单重载的工具。它不会跟随系统代码页，支持的重载也更少，例如带字符数组、起始位置和长度的 `WriteLine` 仍可能给出诊断。对同一 Hello 程序的独立 x64 测试中，完整路径的文件比紧凑路径多 754,688 字节。实际增量取决于应用已经使用的框架类型。

`--reflection-trim-level` 选择运行时保留的反射成员表。`aggressive` 是默认值，`conservative` 保留更多查询信息，`none` 关闭这一层的表裁剪。`--no-ildiet` 控制的是更早的托管程序集预裁剪。这两个开关相互独立，单独保留类型名称不能保证某个方法有可执行代码。应使用实际输入验证反射创建、泛型实例化和回调。

`--rdxml <文件>` 可重复指定 NativeAOT 运行时指令。每份文件的 SHA-256 和指令数记入 `windaot.json`。支持 `Directives` 下的单个 `Application` 或 `Library`、按名称选择的 `Assembly` 和 `Type`、`Dynamic="Required All"`，以及方法的 `GenericArgument` 和 `Parameter`。参数列表为空时，选择名称和泛型元数匹配的重载。预裁剪保留候选 IL，转译时再按目标类型和实参选择。`Browse="All"` 仅解析类型。需要特定泛型实例时应写出闭合类型和方法，开放泛型的自动实例化目前只尝试满足约束的 `object` 组合。未支持的指令（包括封送指令）和找不到的目标会使导出失败。

`--descriptor <文件>` 读取 ILLink 根描述文件。应用程序集还可嵌入 `ILLink.Descriptors.xml`。类型转发、成员选择及 `--feature` 条件的示例见 [DescriptorRoots](../evaluation/DescriptorRoots)。每份外部文件的名称和 SHA-256 记入 `windaot.json` 的 `trimmerRootDescriptors`。

`--substitution <文件>` 读取应用程序集的 ILLink 替换规则。先应用本程序集的 `ILLink.Substitutions.xml`，再按命令行顺序应用外部文件。外部规则须用 `assembly fullname` 指定程序集，其名称和 SHA-256 按顺序记入 `windaot.json` 的 `substitutions`。支持按签名替换托管方法体（`body="stub"`，返回 `void`、`bool`、`int` 或本程序集的 `int` 枚举），按名称移除清单资源，以及用静态字段的约定值裁剪分支。静态字段仍执行原始初始化逻辑，其取值必须与声明一致。应用的 `ILLink.*.xml` 不作为普通清单资源公开。示例见 [LinkerSubstitutions](../evaluation/LinkerSubstitutions)。

`--reflection-discovery strict` 是默认查询策略。查询需要已裁剪的元数据时，运行时会报告缺失，并提示怎样保留相应成员。需要按裁剪后实际可见的成员查询时，可显式指定 `--reflection-discovery retained`。此时 `Type.GetMethod` 等查找和枚举仅查看保留的行，查不到的成员可能返回空值或空数组。查询依然遵守可见性、继承、签名和重载歧义规则。该选项不会增加可调用的代码、恢复已删除的元数据或关闭签名及句柄校验。两种策略均记录在 `windaot.json` 的 `reflectionDiscovery` 中。

目标项目的 `StackTraceSupport` 和 `UseSystemResourceKeys` 通过入口程序集旁的 `.runtimeconfig.json` 或 SDK 捕获传入。对应键为 `System.Diagnostics.StackTrace.IsSupported` 和 `System.Resources.UseSystemResourceKeys`，默认分别为 `true` 和 `false`。显式 `--feature` 与目标配置冲突会中止导出。只有目标运行时配置会写入 `AppContext`。

开启栈跟踪时，可达的栈捕获构造函数会让转译器在托管方法中记录调用帧。使用 `DiagnosticMethodInfo.Create` 可以获取定义名称，不能据此获得可调用的 `MethodBase`。默认不嵌入源码行号。显式传入 `--stack-trace-line-numbers` 后可从匹配的应用 portable PDB 嵌入路径和行号，分发前请检查路径信息。关闭栈跟踪后，WindAOT 停止捕获托管帧，空栈显示不可用提示。启用资源键时，WindAOT 根据目标框架程序集内嵌的 `ILLink.Substitutions.xml` 去掉指定的资源并处理 `System.SR` 的布尔替换，原生异常也按键和参数构造消息。应用自己嵌入的资源仍可读。

`--compact-typeof` 默认关闭。启用后，代码中直接使用 `typeof(T)` 的类型也可以用紧凑格式保存反射表。该选项不改变保留的类型或方法。显式指定的格式、`NoCompressMetadata` 特性和运行库自有类型沿用原先的规则。反射查询频繁的程序应先比较两次导出的体积和耗时，尤其要测量大表中的随机访问。导出清单和静态报告中的 `compactTypeof` 会记录该设置。

### 原生编译器与托管版对照

在 Windows 或 Linux x64 上可以用 .NET 11 SDK 的 NativeAOT 发布编译器。使用不同的空目录保存两种发布结果。以下 Windows 示例需要 Visual Studio C++ 组件。

```powershell
dotnet publish src/WindAOT -c Release -p:DebugType=None -p:DebugSymbols=false -o artifacts/managed
dotnet publish src/WindAOT -c Release -r win-x64 -p:PublishAot=true -p:DebugType=None -p:DebugSymbols=false -o artifacts/native-host
./artifacts/native-host/windaot.exe --version
./evaluation/CheckBootstrap.ps1 -Managed artifacts/managed -Candidate artifacts/native-host -Out artifacts/comparison -IncludeNoILDiet
```

独立原生编译器可用随附的 `packs/` 选择目标实现，薄工具可使用经锁校验的 `framework/` 和 RID 标记。托管工具遵守相同的包选择规则。请保留模板、`Dn*.dll`、许可证、目标包和 `windaot-runtime.zip`。运行独立原生编译器无需另装 .NET，生成托管输入和运行对照脚本仍需 SDK。

原生宿主发布时将 Cecil 的外部调试符号读取开关固定为 ILDiet 实际使用的关闭状态。`NativeHost.Substitutions.xml` 只传给编译 WindAOT 自身的官方编译器。应用程序集仍按正常规则分析。清单、检查报告和闭包摘要使用显式 JSON 写入。

[CheckBootstrap.ps1](../evaluation/CheckBootstrap.ps1) 对比版本、帮助、错误退出、检查报告及完整 C++ 导出，包括逐项重算项目校验和。默认构建一次小型输入，也可用 `-InputAssembly` 指向现有 DLL。若宿主、框架补丁版本或编译输入不一致，先看 `comparison.json` 中的版本和差异路径。比较时要给两种宿主提供相同的辅助 DLL 和模板。此脚本只检查转换结果，原生程序仍需编译和运行验证。

### 自举和工具包

使用同一份源码和相同的 .NET 11 SDK 发布上述两个目录。配套生成的 `Dn*.dll`、运行库压缩包和模板需要逐字节一致。使用自定义中间目录时请保持路径一致，或在两次发布中都加上 `-p:DebugType=None -p:DebugSymbols=false`，避免符号路径造成差异。

配置好 x64 的 C++ 工具链和 Ninja 后，在开发者 PowerShell 运行以下命令。请为两轮导出、构建和测试准备新目录。

```powershell
./evaluation/BootstrapWind.ps1 -Seed artifacts/native-host -Managed artifacts/managed -Out artifacts/self -Jobs 2
./evaluation/CheckBootstrap.ps1 -Managed artifacts/managed -Candidate artifacts/self/native -Out artifacts/self-comparison -IncludeNoILDiet
```

[自举脚本](../evaluation/BootstrapWind.ps1) 先用官方 NativeAOT 编出的转换器导出 `windaot.dll`，用 CMake 构建新的转换器，再通过新程序导出同一份 IL。脚本比较两份项目的文件集合、实际文件哈希和完整清单。结果写入 `bootstrap.json`，可直接使用的自举工具位于 `native/`。默认从源码编译运行库。若传入 `-RuntimeExport`，请使用与工具及其 Invariant 配置匹配的运行库。

[打包脚本](../evaluation/PackWind.ps1) 在 Windows x64 上接受托管入口 DLL 或独立原生 EXE。托管发布目录内也有 EXE 启动器，打包托管版时请传 DLL。独立原生版文件名以 `-win-x64-native.zip` 结尾。可从与工具版本对应的干净 Git 检出目录额外导出源码。

```powershell
./evaluation/PackWind.ps1 -Tool artifacts/managed/windaot.dll -Out artifacts/dist-managed -IncludeSource
./evaluation/PackWind.ps1 -Tool artifacts/self/native/windaot.exe -Out artifacts/dist-native
```

### 套接字和 ASP.NET Core 回归

Windows 目标保留 `System.Net.Sockets` 和 `System.Net.NameResolution` 的框架 IL。系统调用走 Winsock，重叠 I/O 复用现有的 Windows 完成回调。异步解析返回尚未完成的任务时，调度器会跟踪该任务直到它结束。

在默认加密配置下，Windows 桌面、Apple 和 Linux x64、ARM64 导出使用原版 `SocketsHttpHandler`。连接池、`ConnectCallback`、流筛选、代理和客户端证书配置由框架处理。Linux 上完整传输可能需要匹配的 NativeAOT 平台库，详见下文。Linux 选择 `--crypto-backend portable` 或 `disabled` 时使用便携 HTTP 传输。打包的 Windows 应用使用各自的宿主。证书链、流式 TLS 和 HTTPS 的选择与限制见[后端说明](MANAGED-TLS.md)。

Linux 的 `x86`、`arm32`、`ppc64`、`ppc64le` 和[实验目标](LINUX-ARCHITECTURE-MATRIX.md)导出默认保留 DnHttp。需要兼容旧平台的通用导出也可以显式传 `--portable-http`。此模式使用随附的 libcurl，不能使用托管连接回调或明文流筛选器。指定这些回调时会抛出 `PlatformNotSupportedException`，避免将本地 IPC 请求发往 URI 中的主机。可从 `windaot.json` 或检查报告的 `httpTransport` 字段确认所选路径。

`CheckRuntime.ps1 -Cases SocketEvents` 验证本机名称解析、IPv4 数据报、异步接受连接、取消、缓冲区复用与 EOF。Linux x64 的 `check_linux.py` 也接受 `--cases SocketEvents`。

以下测试在新的输出目录生成 .NET 11 自带的 `webapiaot` 模板，关闭 OpenAPI，保持生成的源码不变。使用 Visual Studio x64 开发者 PowerShell、Python 3.12 或更新版本，以及已还原的本机 NativeAOT 包。默认仅用本地 NuGet 缓存，可通过 `--source` 增加离线包目录。

```powershell
python -B evaluation/check_web_template.py --tool artifacts/managed/windaot.dll --out artifacts/web-win --jobs 2
```

脚本核对 ILC 选用的入口 DLL 和 ASP.NET Core 依赖，分别运行 CoreCLR、NativeAOT、WindAOT。每个进程只监听 `127.0.0.1` 上由系统分配的临时端口。脚本通过两条持久连接发送共 14 个 GET 请求，检查路由、JSON、400 和 404 响应及正常退出。同一天启动的三端还会比较响应正文的哈希。使用 `--baseline-only` 代替 `--tool` 可以仅验证两个官方运行方式。

Linux x64 可用 `python3 -B evaluation/check_web_template.py --tool artifacts/managed/windaot.dll --out artifacts/web-linux --jobs 2`。即使只监听 HTTP，Kestrel 的可达代码也会引用完整的 OpenSSL 平台接口。脚本根据官方 ILC 响应文件定位同一运行时包中 CoreLib 旁的静态库，并把它的哈希写入结果。

### Linux x64 发布和验证

在 Linux 或 WSL 中安装 .NET 11 SDK、NativeAOT 所需的本机链接工具和 zlib 开发文件、CMake、Ninja、C++11 编译器和 PowerShell 7.2 以上版本。以下命令从 Git 检出目录运行。打包时会编译随包的 `net10.0` 示例，离线构建还需准备对应的引用包。

```sh
dotnet publish src/WindAOT -c Release -p:DebugType=None -p:DebugSymbols=false -o artifacts/managed
dotnet publish src/WindAOT -c Release -r linux-x64 -p:PublishAot=true -p:DebugType=None -p:DebugSymbols=false -o artifacts/native-host
pwsh -NoProfile -File evaluation/CheckBootstrap.ps1 -Managed artifacts/managed -Candidate artifacts/native-host -Out artifacts/comparison -IncludeNoILDiet
pwsh -NoProfile -File evaluation/BootstrapWind.ps1 -Managed artifacts/managed -Seed artifacts/native-host -Out artifacts/self -Jobs 2
pwsh -NoProfile -File evaluation/PackWind.ps1 -Tool artifacts/managed/windaot.dll -Out artifacts/dist-managed
pwsh -NoProfile -File evaluation/PackWind.ps1 -Tool artifacts/native-host/windaot -Out artifacts/dist-native
```

两个归档分别以 `-linux-x64.tar.gz` 和 `-linux-x64-native.tar.gz` 结尾。托管包内也有可执行启动器，打包时传入 `windaot.dll` 可明确选择托管版。自举版本使用 `artifacts/self/native/windaot` 和单独的输出目录。每个目录的 `TOOL.md` 说明如何运行。使用自定义 Linux 工具链时，可给自举脚本传入 `-Sysroot` 或 `-ToolchainFile`。

要兼容较早的 glibc，可以在新系统上运行种子工具，使用目标工具链编译导出的 C++。种子程序的 glibc 版本不会固定应用的最低要求。请按[低版本 glibc 自举说明](LINUX-BOOTSTRAP.md)检查实际使用的头文件、启动对象、库和 OpenSSL，并在目标环境完成一次实际转译。仅运行 `--version` 无法验证动态加载的 OpenSSL。

发包前可用 GNU `readelf` 检查自举程序的直接依赖。以下示例将 glibc 版本上限设为 2.17。

```sh
python3 evaluation/check_linux_glibc.py artifacts/self/native/windaot \
  --target x64 --max-glibc 2.17 --out artifacts/glibc.json
```

报告记录 ELF 哈希、架构、动态库和各版本要求下的符号。弱符号和没有对应导入符号的版本要求也参与检查。超限或无法判定的 glibc 标签会使检查失败。还要在目标系统上用同一份安装包执行转译、编译和运行，检查间接依赖、动态加载的库和内核接口。

Linux 自举中，Mono.Cecil 的签名路径需要完整的 OpenSSL 接口。脚本按种子工具的框架版本和 x64 运行时标识选择 NativeAOT 包，校验 CoreLib 后使用其中的 `libSystem.Security.Cryptography.Native.OpenSsl.a`。当第一轮生成的 `linux-pal-imports.txt` 还列出 `SystemNative_*` 时，脚本从同一目标目录选择 `libSystem.Native.a`。使用自定义缓存可设置 `NUGET_PACKAGES`，也可以用 `-OpenSslPal` 显式提供经自行核对的目标静态库。脚本会在自举后复核所用静态库并将 SHA256 写入 `bootstrap.json`。运行时仍需兼容的系统 OpenSSL 库。

Linux 导出工程按实际直接调用决定是否使用 NativeAOT 静态库。仅需内置摘要接口时不依赖官方包。超出内置范围的 `CryptoNative_*` 会整体切换到目标 OpenSSL PAL，避免两种实现交换不兼容的句柄。网络接口枚举还会链接 `libSystem.Native.a`。本机 Linux x64 和 ARM64 的 glibc 构建会按 `windaot.json` 的框架版本查找 `NUGET_PACKAGES` 或默认的 `~/.nuget/packages`，不会自动下载。

交叉编译或自定义缓存可用 `-DDN2CPP_NATIVEAOT_PAL_DIR:PATH=/absolute/path/to/runtimes/<rid>/native` 指定与目标 ABI 和框架版本一致的包目录。显式 `-DDN2CPP_OPENSSL_PAL:FILEPATH=/absolute/path/to/libSystem.Security.Cryptography.Native.OpenSsl.a` 优先。使用 `DN2CPP_RUNTIME_EXPORT` 时，预编译运行时必须选择同一 OpenSSL 实现和路径。发布时请保留对应包的许可证和第三方声明。

Linux 的命名区域日期数据可选用同一目录中的 `libSystem.Globalization.Native.a`。CMake 会用目标链接器检查导出程序需要的符号，只有检查通过才为该应用启用日历接口。目标仍需安装兼容的 ICU。未找到匹配静态库时，CMake 会说明回退原因。此回退仅适用于编译器保护的 CoreLib 日期路径，应用显式声明的直接调用仍需满足链接要求。

显式指定 `-DDN2CPP_RUNTIME_EXPORT=/path/to/dn2cpp-targets.cmake` 可以在多个工程间复用同一次构建的运行库。新导出记录目标系统、处理器、指针宽度、字节序，以及 `dn2cpp_core.h`、`dn2cpp_metadata.h`、`dn2cpp_cpu_features.h` 和 `dn2cpp_thread_local.h` 的摘要。Linux 还会核对 libc。请保持 GC、全球化、加密和原生库选项与预编译运行库一致，详见[原生构建参数](OPTIONS.md#原生构建与部署)。CMake 配置阶段拒绝已知不匹配的组合，支持迁移源目录和切换 LF/CRLF。旧导出缺少构建时 ABI 记录时，CMake 会检查能找到的头文件并给出警告。更新运行库后请同时重建静态库和导出文件。配置检查无法确认手工替换的二进制与记录一致。

可运行 `python evaluation/check_runtime_export.py --out <新目录>` 验证导入检查。该测试只配置构建目录，实际链接与运行由各平台的回归用例覆盖。

在同一台 Linux x64 主机上使用 Python 3.12 或更新版本运行以下回归。

```sh
python3 evaluation/check_linux_package.py --out artifacts/installed --jobs 2 \
  artifacts/dist-native/*.tar.gz artifacts/dist-managed/*.tar.gz
python3 evaluation/check_linux.py --tool artifacts/native-host/windaot --out artifacts/contracts --jobs 2
```

第一个脚本将可信的本地工具包分别解压到新目录，校验清单、命令行导出和 MSBuild 目标。它要求各包生成的工程完全相同，随后编译首个包生成的工程并将三次原生输出与 CoreCLR 对照。验收自举工具时，请将自举包放在首位或只传入该包。第二个脚本从官方 NativeAOT 编译响应文件核对应用 DLL，使用原始 IL 验证 CoreCLR、NativeAOT 和 WindAOT。可用 `--cases UnixSockets UnixProcess` 选择用例。

默认回归保留内置摘要实现。以下附加用例使用与种子相同的 OpenSSL 静态库，验证增量摘要、签名、公钥导入和验签。将 `OPENSSL_PAL` 设为前述静态库的绝对路径。

```sh
python3 evaluation/check_linux.py --tool artifacts/self/native/windaot --out artifacts/crypto \
  --cases UnixCrypto --openssl-pal "$OPENSSL_PAL"
```

Linux 的套接字、DNS 和命名管道沿用托管框架逻辑，底层使用系统套接字、名称解析和 epoll。测试使用本机回环、Unix 域套接字、临时管道和独立进程。桌面应用运行时还需要应用自身的共享库和显示服务。

### 整理 Windows 和 Linux 自举版

分别用两台主机上 `BootstrapWind.ps1` 生成的 `self/native` 编译器运行 `PackWind.ps1`。官方 NativeAOT 种子和自举版的初始包名都有 `-native` 后缀，请为两者选择独立目录。完成安装与运行验收后，使用 Python 3.11 或更高版本将两份自举包与各自的 `bootstrap.json` 交给[发布整理脚本](../evaluation/stage_selfhost_release.py)。以下示例中每个通配符应只匹配一个文件。

```sh
python3 evaluation/stage_selfhost_release.py \
  --windows win/dist-self/*-win-x64-native.zip win/self/bootstrap.json \
  --linux linux/dist-self/*-linux-x64-native.tar.gz linux/self/bootstrap.json \
  --out artifacts/pre-release
```

脚本只处理可信的本地构建结果。它核对版本、完整 Git 提交、平台、编译器及 CoreLib 哈希，检查每个归档的文件清单，并拒绝混入托管编译器或官方种子的包。新目录只包含后缀为 `-win-x64-selfhost.zip`、`-linux-x64-selfhost.tar.gz` 的两个原始归档和一份 `SHA256SUMS`。脚本不会上传文件。

### Linux 交叉编译与运行

Linux 默认使用 glibc。可显式指定 `--linux-libc glibc`、`musl` 或 `bionic`，对应 MSBuild 属性 `WindAOTLinuxLibc`。三个 ABI 使用独立的目标包、工具链和运行库。`--min-os` 在 Linux 上只适用于 glibc，用于检查 ELF 直接依赖的符号版本上限。[x64 glibc 2.14.1 验证](../evaluation/LinuxGlibc214/README.md)中仅 `Runtime112629` 完整重建，其他用例使用既有二进制复测。未验证 2.14.0，不支持 2.12。

在 Linux x64 主机准备 .NET 11 SDK、Python、CMake、Ninja、GNU 交叉编译器、目标库、`readelf` 和 QEMU 用户模式程序。[glibc 交叉测试脚本](../evaluation/check_linux_targets.py) 使用主机上的 WindAOT 生成指定目标的 C++11 工程，再用对应的编译器生成 ELF 并在 QEMU 中运行。下例使用上文发布的 Linux 原生编译器和 Debian 或 Ubuntu 交叉工具链常见的目录结构。请把 `/path/to/packs` 换成含 `linux-arm` 的[锁定目标包](../tools/Bcl/README.md)目录。

```sh
python3 evaluation/check_linux_targets.py --tool ./artifacts/native-host/windaot \
  --runtime-pack /path/to/packs \
  --out ./artifacts/check-arm32 --target arm32 --jobs 2 \
  --toolchain-file evaluation/linux-gnu.cmake \
  --emulator qemu-arm --sysroot /usr/arm-linux-gnueabihf --cpu cortex-a9
```

| 目标 | GNU 工具链前缀 | QEMU | CPU 示例 |
| --- | --- | --- | --- |
| x86 | i686-linux-gnu | qemu-i386 | 默认 |
| arm32 | arm-linux-gnueabihf | qemu-arm | cortex-a9 |
| arm64 | aarch64-linux-gnu | qemu-aarch64 | 默认 |
| ppc64 | powerpc64-linux-gnu | qemu-ppc64 | power8 |
| ppc64le | powerpc64le-linux-gnu | qemu-ppc64le | power9 |

`--sysroot` 指向 QEMU 查找目标动态加载器与共享库的目录。编译器和链接器的搜索路径由工具链文件配置。CPU 必须同时满足应用及系统库的指令集要求。32 位 Linux 的文件接口要求 64 位偏移与时间戳。大端 PPC64 在 .NET 11 中没有对应的 `Architecture` 枚举名，测试分别检查枚举数值、字节序和运行时标识。

更多架构、工具链前缀和复用同一份程序集的命令见 [Linux 架构与运行验证](LINUX-ARCHITECTURE-MATRIX.md)。`--inputs` 指向包含各测试 `input` 目录的旧输出根目录。`--export-only` 仅导出和校验工程，省略编译和执行。

选用 `--cases Endian BrotliIo` 可检查原生布局和窄整数取址，并让 CoreCLR 与目标程序互相解码 Brotli 帧。它们不在默认用例中。[历史 glibc 回执](../evaluation/LinuxBclRegression/summary-final.json)使用另一组四项探针，19 个目标在 `f002ff3` 完成，RISC-V 64 在 `9888b37` 单独重跑。合计通过 80 项，不能据此推断任一提交都已在全部目标通过。

每个目标使用新的 `--out` 目录。默认检查结构体布局、进程架构、UTF-8、字符串比较器、文件加载异常、流的异步读写和回环套接字，每个程序运行三次。除平台信息按目标修正外，输出均与主机 CoreCLR 对照。脚本在同一目标内复用首次编译的运行库，记录输入哈希、ELF 头、动态依赖和输出摘要到 `targets.json`。QEMU 用户模式共用宿主内核，硬件和特定版本内核的行为还需实机验证。

`StringComparers` 验证默认字符串比较器的类型与单例身份、接口调用以及字典和集合的 `ReadOnlySpan<char>` 查找。大端目标需要特别检查奇数长度的 UTF-16 键。部分小端 CoreLib 会在发布时折叠末尾单字符的字节序分支，转换器在对应的拼接位置恢复目标端的字符顺序。

[`HashSeeds`](../evaluation/HashSeeds/Program.cs) 检查 `HashCode` 在同一进程内的稳定性，以及应用自定义的同名 `Interop.GetRandomBytes` 能否直接调用和通过委托调用。CoreLib 从平台获取种子并管理其生命周期。跨进程比较请使用字典查找等可观察行为，哈希值本身可能变化。

### Linux musl（实验目标）

用 `--linux-libc musl` 或 `WindAOTLinuxLibc=musl` 选择 musl。目标包按 RID 分开，支持 `linux-musl-x64`、`linux-musl-arm64`、`linux-musl-arm`、`linux-musl-x86`、`linux-musl-riscv32`、`linux-musl-riscv64`、`linux-musl-s390x`、`linux-musl-ppc32`（大端 ILP32）、`linux-musl-ppc64`（ELFv2）、`linux-musl-ppc64le`、`linux-musl-loongarch64`、`linux-musl-armv5`、`linux-musl-armv6`、`linux-musl-mips64`、`linux-musl-mips64le`（N64 hard-float）、`linux-musl-mips32`、`linux-musl-mips32le`（O32 hard-float）、`linux-musl-sh4`（小端、双精度硬件浮点）。ARM32 对应 ARMv7 hard-float，ARMv5/v6 对应 soft-float。

先根据[源码 BCL 构建](../tools/Bcl/CoreLib/README.md)和[目标包验证](../evaluation/LinuxMusl/README.md)准备目标匹配的实现包；可打进工具的 `packs/`，也可以用 `--runtime-pack` 指定。以下是 x64 的动态链接工程示例：

```sh
windaot App.dll --platform linux --target x64 --linux-libc musl \
  --runtime-pack /path/to/musl-pack -o artifacts/musl-cpp
export CC=/path/to/x86_64-linux-musl-gcc CXX=/path/to/x86_64-linux-musl-g++
export WINDAOT_TARGET=x64
cmake -S artifacts/musl-cpp -B artifacts/musl-build -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_TOOLCHAIN_FILE="$PWD/artifacts/musl-cpp/LinuxMuslToolchain.cmake"
cmake --build artifacts/musl-build --target app --parallel 2
```

生成的 ELF 必须使用目标 musl 动态加载器；错误的 glibc 工具链、目标 BCL 或预编译原生运行时会被拒绝。`--min-os` 是 glibc 符号版本上限，不能作为 musl 最低版本。当前不承诺静态链接或任意旧版 musl 兼容。

十八个目标均实际通过 RuntimePlatform、BclAbi、Portability、LinuxFileTime64、UnixLibrary（90/90，每项至少两次），各目标还验证了 Unity GC 两种模式。x64 额外验证命名区域文化、默认加密、Portable/Mbed TLS 和实际 TLS1.2/1.3 握手。ARM64/ARM32/x64 有锁定的官方 musl PAL，其余目标使用源码 CoreLib 与内置 PAL（只承诺已验证的 invariant 子集）。x86、ARM32/v5/v6、MIPS32 大小端、RISC-V32、PPC32 和 SH4 使用真正的 Linux guest kernel 验证，避免 QEMU 用户模式的独立 musl 栈查询问题。PPC32 使用 Bootlin e300c3 常规硬浮点依赖闭包，应用以 `-mcpu=750` 构建，在实际 QEMU PowerMac 750 Linux 内核下完成测试；不涵盖所有 PPC CPU 变体。SH4 仅验证小端 SH7751R/R2D+ 64 MiB guest，仍为实验目标。

RISC-V32 需要包含上游修复 [a9ad73295cc1](https://kernel.googlesource.com/pub/scm/linux/kernel/git/kpsingh/linux/+/a9ad73295cc1e3af0253eee7d08943b2419444c4) 的 Linux syscall wrapper。实际验证的 Linux 6.6.93 缺少该修复，独立原生 C `pwrite` 会丢失64位文件偏移的高32位；同一原生程序及五个原托管程序在含修复的未修改 Linux 6.12.60 guest 全通过。这是 RV32 内核 ABI 的要求，并不是给所有 Linux 目标设置统一最低内核版本；不能仅凭内核版本字符串推断是否含该修复。具体工具链、BCL 哈希、ELF 及运行验证证据见[Linux musl 矩阵](../evaluation/LinuxMusl/README.md)。

[musl 1.2.0 专项验证](../evaluation/LinuxMusl/legacy120/expanded/README.md)另有 16 个目标的 80 项运行结果。该批使用独立的编译器版本和运行库基线。

### Linux Bionic（实验目标）

用 `--linux-libc bionic` 或 `WindAOTLinuxLibc=bionic` 生成 Linux 命令行程序。可选 `x64`、`arm64`、`x86`、`arm32`，对应 `linux-bionic-x64`、`linux-bionic-arm64`、`linux-bionic-x86`、`linux-bionic-arm`。ARM32 采用 ARMv7 softfp。要生成含 Activity 的 APK，请使用 [Android 导出入口](ANDROID.md)。

下面使用 NDK 的 LLVM 工具链，`WINDAOT_BIONIC_API` 默认且最低为 28。设置 `ANDROID_NDK_ROOT` 和包含对应 RID 的 `/path/to/packs` 后，在 Linux 上构建。

```sh
windaot App.dll --platform linux --target arm64 --linux-libc bionic \
  --runtime-pack /path/to/packs --invariant-globalization true \
  --crypto-backend portable -o artifacts/bionic-cpp
export WINDAOT_TARGET=arm64
export WINDAOT_BIONIC_LLVM="$ANDROID_NDK_ROOT/toolchains/llvm/prebuilt/linux-x86_64"
cmake -S artifacts/bionic-cpp -B artifacts/bionic-build -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_TOOLCHAIN_FILE="$PWD/artifacts/bionic-cpp/LinuxBionicToolchain.cmake"
cmake --build artifacts/bionic-build --target app --parallel 2
```

NDK 的链接桩无法提供完整运行环境。运行时还需目标 Bionic 加载器和共享库。选择 AOSP 内嵌加载器时另见[工具链说明](../src/WindAOT/templates/build-linux-bionic.md)。[四 ABI 运行记录](../evaluation/LinuxBionic/README.md)中 x64 使用 AOSP 主机 CRT，其他三种架构在 QEMU 中运行设备用户态。核心与加密探针共通过 24/24。另行启用托管 TLS 后，正向测试通过 96/96。上例只选择便携加密，启用托管链和流需另加 `--tls-provider mbedtls`。

### 进程内裁剪

WindAOT 默认直接调用 [ILDiet.Core](../src/ILDiet.Core/DietRunner.cs)。转换阶段在同一进程里完成引用解析、IL 裁剪和 C++ 生成。独立的 `ILDiet` 命令保留给单独的裁剪任务和对照测试。安装 WindAOT 时无需再准备 `ildiet/` 子目录。托管版仍需要相应的 .NET 运行时及发布目录中的依赖文件。

直接引用 `src/ILDiet.Core/ILDiet.Core.csproj` 时，调用方提供入口和完整的引用集合。下面的 `input`、`output` 为路径，`references` 为解析好的 DLL 列表。

```csharp
using Dn2Cpp;

var request = new DietRequest { Input = input, Output = output };
request.References.AddRange(references);
var result = DietRunner.Run(request, log: Console.Out, error: Console.Error);
Console.WriteLine(result.Input);
Console.WriteLine(result.Preservation);
Console.WriteLine(result.Counters["methods.body"]);
```

`DietRunner.Run` 会为每次调用建立独立的请求快照和程序集图。返回值只保留发布结果。DLL、保留描述、`ildiet-result.xml` 和可选的令牌表仍可单独核验。同一份库实例对同一输出目录的发布会串行执行，后一次成功发布会清除过期的代次。若多个消费者还在读取不同代次，请分开指定输出目录。独立进程和其他加载上下文不共享这个锁。

[独立 CLI](../src/ILDiet/README.md) 接受原有直接参数和 v2 XML 协议。在仓库根目录下执行以下命令可核对旧 CLI、新 CLI 和库调用。将 `$oldCli` 指向保留的旧版 `ILDiet.dll`。

```powershell
dotnet publish src/ILDiet -c Release -o artifacts/diet-cli
./evaluation/CheckDietIntegration.ps1 -OldCli $oldCli -NewCli artifacts/diet-cli/ILDiet.dll -Out artifacts/diet-comparison
```

### 全球化模式

WindAOT 接受 [.NET 标准全球化配置](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/globalization)。两个开关分别解析，先用命令行的显式值，其次读取入口 DLL 同目录的 `<应用名>.runtimeconfig.json` 中 `runtimeOptions.configProperties`。未配置时，`InvariantGlobalization` 默认为 `false`，`PredefinedCulturesOnly` 跟随最终的 `InvariantGlobalization` 值。转换工具自己的全球化设置不会成为目标应用的默认值。

| 项目属性 | runtimeconfig 键 | 命令行选项 |
|---|---|---|
| `InvariantGlobalization` | `System.Globalization.Invariant` | `--invariant-globalization <bool>` |
| `PredefinedCulturesOnly` | `System.Globalization.PredefinedCulturesOnly` | `--predefined-cultures-only <bool>` |

项目可以使用标准属性。下例保留不变文化，允许应用构造具有有效名称的文化对象。

```xml
<PropertyGroup>
  <InvariantGlobalization>true</InvariantGlobalization>
  <PredefinedCulturesOnly>false</PredefinedCulturesOnly>
</PropertyGroup>
```

发布目录内的 `WindAOT.targets` 提供显式导出目标。正常 `Build` 不触发转换。目录中存在 `windaot.dll` 时通过 .NET 启动工具，否则直接运行独立原生程序。`WindAOTTarget` 可指定与 `--target` 相同的 CPU，Windows 和 Linux 默认 x64，Apple 按平台与主机选择。下例从源码根目录运行，使用前面发布的工具。

```powershell
$targets = (Resolve-Path artifacts/tool/WindAOT.targets).Path
$dest = [IO.Path]::GetFullPath('artifacts/invariant-project')
dotnet msbuild evaluation/InvariantCultures/InvariantCultures.csproj -restore -t:WindAOT -p:Configuration=Release `
    "-p:CustomAfterMicrosoftCommonTargets=$targets" "-p:WindAOTOutput=$dest" `
    -p:InvariantGlobalization=true -p:PredefinedCulturesOnly=false -p:WindAOTTarget=x64
```

直接转换 DLL 时，也可以同时覆盖两个开关。SDK 可能已在配置文件中写入两项，单独覆盖一项会保留另一项。导出时的 `windaot.json` 和检查时的 `summary.json` 记录生效值及来源。无法解析的开关或重复值会在转换前报错。

```powershell
& $tool $il --invariant-globalization true --predefined-cultures-only true -o artifacts/strict
```

显式配置的键会在应用模块初始化前写入 CoreLib 的 `AppContext`。对于布尔配置，`GetData` 可读到字符串 `true` 或 `false`。对于配置文件中有效的布尔文本，`GetData` 会保留原始拼写和空白。未配置的键仍然缺省。`SetSwitch` 可以覆盖 `TryGetSwitch` 的读取结果。已经在导出时折叠的全球化分支和已经省去的数据不会随运行时调用改变。

- 开启不变模式会在转换时裁剪区域服务路径。导出工程省去 ICU 适配器及按区域的数字、名称与日期数据。Unicode 分类和大小写数据仍然需要。默认限制命名文化，普通地区名会触发 `CultureNotFoundException`。
- 同时设置 `PredefinedCulturesOnly=false` 后，名称验证与规范化复用 CoreLib 原始 IL。命名文化的数字、日期和大小写仍使用不变规则。比较、相等性和散列遵循对应的比较选项。
- 关闭不变模式会保留现有系统区域服务。此时单独开启 `PredefinedCulturesOnly` 也会限制可用的区域名称。各平台的数据版本与可用接口会影响结果，支持范围见下文。
- 两项设置均在导出时确定。复用 `DN2CPP_RUNTIME_EXPORT` 时，预编译运行库必须具有与工程一致的两项设置。Windows 上 MSVC 静态 C/C++ 运行库仍会导入系统区域函数，即使应用没有使用区域数据。部署时需要目标平台支持相应的编译器运行库。

可用 `evaluation/CheckGlobalizationOptions.ps1 -Tool artifacts/tool/windaot.dll -Out artifacts/globalization-options` 复核 MSBuild、配置文件与命令行的组合。使用新目录保存每次检查结果。

Windows x64 的原生对照可从 Visual Studio 开发者 PowerShell 启动。下例让桌面模式和两种不变模式共享相同的入口 DLL。每轮在独立目录设置测试配置，对照 CoreCLR 与原生程序的输出，并检查不变模式是否保留 CoreLib 的大小写与散列方法、是否去掉区域服务。传入 `-NoILDiet` 可以跳过预裁剪作对照。

```powershell
$cases = 'InvariantCultures','ScalarCase','RuneCasing','ScalarConversions','SupplementaryCasing','InvariantErrors','AppContextGlobalization'
$check = @{ Tool = 'artifacts/tool/windaot.dll'; Cases = $cases; Jobs = 2 }
./evaluation/CheckRuntime.ps1 @check -Out artifacts/g-desktop -Globalization Desktop
./evaluation/CheckRuntime.ps1 @check -Out artifacts/g-strict -Globalization Strict -ManagedFrom artifacts/g-desktop
./evaluation/CheckRuntime.ps1 @check -Out artifacts/g-names -Globalization Names -ManagedFrom artifacts/g-desktop
```

上面每条命令都可用 `-RuntimeExport` 指向对应配置的 `dn2cpp-targets.cmake`，避免逐项重编运行库。也可用 `-Globalization Only` 测试桌面模式下的名称限制。测试用例 `AppContextGlobalization` 还会在模块初始化时读取开关并检查 `SetSwitch` 的效果。单独运行 `-Cases UnicodeTables -Globalization Strict` 会核验全部 UTF-16 码元的大小写汇总、Unicode 数值的位表示和普通非对齐读取。

桌面模式从目标 CoreLib 的区域编号表获取 LCID。Windows 通过动态探测使用系统的编号反查接口。旧系统缺少接口时依然支持内置的那部分区域编号。补充平面字符的桌面大小写随可用的系统 ICU 版本变化，缺少对应接口时使用内置映射。`OrdinalIgnoreCase` 的折叠规则独立于系统 ICU 版本。

### 诊断和复现

- `--check` 完成实际可达性分析、尝试生成方法体并核对符号。退出码 0 表示本次静态扫描通过，1 表示仍有转换错误。参数、路径和输入错误通常为 2。即使静态扫描通过，仍需编译、链接、运行并比较输出。
- `--report <新目录>` 保留检查数据。先看 `s0-measure.tsv` 的状态、计数和符号核对是否执行，再看 `s0-gaps.tsv` 的首个失败及调用链。修好一个失败后，同一方法内可能暴露下一处失败。
- `summary.json` 汇总一次完整扫描的输入散列、框架版本、程序集依赖、方法体数、原生边界、默认返回和反射提示。`s0-assemblies.tsv` 记录程序集身份及声明依赖，`s0-bodies.tsv` 按程序集、类型、方法、元数据标记和符号列出编译结果。泛型共享后计数不可直接当作原始 IL 方法数。
- `s0-runtime-types.tsv` 记录由运行库表示的类型。查 `s0-boundaries.tsv` 中的 `bounded-default`、`s0-bounded-imports.tsv` 和 `reflection-unrecognized.tsv`，确认是否需要补原生调用、反射根或运行时语义。可用 `python evaluation/verify-report.py <报告目录>` 检查内部一致性。
- 默认保留 `System.Enum` 的反射元数据。可额外传 `--reflection-root "Namespace.Type, Assembly"`。用 `--no-ildiet` 做裁剪对照，仍会按入口分析闭包。内存受限时先用 `--jobs 1`。进程环境变量 `DN2CPP_MAX_HEAP_MB` 可设置托管堆预算，不限制整个进程的驻留内存。
- `--cpp-unit-kib 4096` 将分片目标设为约 4 MiB，默认值为 1024 KiB。每个方法或完整类型块保持连续，所以单个源文件可以超过目标值。分片增大通常会减少重复解析头文件的次数，也可能提高单次编译的峰值内存。比较时保持输入、裁剪、编译选项和并发数一致，查看 `windaot.json` 中的 `cppUnitKiB` 与 `translationUnits`。
- 导出的 `windaot.json` 包含工具版本、主机框架、目标、入口及引用散列、原生资源数量等。`SHA256SUMS` 覆盖导出时除清单本身之外的每个文件，可以用 `sha256sum -c SHA256SUMS` 复核。它不提供签名认证。只编译信任的程序集。

## 目标和工具链

| 目标 | 转换主机 | 原生构建 |
| --- | --- | --- |
| Windows 桌面 | Windows | `--target x64`、`x86`、`arm64` 或实验性 `arm32`，由 `Build.ps1` 读取目标。各 CPU 的默认最低版本见[桌面导出](#转换自己的应用) |
| Windows 应用包 | Windows | `--windows-model uwp`、`store`、`phone81`、`phone80` 分别选择 SDK、CRT 和打包工具，详见[应用包与设备限制](../evaluation/WindowsApps/README.md#已验证范围) |
| Linux glibc x64、x86、ARM32、ARM64、PPC64、PPC64LE | Linux 或 WSL | 运行 `./windaot` 或 `dotnet windaot.dll`，选择目标并指定 CMake 工具链 |
| Linux glibc 实验目标 | Linux 或 WSL | `armv5`、`armv6`、`ppc32`、`mips32`、`mips32le`、`mips64`、`mips64le`、`riscv32`、`riscv64`、`s390x`、`loongarch32`、`loongarch64`、`sh4`、`sparc64`，见[测试矩阵](LINUX-ARCHITECTURE-MATRIX.md) |
| Linux musl、Bionic 实验目标 | Linux 或 WSL | 分别使用 `--linux-libc musl` 和 `--linux-libc bionic`，可选 CPU 见[平台矩阵](PLATFORMS.md#linux) |
| macOS ARM64、x64 | Mac 可直接生成 Xcode 工程 | `--platform macos --target arm64` 或 `x64`，用 macOS SDK 和 Apple Clang 构建 |
| iOS ARM64、模拟器 ARM64 和 x64 | Mac 可直接生成 Xcode 工程 | `--platform ios --abi device` 或 `--abi simulator`，分别使用 iPhoneOS 和 iPhoneSimulator SDK |
| Mac Catalyst ARM64、x64 | Mac 可直接生成 Xcode 工程 | `--platform maccatalyst --target arm64` 或 `x64`，使用 macOS SDK 的 `iosmac` 变体 |
| tvOS ARM64、模拟器 ARM64 和 x64 | Mac 可直接生成 Xcode 工程 | `--platform tvos --abi device` 或 `--abi simulator`，分别使用 AppleTVOS 和 AppleTVSimulator SDK |
| visionOS ARM64、模拟器 ARM64 | Mac 可直接生成 Xcode 工程 | `--platform visionos --abi device` 或 `--abi simulator`，使用 XROS 或 XRSimulator SDK 与对应 PAL |
| watchOS armv7k、arm64_32、arm64 及模拟器 | Mac 上使用匹配的 Apple 工具链 | `--platform watchos --abi watchos-arm64_32` 选择 AArch64 ILP32，其他组合见[各架构验证表](../evaluation/Apple/EXPANDED.md#原生探针矩阵) |
| 历史 macOS 与 iOS 实验 | Mac 上使用历史 SDK 和匹配的 PAL | [macOS i386、iOS ARMv6 与 ARMv7](../evaluation/Apple/LEGACY.md) 需按 CPU 选择 SDK、链接器和最低版本 |
| Android armeabi-v7a、arm64-v8a、x86、x86_64 | Windows 或 Linux | [使用目标实现包导出 Gradle 工程](ANDROID.md)，由 NDK 分 ABI 构建 |
| Android 历史 ABI 实验 | Windows 或 Linux | r16b 可另选 `armeabi`、`mips`、`mips64`，需要含目标实现的锁定包和不变全球化，见 [APK 验收范围](../evaluation/AndroidHistorical/Gradle/APK.md) |
| Android RISC-V 实验 | Windows 或 Linux | 显式传入 `--abi riscv64`，使用 API 35 工具链和不变全球化，见[用户态验证范围](../evaluation/AndroidRiscv64/README.md#verified-scope) |

`auto` 对 Windows 和 Linux 选择 x64，对 Apple 通常选择 ARM64。Intel Mac 上的 macOS、Mac Catalyst 和支持 x64 的模拟器默认 x64。Apple 的设备与模拟器即使 CPU 相同也要分别导出。历史 SDK 的 ARMv6、ARMv7、ARM64 三份单切片 iOS 应用在[同一台 iPad mini 4（iOS 10.0.2）](../evaluation/Apple/LEGACY.md#ipad-mini-4-真机验证)上运行。现代设备的 IPA 检查与模拟器执行范围见[Apple 矩阵](PLATFORMS.md#apple)。

在 Windows x64 主机编译 ARM64 时，请安装 Visual Studio 的 MSVC ARM64/ARM64EC 组件和对应的 Windows SDK 库。每种架构使用独立构建目录。显式目标与 `-Arch` 冲突时脚本会在配置之前报错。将下例的 `D:/packs` 换成包含 `win-arm64`、`win-x64` 和 `win-x86` 的完整锁定包目录。

```powershell
$windowsPacks = (Resolve-Path D:/packs).ProviderPath
& $tool $il --target arm64 --runtime-pack $windowsPacks -o artifacts/arm-project
pwsh -NoProfile -File artifacts/arm-project/Build.ps1 -Jobs 2
```

[架构回归](../evaluation/CheckWindowsTargets.ps1) 默认编译一次 `RuntimePlatform`，复用同一份 IL，按目标分别导出、核对 CoreLib 摘要、构建并检查 PE 头。在 Windows x64 上会实际执行 x64、x86 程序，ARM64 只报告链接结果。可用 `-NoILDiet` 对照原始程序集。

```powershell
./evaluation/CheckWindowsTargets.ps1 -Tool $tool -RuntimePack $windowsPacks -Out artifacts/windows-targets -Jobs 2
```

ARM32 使用[单独的构建检查](../evaluation/WindowsArm32/README.md#reproduce-the-build)，需要 `win-arm`、v143 的 x64 到 ARM 工具以及包含 `um/arm` 和 `ucrt/arm` 的 SDK。Windows 10 ARM32 build 15035 的 QEMU 桌面运行与 Windows RT 8.1 的入口前阻断分别记录，不能据此推断 ARM32 应用包已激活。

进程的 CPU 和指针宽度由目标 C++ 编译器决定。系统架构取自操作系统。Windows x64 上运行的 x86 程序会得到 `ProcessArchitecture=X86`、`OSArchitecture=X64` 和 `RuntimeIdentifier=win-x86`。大端 PPC64 在 .NET 11 的 `Architecture` 中没有对应成员。WindAOT 对该进程返回未映射值 `-1`，glibc 运行时标识为 `linux-ppc64`。小端 PPC64LE 使用标准枚举成员 `Ppc64le`。

上表是 CLI 可选择的架构。没有运行证据的目标仍需验证。不要把 Windows 主机的框架实现直接用于 Linux。
显式指定目标时 CMake 会检查指针宽度、CPU 和字节序。Windows MSVC 以其可用的最低标准模式编译。严格 C++11 验收采用 GCC 的 `-std=c++11 -pedantic-errors`。

```sh
dotnet /path/to/tool/windaot.dll /path/to/App.dll --target x64 -o App-cpp
cmake -S App-cpp -B App-build -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DDN2CPP_PORTABLE_WIDE=ON -DDN2CPP_USE_LIBM_CBRT=ON \
  -DCMAKE_CXX_FLAGS=-pedantic-errors
cmake --build App-build --target app --parallel 2
```

交叉编译时改用 `--target arm32`、`ppc64` 等选项，CMake 配置时传入 `-DCMAKE_TOOLCHAIN_FILE=...`。
向量的最高位掩码直接按各通道的位模式提取，浮点正负零及不同符号的 NaN 也保留符号位。C++11 通过不同的重载选择普通窄化和整数饱和窄化。浮点窄化遵循托管转换规则。`VectorMasks` 可与 CoreCLR 对照。单独编译 `evaluation/VectorMasks/native.cpp` 时，将 `runtime/core` 和 `third_party/highway` 加入头文件搜索路径，分别启用和禁用 `DN2CPP_USE_HIGHWAY` 可覆盖两套实现。

[`VectorConversions`](../evaluation/VectorConversions/Program.cs) 逐位比较浮点和整数向量间的双向转换，包括舍入边界、无穷大和 NaN。以目标架构的 .NET 程序输出作为 [C++ 探针](../evaluation/VectorConversions/native.cpp) 的标准输入，可额外检查 8、16、32 和 64 字节宽的向量。`ConvertToInt64Native` 对越界值的处理在 x86 和 x64 上不同，比较时应使用对应架构的基准。ARMv7 NEON 仍可转换 32 位元素，缺少双精度向量时由标量代码转换 64 位元素。

配置、编译和实际运行是三项不同的验证。ARM32 和大端 PPC64 的 QEMU 覆盖不代表实际设备、GPU 和操作系统都已验证。

部分 .NET 11 框架程序集在构建时已经折叠了指针宽度或字节序判断。对于识别出的 CoreLib 方法，WindAOT 按目标指针宽度处理原生整数位运算和 `SpanHelpers` 的字节、字符比较步长。读取 Unicode 表时复原小端索引和数值，普通 `Unsafe.ReadUnaligned` 仍然遵循目标字节序。更换框架版本时可用 `NativeBitWidths`、`SpanWordWidths`、`OrdinalBlocks` 和 `UnicodeTables` 复核这些路径。

`IntPtr` 和 [`UIntPtr`](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/UIntPtr.cs) 的构造函数按源参数的有符号性扩展整数。在 32 位目标上，64 位参数超出范围时，创建新值和原地调用构造函数都会抛出 `OverflowException`。普通 `unchecked` 转换仍允许截断。

`SpanCopyLengths` 覆盖 `Span<T>` 和 `ReadOnlySpan<T>` 的 `CopyTo`、`TryCopyTo`。容量比较和元素计数按 CoreLib IL 使用无符号语义。测试包含双向重叠、空区间、目标过短和含托管引用的元素，并在复制后触发 GC。

### Windows 桌面线程

Windows 可执行程序在调用模块初始化器前设置入口线程的 COM 单元。入口标有 `[STAThread]` 时选择 STA，否则默认使用 MTA。共享库保留宿主的线程设置。此顺序参考 [NativeAOT 的入口生成代码](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/IL/Stubs/StartupCode/StartupCodeMainMethod.cs#L105-L125)。

STA 线程等待 Windows 内核事件时，`WaitOne` 和只包含系统句柄的 `WaitAny` 允许 COM 分派调用。回调可能在等待结束前进入应用代码。STA 上不能用 `WaitAll` 同时等待多个对象，`WaitAny` 最多接受 63 个句柄。涉及运行库内部任务事件的混合等待仍走原来的调度路径。相关行为见 [.NET 的 Windows 等待实现](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/libraries/System.Private.CoreLib/src/System/Threading/WaitHandle.Windows.cs)和 [CoWaitForMultipleHandles](https://learn.microsoft.com/en-us/windows/win32/api/combaseapi/nf-combaseapi-cowaitformultiplehandles)。

可用 `WindowsApartments`、`WindowsRuntime`、`WindowsInterop` 三个用例检查入口线程、消息分派和句柄生命周期。`WindowsApartments` 会创建一个仅接收消息的本地窗口，验证工作线程发出的同步请求能在等待期间完成。

### 原生句柄和连接字符串

单个字符串的 `[MarshalAs(UnmanagedType.LPTStr)]` 在 Windows 和 Linux 上均使用 UTF-16，优先于方法或结构体的 `CharSet`。`StringArrayMarshalling` 验证参数、字段、返回值和输出参数。另传 `--null-return` 可单独观察原生返回空指针时的差异。在 .NET 11.0.1 的两种 x64 平台，WindAOT 与 CoreCLR 返回 `null`，官方 NativeAOT 返回长度为零的字符串。

按值传入的 `[MarshalAs(UnmanagedType.LPArray)] string[]` 使用原生字符串指针表。元素编码默认取自方法的 `CharSet`，显式的 `ArraySubType = UnmanagedType.LPStr` 或 `LPWStr` 优先。前者在 Windows 使用系统 ANSI 代码页，在 Linux 使用 UTF-8，后者使用 UTF-16。空引用、空数组、数组内的空引用和空字符串各自保留。传入和回写的槽数取托管数组长度。该规则只覆盖按值数组形参。显式的 `LPUTF8Str` 数组元素在 .NET 11 的 CoreCLR 与 NativeAOT 上测试结果有差异，目前会报告不支持。

`StringArrayMarshalling` 用同一原生库检查字符集覆盖、非 ASCII 字符、空值，以及 `[Out]` 和 `[In, Out]` 的回写。可在 Windows 运行 `CheckRuntime.ps1 -Cases StringArrayMarshalling`，在 Linux 为 `check_linux.py` 增加 `--cases StringArrayMarshalling`。

P/Invoke 对 `SafeHandle` 参数按实际继承关系处理。调用期间通过 CoreLib 的 `DangerousAddRef` 借用句柄，正常返回或异常退出时按逆序释放。即使参数声明为基类，`SafeWaitHandle` 仍使用平台等待对象的引用计数。返回具体托管句柄类型时，包装对象需要无参构造函数。这里的支持范围是按值传入的参数和直接返回的句柄。

`SafeHandleCalls` 在 Windows 原生等待中途释放包装对象，检查句柄何时关闭。它还会令第二个参数的获取失败，检查第一个参数能否正常释放。传入空句柄对象的用例在 Windows x64 的 .NET 11.0.1 上有一个差异。WindAOT 和 CoreCLR 抛出 `ArgumentNullException`，NativeAOT 抛出 `NullReferenceException`。`ConnectionStrings` 检查连接字符串解析和框架诊断提供程序的对象身份。没有启用跟踪侦听器时，提供程序仍执行自己的托管初始化和方法。底层事件传输没有启用。

内存映射按目标系统选择实现。以 Windows 为目标时，`MemoryMappedFile`、视图流和访问器使用框架程序集中的原始 IL。请保留对 `System.IO.MemoryMappedFiles` 的引用。`MappedFiles` 创建一个独立的命名映射，测试再次打开、只读视图、非对齐偏移和文件流所有权。Linux 和 Android 目标使用运行时的文件映射实现。ILDiet、类型注册和代码生成遵循同一个目标设置。

`MappedFilePortable` 用两个视图检查非对齐偏移、泛型数组读写、刷新后的文件内容和反射类型身份。指定工具路径和输出目录后，Windows 的 `CheckRuntime.ps1` 可追加 `-Cases MappedFilePortable`，Linux 的 `check_linux.py` 可追加 `--cases MappedFilePortable`。跨宿主复查时使用同一份 DLL、相同目标的运行时包和相同参数，并加上 `--closure` 比较 `types.tsv`、`methods.tsv` 与 `bodies.tsv`。

### 结构体与数组封送

通过 `ref`、`out` 或一维数组传入原生函数时，部分顺序布局和显式布局的结构体需要逐字段转换。例如，托管的 `bool` 占一个字节，原生的 `BOOL` 占四个字节。编译器分别计算原生偏移与数组步长，按字段声明顺序处理重叠区域，按参数顺序写回输出。显式指定的 `Size` 与字段末端取较大值。按值传入的结构体仍需满足目标平台的寄存器和栈传参规则。

[NativeUnionMarshalling](../evaluation/NativeUnionMarshalling/Program.cs) 覆盖嵌套联合体、非对齐字段、输出数组、共用同一缓冲区的多个参数及最后错误码。新增的逐字段缓冲区只处理无需管理对象引用或额外分配的记录。结构体字段的 `CharSet.Auto` 按 [NativeAOT 的封送规则](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/Common/TypeSystem/IL/Stubs/StructMarshallingThunk.cs) 使用 UTF-16。Linux x64 的 .NET 11.0.1 CoreCLR 在这项测试中使用单字节字符，`--layout-details` 单独记录差异。

[MarshalDirectives](../evaluation/MarshalDirectives/Program.cs) 检查声明导入的程序集是否禁用运行时封送。禁用时，按引用或数组参数在查找入口点前抛出 `MarshalDirectiveException`。普通标量调用仍可用。需要运行时封送的自动布局结构体按引用传递时也会被拒绝。自动布局结构体数组仍不支持。

### Windows 互操作

`WindowsMarshalling` 通过系统 API 检查 `ref/out bool`、指向 GUID 的 `LPStruct`、可直接传递的结构体数组、回调和定长字符缓冲区。传入按顺序布局、直接继承 `object` 的类时，会创建只包含字段的原生副本。默认复制输入，标有 `Out` 时写回。字符缓冲区的宽度取决于声明类型的 `CharSet`，在 Windows 上 `Auto` 采用 UTF-16。

`Marshal.StructureToPtr<T>` 对顺序布局值类型按字段转换，支持 `LPWStr`、`LPStr`、`LPUTF8Str`、固定 Unicode 字符串和元素可直接复制的定长数组。指针字段在 Windows 上使用 COM 任务分配器。`PtrToStructure<T>` 保留调用者对原生内存的所有权。复制结构体的原生字节时，指针仍指向同一批字符串。最后一次使用完后，对这批字段调用一次 `DestroyStructure<T>`，另行释放外层内存。

`NativeTextFields` 检查复制后触发 GC、重复读取、替换旧值、非对齐地址以及独立的 BOOL 和 ANSI 字符。Windows x64 上，定长数组为 `null` 或长度不足时，WindAOT 遵循 .NET 11.0.1 CoreCLR 的表现，分别将对应区间清零或抛出 `ArgumentException`。同一份输入在 NativeAOT 下分别保留旧内容或接受短数组。`NativeTextMismatch` 检查含引用的嵌套结构、显式布局、特殊分配器等不受支持的组合，诊断会指出相关类型和字段。

`Marshal.GetDelegateForFunctionPointer<T>` 允许托管代码把数值数组和显式指定编码的字符串传给原生函数。反方向回调仍需要可直接传递的签名，不能从裸指针推断数组长度。`UnalignedVariants` 检查显式布局中偏移 4 的双精度值和不含 GC 引用的嵌套结构体，生成的 C++ 会在编译时检查偏移和总大小。

在 `LayoutKind.Explicit` 中，多个对象、接口、字符串或数组引用可以共用同一个按指针宽度对齐的槽。`UnalignedVariants` 同时验证按值复制、按引用写入、数组元素、GC 后读取和置空。`--check` 和导出都拒绝引用与整数或部分字节重叠、引用未对齐，以及无法证明引用槽完全相同的嵌套结构体重叠。`ExplicitLayoutMismatch` 覆盖前三种诊断。

[`Unsafe.BitCast<TFrom,TTo>`](../evaluation/BitCastContracts/Program.cs) 按目标平台的实际存储宽度检查大小。任一类型是引用类型或两者大小不同时，调用会抛出 `NotSupportedException`。大小相同的值类型可以包含托管引用或按引用字段。转换保留原始字节顺序。

Windows 上的 `CharSet.Auto` 同时决定字符串编码、字符宽度和带后缀的入口点查找。声明了 `ExactSpelling` 时按原名查找。`WindowsStringOwnership` 验证 CoreLib 中的 `Marshal` 初始化、系统代码页、HGlobal 和 CoTaskMem 分配与释放。Windows 上由原生函数返回且要求托管端释放的字符串使用 `CoTaskMemFree`，由托管端传入且未被替换的缓冲区仍归 GC 管理。

声明 `[DllImport(..., PreserveSig = false)]` 时，原生函数返回 32 位 HRESULT。非 void 的托管返回值通过最后一个输出指针传递。直接导入和运行时加载共用这份签名。负值触发异常，正数状态也属于成功。`WindowsHResults` 使用系统 GUID、COM 初始化和 WinRT 字符串例程验证这条路径。异常映射只覆盖运行库已识别的 HRESULT，其他负值保留错误码并使用 `COMException`。此处没有实现 COM `IErrorInfo` 的传递。

命名互斥量沿用 Windows CoreLib 的创建和错误处理逻辑。封送器通过 `SafeHandle.SetHandle` 写入实际的 `SafeWaitHandle` 存储，所有者在最后一个危险引用释放后关闭句柄。`NamedMutexHandles` 检查重复打开、跨线程互斥、释放和与同名事件的冲突。

### COM 可调用包装

在 Windows 上，`ComWrappers.GetOrCreateComInterfaceForObject` 沿用 .NET 11 CoreLib 的接口表、对象身份缓存和释放逻辑。运行库提供 `IUnknown` 的查询和引用计数回调。首次导出或重新取得引用时，运行库为托管对象建立强引用。最后一个原生引用释放时解除强引用，存活的托管对象仍可再次导出。

`ComWrapperCalls` 检查八个接口、重复查询、原生线程回调、重入和托管对象的回收。`GeneratedComCalls` 使用 .NET 的源生成器，验证接口身份、方法调用与异常返回值。生成代码保留 `UnmanagedCallersOnly` 声明的调用约定。导出包装时，CoreLib 的指针位宽必须与目标一致。内建 COM 互操作和 `IDispatch` 仍在此范围之外。

UWP 的 `TrackerSupport` 使用 CoreLib 的 `IReferenceTrackerTarget` 接口和独立的跟踪引用计数。`ComTrackerCalls` 验证七个虚表槽、对象身份、Peg 和 Unpeg 以及最后一个引用释放后的回收。运行库保守地保留还有跟踪引用的托管对象，尚不回收 XAML 与托管堆之间的引用环。其他目标请求 `TrackerSupport` 仍会抛出 `PlatformNotSupportedException`。

反向包装由 [CoreLib ComWrappers](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/ComWrappers.cs) 注册和释放。UWP 接管跟踪管理器的四个运行时调用，保留 CoreLib 的弱代理集合和按 COM 上下文清理的逻辑。`ComTrackerRcw` 使用 Windows SDK 接口并发导入同一个原生实例，在 CoreWindow 的 STA 和工作线程 MTA 上分别发出清理通知。由于 Boehm 持有收集锁时不能安全调用 COM，弱代理消失后的断开通知在终结阶段执行，晚于 CoreCLR 的根扫描。

### 动态接口与外部 COM 对象

源生成的 COM 接口可通过 `ComInterfaceMarshaller<T>` 访问外部 `IUnknown`。普通接口映射不匹配时，运行库将实际对象和请求的接口交给 CoreLib 的 [`IDynamicInterfaceCastable`](https://learn.microsoft.com/dotnet/api/system.runtime.interopservices.idynamicinterfacecastable) 辅助方法。实现接口必须带有相应标记，调用时继续使用原始对象。按类型缓存的静态结果不包含实例返回的动态结果。

`GeneratedComCalls` 验证查询接口、方法派发、HRESULT、接口指针回传和引用平衡。测试脚本另以 `--instances` 验证同类对象能返回不同的接口实现，检查直接调用和委托。Windows x64 上用同一份测试 DLL，.NET 11.0.1 CoreCLR 与 WindAOT 的三次读取得到 `1, -2, 1`，官方 NativeAOT 得到 `1, 2, 1`。普通外部 COM 测试在三者上都通过。反射调用、解释器与泛型虚方法入口尚未完成同等验证。

### 类型 GUID

`Type.GUID` 按类型定义读取 `GuidAttribute`。没有标注时，运行库在进程内生成并缓存一个 GUID。同一泛型定义的各个封闭类型共享这个值。跨进程需要稳定标识时，应显式标注 GUID。[TypeGuids](../evaluation/TypeGuids/Program.cs) 也检查无效标注和没有类型定义的类型。

### 通过反射调用封闭泛型的方法

`ForwardedMethods` 检查 `Type` 参数经直接调用传递到 `MakeGenericType`，再通过 `GetMethod` 查询、调用或创建委托的情形。ILDiet 和 C++ 后端按同一组实参选择方法。仅查询方法名称时只需要元数据。不同封闭类型即使共享了生成代码，也各自保留静态字段。

编译器还会跟踪通过参数、非泛型闭包及只读字段传递的已知 `PropertyInfo` 和 `MethodInfo`。[`ForwardedProperties`](../evaluation/ForwardedMethods/ForwardedProperties.cs) 测试直接读写属性，[`ForwardedAccessors`](../evaluation/ForwardedMethods/ForwardedAccessors.cs) 测试先取得访问器再调用。只读属性值时保留 getter，只写时保留 setter。`GetGetMethod()` 的公开性限制仍然生效。无法确定所有调用方的参数仍会报告未知来源。

[`LoadMessages`](../evaluation/LoadMessages/TypeLookup.cs) 检查 `Type.GetType` 和 `Assembly.GetType` 查找失败时的异常类型、参数名、`TypeLoadException.TypeName` 及错误码。普通模式对照 CoreCLR 的共同语义。添加 `--messages` 后还会输出完整消息，嵌套类型和不存在的程序集按同版本官方 NativeAOT 的格式核对。

这条分析覆盖单个泛型实参、固定方法名及默认或固定的 `BindingFlags`。调用方提供运行时类型或方法名时，仍需检查反射诊断和保留范围。

### 方法句柄

`ldtoken` 的方法操作数会保留对应的反射记录和可调用方法体。构造函数还会保留类型的分配路径。即使多个实例共用一份代码，`MethodBase.GetMethodFromHandle` 仍使用元数据声明和实际泛型参数解析目标。泛型类型上的成员应传入声明类型句柄。句柄的 `Value` 仅表示当前进程内的身份，不能作为调用地址。

`ExpressionMembers` 用编译器生成的表达式树检查属性、重载、构造和封闭泛型调用。`MethodHandleIdentity` 检查句柄往返、继承成员和泛型声明。`--strict` 额外按 CoreCLR 行为验证同一反射对象和无效句柄抛出的异常。Windows x64 的 .NET 11.0.1 NativeAOT 在这两项上有所不同，返回的访问器可以是等价的新对象，传入空句柄时观察到 `NullReferenceException`。

### 字段句柄

字段的 `ldtoken` 和 `FieldInfo.FieldHandle` 使用声明类型及字段定义标识成员。通过派生类型查到的继承字段仍使用原声明类型。泛型声明上的字段需要传入类型句柄。共享代码的兼容引用类型实例可以重新绑定实例字段，静态字段仍属于各自的封闭类型。用于数组初始化的 RVA 数据继续走原有数据路径。

[FieldHandles](../evaluation/FieldHandles/Program.cs) 检查闭包中的表达式树、字段读写、句柄装箱和整数往返。`--invalid` 单独对照 CoreCLR 的异常类型。传入默认字段句柄时，WindAOT 与 CoreCLR 抛出 `ArgumentException`，实测 .NET 11.0.1 NativeAOT 抛出 `NullReferenceException`。

### 表达式树

`Expression<T>.Compile()` 和 `LambdaExpression.Compile()` 运行框架提供的 `LightCompiler` 与 `LightLambda` 解释器。AOT 环境保持动态代码开关关闭。运行库使用已生成的委托调用入口在强类型签名和解释器的对象数组之间转换。此路径支持可装箱的按值参数和按引用参数。对于 `ref` 和 `out`，运行库按实际元素类型装箱，并在返回或托管异常传播时写回。指针、无法装箱的元素和按引用返回值仍不受支持。

当 `Expression.Call` 接受能静态确定的 `MethodInfo` 时，编译器保留该目标的可调用入口，包括经方法参数转发的情况。只查询成员名时仍可只保留元数据。动态产生的成员身份需要单独验证反射根。

表达式库有时会把 `Type.GetMethod` 的结果缓存在字段中，稍后才通过解释器调用。[官方裁剪器](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tools/illink/src/ILLink.Shared/TrimAnalysis/HandleCallAction.cs#L1643-L1651)在查找时就标记匹配的方法。对于通常直接内联的运行库方法，WindAOT 在声明类型、名称、绑定标志和参数类型都已知时，为匹配的重载保留可调用入口。[ExpressionOperators](../evaluation/ExpressionOperators/Program.cs) 检查缓存的运算符、闭包中变化的值、空字符串引用和错误的重载请求。

`InterpreterDelegates` 覆盖值类型复制、可空值、无返回值、引用写回、带 `out` 的字典查询、异常传播和纯查询的保留边界，`PropertyExpressions` 验证属性变化和泛型访问器。还可以在下文给出的 `CheckRuntime.ps1` 命令中指定 `-Cases ReactiveAutoRefresh`，该用例需要还原 DynamicData 9.5.0 与 System.Reactive 7.0.0，验证数据绑定的添加、筛选、排序、移除和取消订阅。

### 反射标注与成员查找

`DynamicallyAccessedMembers(PublicConstructors)` 决定哪些已知类型需要保留公开构造函数。ILDiet 与 C++ 后端共用类型流分析，跟踪 `Type`、`TypeInfo` 和 `IReflect` 的参数、字段、属性及返回值。对能确定来源的直接 `ref` 传参，分析先读取传入的类型，再使可能被改写的值失效。纯 `out` 参数只按被调用方的写入处理。复杂别名仍会使分析失去具体类型。

带有该标注的 `string` 也可以传递类型名。编译器按实际参数位置、字段、属性和返回值上的标注解析已知字符串。按照 [ILLink 的字符串解析规则](https://github.com/dotnet/runtime/blob/v11.0.1/src/tools/illink/src/ILLink.Shared/TrimAnalysis/RequireDynamicallyAccessedMembersAction.cs#L60-L69)，外层类型和各级泛型实参都需要指定程序集。[TypeNameFlow](../evaluation/TypeNameFlow/Program.cs) 覆盖两个封闭泛型各自的静态状态、未标注的字符串、缺失类型和不应保留的构造函数重载。运行时才产生的任意名称仍需显式保留其反射目标。

`DynamicDependency` 从可达的方法或字段引入依赖。传入 `typeof(T[][])` 或 `typeof(T[,])` 时，成员查找作用于元素类型的定义。传入 `typeof(Cell<int>)` 时，依赖作用于 `Cell<>` 的定义，适用于实际出现的封闭类型。仅在标注中出现的 `Cell<int>` 不会因此单独实例化。这项[定义查找规则](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/DynamicDependencyAttributesOnEntityNode.cs#L79-L85)只用于解析 `DynamicDependency` 的类型参数，普通反射仍保留原始的数组和泛型身份。

默认的 `aggressive` 模式按需保留入口程序集的方法记录。只标注一个重载，不会连带公开其他未使用的重载。按名称查找和方法句柄仍可要求保留元数据。比如 [DependencyMethods](../evaluation/DependencyMethods/Program.cs) 中的 `Select(int)` 可以直接调用，开放泛型 `Fold<T>(T)` 可以枚举，直接调用时抛出 `InvalidOperationException`。需要按运行时输入发现整个类型的方法时，可以使用 `--reflection-root` 明确保留该类型的成员表。保留成员表本身不能保证任意方法都有可执行代码。

在独立程序的 `aggressive` 模式下，入口程序集为对象布局保留的类型句柄不一定能通过 `Type.GetType` 查到。[NameVisibility](../evaluation/NameVisibility/Program.cs) 验证了类型字面量、嵌套类型、基类、泛型实参和可达标注，也检查了仅调用静态方法的情形。程序枚举入口程序集中的类型、使用热更新或选择 `conservative` 和 `none` 时，保留更完整的名称表。

只查询派生类声明的虚方法时，`GetBaseDefinition()` 和继承特性仍会沿重写链读取基类声明。[DeclaredOverrides](../evaluation/DeclaredOverrides/Program.cs) 检查普通虚方法和开放泛型虚方法。WindAOT 让选中的声明保留对应基类的元数据，遇到新虚槽时停止。此处以 CoreCLR 的完整继承结果为准。官方 [NativeAOT 的查找实现](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/MethodInfos/RuntimeMethodInfo.cs#L94-L112) 也沿链查找，但裁剪后父类记录可能缺失，Linux 测试会单独记录它的实际结果。

### 依赖注入

返回值标注只能说明调用方可以使用哪些成员。若同一模块内的静态方法直接返回某个同类型参数，分析还会把该参数的具体类型传给调用方。例如 `static Type Select(Type ignored, Type selected) => selected` 只传递第二个参数。当前识别范围是没有异常处理的短方法，忽略填充用的 `nop` 后必须只剩 `ldarg` 和 `ret`。调用其他方法或变换参数的代码不会据此推断类型身份。

`Microsoft.Extensions.DependencyInjection` 注册开放泛型时，编译器从 [ServiceDescriptor 的类型构造函数](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/Microsoft.Extensions.DependencyInjection.Abstractions/src/ServiceDescriptor.cs#L21-L46) 追踪服务与实现的对应关系。实现参数由 `DynamicallyAccessedMembers` 的公开构造函数标注确定，另一项未标注的 `Type` 参数提供服务类型。封闭实现沿用原始标注指定的成员范围。标注本身无法表达两个类型将共用一组泛型实参，因此这里仍需要描述符的配对规则。

每次调用都保留各个 `Type` 参数的来源，经过改变参数顺序的辅助方法时仍按同一次调用配对。这也覆盖了框架自带的注册扩展方法和带键重载。使用工厂委托或现成实例的重载不产生按类型构造的依赖。

若两个参数各自由多条控制流合并而来，分析可能无法恢复它们之间的关联。参数配对只沿能确定目标方法的调用传播，遇到无法确定的虚分派或可改写的引用参数时停止。

服务请求沿 `Type` 参数追踪到 `IServiceProvider`、`IKeyedServiceProvider` 和 `ISupportRequiredService`。直接调用具体提供程序时，编译器通过接口映射确认实际实现，只把第一个参数当作请求类型。[ServiceRequests](../evaluation/ServiceRequests/Program.cs) 同时覆盖自定义提供程序、同名的无关方法和类型键。对于使用 [MakeGenericType](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/Microsoft.Extensions.DependencyInjection.Abstractions/src/ServiceProviderServiceExtensions.cs) 构造 `IEnumerable<T>` 的重载，分析可以恢复单个参数的包装关系。仅作为键、无关参数或类型标识出现的类型不会因此被实例化。

标注决定需要保留哪些成员。`DynamicDependency` 可以从可达成员指向另一组成员，[ReflectionFlows](../evaluation/ReflectionFlows/Program.cs) 包含一个独立示例。开放泛型还需要知道具体的类型实参。[CallSiteFactory](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/Microsoft.Extensions.DependencyInjection/src/ServiceLookup/CallSiteFactory.cs#L464-L510) 在运行时用服务类型的实参调用 `MakeGenericType`。WindAOT 在导出时结合已知请求和注册，生成相应封闭实现及其公开构造函数，继续追踪构造参数所需的服务。开放注册的值类型实参受框架 AOT 检查限制，显式封闭注册单独处理。

对于 [ActivatorUtilities](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/Microsoft.Extensions.DependencyInjection.Abstractions/src/ActivatorUtilities.cs) 的工厂，分析从服务请求中的 `ParameterType` 追溯到构造函数，支持直接调用、`out ConstructorInfo`、只读缓存和部分闭包。仅枚举参数或读取参数名称不会产生服务请求。参数索引未知时，分析会保留所有可能被读取的位置。

[UseMiddleware](https://github.com/dotnet/aspnetcore/blob/v11.0.1/src/Http/Http.Abstractions/src/Extensions/UseMiddlewareExtensions.cs) 使用的反射绑定器把参数数组传入闭包。分析根据实际的方法筛选条件和循环起始位置追踪服务请求，跳过由调用方提供的首个参数。接口工厂则沿已注册实现的实际分派目标检查 `Type` 参数是否继续传给服务查询。两条路径都不依赖中间件方法的固定名称。

候选集合可能合并多个容器、服务键或注册顺序。编译时无法证明最后一次注册时，会检查每个可达候选实现。实际选择、键匹配和生命周期由原版框架 IL 处理。未知字段写入、复杂循环和任意运行时类型映射仍可能使分析失去参数来源。

当 `ParameterInfo` 经过字段或辅助方法传递时，分析会把可确定类型的特性查询与可见参数关联，分开处理返回值和普通参数。无法确定方法来源时，分析可能覆盖多个已经列出的反射成员。查询本身不会激活所有方法体。

`ParameterInfo` 的实例方法只检查当前声明。`Attribute` 静态查询和对应的扩展方法需要继承时，按 [NativeAOT 参数规则](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Reflection/Extensions/NonPortable/CustomAttributeInheritanceRules.cs#L191-L215) 沿重写链逐层匹配同一位置的参数或返回值。新虚槽不继续向上查找。对基类参数执行 [IsDefined](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Attribute.NativeAot.cs#L95-L100) 时，WindAOT 与 NativeAOT 都查询元数据。[CoreCLR](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/System.Private.CoreLib/src/System/Attribute.CoreCLR.cs#L295-L321) 在这里可能执行特性构造函数。`check_linux.py --cases ParameterOverrides` 还会比较构造次数和构造函数抛出异常时的行为。

Windows 用 `CheckRuntime.ps1 -Cases ConstructorFlow,ServiceActivation,ServiceRequests,ParameterLookup,MiddlewareDispatch`，Linux x64 用 `check_linux.py --cases ConstructorFlow ServiceActivation ServiceRequests ParameterLookup MiddlewareDispatch`。其中 `ServiceActivation`、`ServiceRequests` 使用依赖注入包 11.0.1，`MiddlewareDispatch` 需要 ASP.NET Core 11.0。用例覆盖标注、作用域、带键服务、工厂、泛型请求和继承的中间件。Linux 额外检查请求对应的构造函数集合和参数特性的保留范围。两个接收动态类型的枚举调用仍会产生官方 NativeAOT 的 IL3050 警告。

如果服务类型来自反射参数，`ServiceProjection` 检查带有 `DynamicallyAccessedMembers(PublicMethods)` 的类型参数、按名称查找和按位置读取参数。对 `GetMethods` 结果逐个比较 `MemberInfo.Name` 时，分析可以在 `String.Equals` 使用常量和 `Ordinal` 的相等分支缩小候选范围。其余分支继续保留可能的来源，合流时再取并集。指定签名的查找与仅有名称的歧义查找分别处理。

Windows 可用 `CheckRuntime.ps1 -Cases ServiceProjection,ServiceConstructors,ServiceSlices,ServiceReceivers`，Linux x64 可用 `check_linux.py --cases ServiceProjection ServiceConstructors ServiceSlices ServiceReceivers`。这些用例需要 ASP.NET Core 11.0 共享框架。

| 用例 | 检查内容 |
| --- | --- |
| [ServiceConstructors](../evaluation/ServiceConstructors/Program.cs) | 工厂、缓存、重载和非公开构造函数。Linux 还验证七个实现共用一个构造函数体，三个对照实现只保留元数据。 |
| [ServiceSlices](../evaluation/ServiceSlices/Program.cs) | 带键服务、不同名称的继承方法、调用方提供的参数，以及分支合并后的两个参数位置。 |
| [ServiceReceivers](../evaluation/ServiceReceivers/Program.cs) | 用同一程序交换注册顺序，检查最后注册的实现被选中。另有手工创建的对象和未注册实现作为对照。 |

### 泛型特性

用开放泛型定义查询特性时，编译器保留匹配的封闭特性及实际调用的构造函数。匹配沿特性基类检查，不改变一般的 `Type.IsAssignableFrom`。`OpenAttributes` 检查 `IsDefined` 不执行构造、继承与歧义，以及通过 COM 描述特性调用静态接口实现。Windows x64 上 .NET 11.0.1 的 CoreCLR 返回 `Attribute[]`，NativeAOT 返回 `object[]`。两者返回相同的特性内容。`--typed` 另行验证 WindAOT 的数组类型与 CoreCLR 相同。

### 属性描述与校验

`TypeDescriptor.GetConverter(Type)` 优先按已知目标选择 `[TypeConverter(typeof(...))]`。应用把 `Type` 经虚属性或缓存传递后，如果分析不能确定查询目标，编译器还会检查可达应用 IL 中由 `ldtoken` 取得的封闭应用类型，包括泛型实例中的 `typeof(T)`。这种回退可能保留实际没有查询的转换器。单纯出现数组令牌不会给元素类型添加转换器依赖。`DynamicConverters` 比较已知类型和虚属性查询，并检查数组元素的转换器未被实例化。

`TypeDescriptor` 会先缓存属性，再读取特性，单次反射调用未必能说明属性的来源。WindAOT 在确认框架既枚举属性又读取特性实例后，检查已实例化且带有 `DynamicallyAccessedMembers(PublicProperties)` 标注的应用类型，保留公开、可读、无索引的实例属性及继承属性所需的特性构造函数和命名参数。多个模型都满足这些条件时，可能保留实际未进入缓存的模型特性。

`PropertyAttributes` 验证必填校验、命名参数、继承属性和只读取特性元数据的情况，并检查未选中的构造函数没有生成方法体。用 .NET 11.0.1 NativeAOT 运行该测试时，需在裁剪描述文件中显式保留 `Item.Name` 和 `Validated.Inherited`。

### GC 句柄与线程数据槽

`HandleSlots` 验证 `GCHandle` 的值比较、`DependentHandle` 的属性、失效检查、命名和匿名线程数据槽，以及不变文化的可选日历。这些操作使用 CoreLib 的方法体，句柄分配和弱引用访问由运行库负责。

运行库仍使用弱目标和受 GC 跟踪的关联对象。如果关联对象反向引用了目标，可能延长二者的生命周期。这项回归覆盖显式清空和释放，没有验证循环引用下的回收。

原生异步操作可以通过 `UnmanagedCallersOnly` 回调完成任务。当提交方法导出状态对象的 `GCHandle`，把回调地址传给 P/Invoke，并返回从同一对象取得的任务时，调度器会等待外部完成信号。回调接管、释放句柄和任务完成都能结束这次登记。[ThreadCallbacks](../evaluation/ThreadCallbacks/NativePromises.cs) 用 `--promises` 检查成功、失败和取消，用 `--empty` 检查没有唤醒源的等待。通过全局变量预先登记回调、以任意整数传递地址或在其他方法中取得任务的情形仍需单独验证。

### 日历和日期格式

`CultureInfo.Calendar`、`CultureInfo.DateTimeFormat`、`Clone` 和 `ReadOnly` 执行 CoreLib 原有方法体。`DateTimeFormatInfo` 使用托管字段，运行库在每个文化对象上保留日历和日期格式引用。默认关联的日历与单独替换过的日历在复制时遵循各自的引用关系。

`CultureCalendars` 检查这些方法保留的 IL、格式提供程序返回的对象、可写格式与只读副本、闰日和跨年周数。

Windows 目标通过 CoreLib 的 NLS 路径读取区域的默认日历、可选日历、日期模式、月份名称和用户覆盖设置。解析两位年份时，会查询所选日历的年份上限。启用不变模式、缺少可选日历接口或无法取得文化记录时，日期格式使用不变文化的数据。日历接口的可用性检查不保证程序能在缺少其他系统导入的旧版 Windows 上启动。

Linux 目标使用带有 Unix 日历导入的 CoreLib 时，首次读取命名区域日期数据前会检查目标全球化库和 ICU。两者可用时，CoreLib 根据区域的日历列表选择默认日历，读取日期和时间模式、月份名称、星期名称和周规则。缺少任一依赖时使用不变文化的日期数据。启用 `InvariantGlobalization` 后不会因该路径链接全球化库。其他目标和未指定目标系统的导出保留原有路径。ILDiet 和 C++ 后端使用同一目标系统设置。

`LinuxCalendars` 验证公历、乌姆古拉历、泰国佛历和波斯历，覆盖 `Calendar` 与 `DateTimeFormat.Calendar` 的对象身份、可选日历列表、只读状态以及日期的格式化和解析。

`UnixDateData` 在多个线程上同步首次读取不同区域，比较装箱日期、格式化、解析和修改克隆后的结果。建议在系统 ICU 版本一致的环境中对照 CoreCLR 和 NativeAOT。

`WindowsDateData` 和 `WindowsCalendars` 将对照程序的 `System.Globalization.UseNls` 设为 `true`，验证相同数据源下的日期、解析和格式提供程序。后者还比较用户覆盖设置、日历对象的只读状态、可选日历列表和日期往返结果。系统默认 ICU 与 NLS 的模式和名称可能不同，尤其是长日期。

`DateTime.ToString`、长短日期和时间字符串、`GetDateTimeFormats` 以及向 `Span<char>` 和 `Span<byte>` 写入的 `TryFormat` 重载复用 CoreLib 格式化方法。`DateFormatProviders` 覆盖直接调用、受泛型约束的接口调用、委托、多字节文本、缓冲区不足和非法格式。

`DateOnly`、`TimeOnly` 和 `DateTimeOffset` 的 `ToString` 重载也使用 CoreLib。直接调用、装箱、`IFormattable` 和字符串插值共用同一份格式化逻辑。`CalendarFormats` 验证区域切换、自定义分隔符、负时区偏移跨日和非法格式。

装箱后的 `DateTime` 通过 `Object.ToString()` 读取调用时的 `CurrentCulture`。编译器同时看到日期装箱和文本调用后，会保留 CoreLib 的日期格式化方法。文本调用包括 `String.Concat`、`String.Join` 和 `StringBuilder` 在原生代码中调用对象的 `ToString()`。`ConcatBoxes` 单独验证只有 `String.Concat(object)` 时的依赖。`BoxedDates` 验证同一对象在更换区域前后的输出，以及接口调用、复合格式、对象转换和两种字符编码的缓冲区写入。

`Convert.ToString`、`Convert.ChangeType` 的字符串目标及 `IConvertible.ToType` 和 `DateTime.ToString` 共用 CoreLib 的日期格式器。缺少系统日历数据源时，默认日期格式回退到不变文化，显式修改的格式和自定义提供程序仍然生效。`DateConversions` 检查读取 `DateTimeFormat` 前后结果是否一致、格式替换、提供程序调用次数和异常身份。`DateChangeReach` 单独验证仅调用 `ChangeType` 时的依赖。

`ConvertDispatch` 验证 `GetTypeCode`、`ChangeType`、`DefaultToType` 以及以标量、字符串和 `object` 为输入的数值及日期转换。ILDiet 和 C++ 后端按同一份签名规则保留 CoreLib 原始 IL，由它调用 `IConvertible`，传递格式提供程序和异常。回归还检查装箱枚举的符号位、窄枚举在大端目标上的取值、64 位整数转单精度的舍入、十进制中点舍入和溢出边界，并核对导出的托管方法体。

`ConvertObject` 对照两种 `ChangeType` 重载的对象身份与无效转换。对已经装箱的可转换值，目标为 `object` 时返回原对象。直接调用内置值类型的 `IConvertible.ToType` 可能再次装箱。

`DateParsing` 校验 .NET 11 的 `DateTime.Parse`、`TryParse`、`ParseExact` 和 `TryParseExact` 共 20 个重载的托管方法体。用例覆盖字符串、字符切片、多个候选格式、泛型静态接口、自定义月份名称、UTC 往返和异常参数。`DateTimeOffset` 仍使用运行库的解析路径。

### Windows 控制台

默认导出使用 Windows 框架自带的 `System.Console`。这使 `SetOut`、`SetError`、写入重载、重定向检测和 `CancelKeyPress` 共享同一组托管状态。Windows 上的 `--compact-console` 仍使用功能较少的 UTF-8 路径。Linux 继续走可移植控制台路径。

`ConsoleRouting` 检查写入器切换、恢复和参数校验。另可运行 `python evaluation/test_console_break.py <ConsoleRouting.exe 的路径>` 验证系统信号。脚本先创建独立的隐藏控制台，再把 Ctrl+Break 发送给已确认安装回调的测试进程组。传入 `ConsoleRouting.dll` 可以检查同一用例在 .NET 上的行为。

### 任务工厂

`TaskFactory` 和 `TaskFactory<TResult>` 的构造函数、选项检查和属性读取使用 [CoreLib 的 IL](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/TaskFactory.cs)。没有指定调度器时，`Scheduler` 可以返回 `null`。`StartNew` 使用调用者明确传入的参数，省略的参数沿用工厂默认值。两处都未指定调度器时，任务按调用时的 `TaskScheduler.Current` 调度。

`FactoryDefaults` 检查自定义调度器、嵌套任务、`HideScheduler`、取消和派生类字段。该用例还会向 `UnobservedTaskException` 重复注册处理程序，逐次移除并显式发布测试事件。它没有测试终结器触发事件的时机。

### 进程 CPU 时间

Windows 和 Linux 使用框架原有的 `Process.TotalProcessorTime` 实现。[进程时间回归](../evaluation/ProcessTimes/Program.cs) 分别让当前进程和子进程执行计算，核对用户态、内核态和总 CPU 时间。其他目标仍保留原有限制，读取的总时间可能为零。

### 文件链接与目录通知

Windows 控制台程序沿用 CoreLib 的文件路径处理和当前目录查询逻辑。[`WindowsFilePaths`](../evaluation/WindowsFilePaths/Program.cs) 验证超过 260 个字符的路径、中文文件名、硬链接、委托调用和异常参数。能否将长路径设为当前目录还取决于系统设置和宿主清单中的 `longPathAware`。比较运行结果时应使用相同的清单设置。

Linux 上的 [`UnixLinks`](../evaluation/UnixLinks/Program.cs) 覆盖硬链接、相对符号链接、多级解析、目录链接、目标不存在和重复创建时的错误。符号链接原样存储目标文本，解析相对路径时以链接所在的目录为准。

[`FileWatch`](../evaluation/FileWatch/Program.cs) 使用临时目录验证 `FileSystemWatcher` 的创建、写入、重命名、删除、文件名过滤、停用和恢复。Windows 使用 `ReadDirectoryChangesW`，Linux 使用 inotify。框架负责事件解析和分发。一次写入可能产生多条通知，测试按路径和事件类型匹配。

[`ConfigReload`](../evaluation/ConfigReload/Program.cs) 通过 `Microsoft.Extensions.Configuration.Json` 监听两次文件替换，检查嵌套键、数组、中文值和内存配置的覆盖顺序。用例显式关闭轮询。在 Linux x64 对照命令中指定 `--cases ConfigReload`，脚本会从官方 ILC 的响应文件提取应用依赖，在临时目录运行隔离的 CoreCLR 副本，并核对三种宿主使用的应用和依赖程序集。需要安装 .NET 11 SDK 并能还原对应的 ASP.NET Core 运行时包。

### ZIP 与 Brotli

[`ArchiveFiles`](../evaluation/ArchiveFiles/Program.cs) 检查 ZIP 创建、更新、覆盖解压、中文路径和空目录，并读取一份预先编码的 Brotli 数据和一份运行时生成的数据。DnZlib 按小端顺序处理 DEFLATE 位流和 CRC-32 分块，普通内存读写仍遵循目标字节序。

在 Linux 的 `check_linux.py` 或 `check_linux_targets.py` 命令中追加 `--cases ArchiveFiles`，可用 Python 的 `zipfile` 独立验证生成的 ZIP、条目校验值和解压内容。Windows 的 `CheckRuntime.ps1` 使用 `-Cases ArchiveFiles`。单独运行测试程序时可以传入一个尚不存在的输出文件名以保留压缩包。

### 流的异步读写

`Stream` 基类沿用 CoreLib 的任务排队、回调、异常与取消逻辑。调用 `ReadAsync` 或 `WriteAsync` 时，编译器按 [NativeAOT 的做法](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/IL/Stubs/StreamIntrinsics.cs) 检查对应的 `Begin` 和 `End` 两个虚方法。派生类只重写其中一个，或从中间基类继承重写，也会走相应的异步编程模型（APM）路径。

[`StreamApm`](../evaluation/StreamApm/Program.cs) 验证回调中的再次读写、执行上下文流动与抑制、读写顺序、内存切片、取消和异常传播。具体流类型可以自行重写异步方法，底层 I/O 是否异步取决于该类型和目标平台。

Windows 文件流会保留 `useAsync` 和 `FileOptions.Asynchronous`。使用重叠句柄复制文件时，CoreLib 负责读写、文件位置和取消，运行库在等待 I/O 完成端口通知期间跟踪未完成的操作。更新编译器时需同时更新预编译运行库。

[`WindowsOverlappedFiles`](../evaluation/WindowsOverlappedFiles/Program.cs) 覆盖托管和原生方式打开的句柄、尾部短读、文件末尾、复制前和复制中的取消，以及重复异步释放。[`AsyncFiles`](../evaluation/AsyncFiles/Program.cs) 在 Windows 和 Linux 上分别对照同平台的 `IsAsync`、缓冲读写、随机访问和数据内容。Linux 的普通文件即使请求了异步选项，实际句柄的 `IsAsync` 也可能返回 `false`。

在同步句柄上调用 `ReadAsync` 和 `WriteAsync` 时，Windows CoreLib 可以在工作线程上执行同步 I/O。令牌取消后，原有的取消回调会尝试调用 `CancelSynchronousIo`。[`SyncFileCancellation`](../evaluation/SyncFileCancellation/Program.cs) 用匿名管道阻塞读写，确认工作线程有未完成的 I/O 后再取消，检查任务状态和原取消令牌。实际能否取消取决于设备驱动和操作是否已经完成。

### 自定义等待器

.NET 11 的运行时异步方法通过 `INotifyCompletion.OnCompleted` 或 `ICriticalNotifyCompletion.UnsafeOnCompleted` 注册延续。编译器按接口槽解析目标，保留派生类重写和显式接口实现。值类型使用默认接口方法时需要装箱。[`RuntimeAsyncAwaiters`](../evaluation/RuntimeAsyncAwaiters/Program.cs) 覆盖同步完成、挂起、内联恢复、异常和执行上下文恢复。

读取 `Task<T>` 和 `ValueTask<T>` 的结果时，原生任务槽本身不带 `T` 的 C++ 类型信息。编译器会为读取结果时实际用到的类型补齐声明或值类型布局。[`TaskResults`](../evaluation/RuntimeAsyncAwaiters/TaskResults.cs) 验证提供方无法返回结果时，三种读取路径仍能编译并传递异常。

### 同步上下文与任务延续

`TaskScheduler.FromCurrentSynchronizationContext()` 通过 CoreLib 创建绑定当前同步上下文的调度器。没有可用上下文时抛出 `InvalidOperationException`。跨线程提交的任务调用目标上下文的 `Post`，同一上下文内可按调度器规则直接执行。`SchedulerContexts` 验证实际执行线程、调度器身份和对应的 CoreLib 方法体。

使用默认调度器的 `ContinueWith` 可以在完成前序任务的线程上执行请求了 `ExecuteSynchronously` 的延续。已注册的延续遵守前序任务的 `RunContinuationsAsynchronously` 选项。运行库限制同步嵌套深度，普通线程上超出限制的工作交给队列处理。`TaskContracts` 验证注册线程不主动取任务时的交付、嵌套等待和深层延续。

### 字符串排序与相等性

`String.Compare` 和 `String.CompareTo` 复用 CoreLib 的重载选择、参数检查与区域设置逻辑。`StringComparer.CurrentCulture` 和 `System.Collections.Comparer` 在创建时保留对应的 `CompareInfo`。默认泛型字符串比较与数组排序使用当前线程的区域。`Ordinal` 和 `OrdinalIgnoreCase` 继续走原有路径。普通字符串的相等性和默认字典键仍按序号判定。

`CompareInfo` 的底层比较和哈希使用同一套区域排序规则。运行库按需加载 Windows 或 Linux 的系统 ICU。忽略大小写时保留假名和宽度差异的规则改编自 [.NET 11 的排序实现](https://github.com/dotnet/runtime/blob/v11.0.1/src/native/libs/System.Globalization.Native/pal_collation.c)，适用 [.NET Foundation 的 MIT 许可证](../src/WindAOT/notices/DOTNET-FOUNDATION-LICENSE.txt)。Windows 缺少 ICU 时可以使用 NLS。没有可用的区域排序实现时沿用序号比较。较早的 Windows 版本缺少按区域名查询的接口时，只处理不变区域与能核对的用户默认区域。

当前区域排序支持 `CompareOptions.None` 和 `IgnoreCase`。其他语言学选项以及部分查找、替换操作仍按序号和忽略大小写位处理。`CultureOrdering` 检查区域切换、固定的比较器、组合字符、字符串中的空字符、数组排序和字典相等性。仅在具有对应语言数据的系统上比较区域结果。

### 插值字符串和字段引用

`DefaultInterpolatedStringHandler` 使用 CoreLib 的字段布局和方法体。`string.Create` 的两个处理器重载也使用原始 IL。传入的栈缓冲区、扩容时租借的数组和当前写入位置由同一份处理器状态管理。`UnsafeAccessor` 对结构体实例字段要求按引用传入接收者，并校验字段类型。`Accessors` 覆盖字段别名、缓冲区扩容、数组归还、自定义格式化和普通插值混用。

`UnsafeAccessorType` 可在构造函数返回值、方法返回值、接收者和其他 `object` 参数上分别指定引用类型。ILDiet 和生成器按替换后的签名选择成员，调用时按参数顺序检查转换，实例方法保留虚分派。回归见 [NamedAccessors.cs](../evaluation/Accessors/NamedAccessors.cs)。按名称替换值类型、按引用传递的参数和按引用返回值仍不支持。

ILDiet 和转译器共用 [`UnsafeAccessor` 方法签名匹配规则](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.unsafeaccessorattribute?view=net-11.0#remarks)。对受支持的方法，先按返回值和参数类型匹配，出现多个候选时再精确比较 `modreq` 与 `modopt`。这使源生成的访问器能定位带 `IsExternalInit` 修饰符的 [`init` 属性](../evaluation/Accessors/InitAccessors.cs)。无法唯一确定可执行目标时，当前工具在编译期报告不支持，尚未模拟运行时的 `AmbiguousMatchException`。

热更新布局策略版本已升至 21。请同时重新生成宿主和更新包，以保持处理器布局一致。

带格式字符串的 8、16、32 和 64 位整数转换使用 CoreLib 的 `System.Number` 方法。`TryFormat` 分别实例化 UTF-16 和 UTF-8 入口。窄整数按原始宽度读取，有符号数在二进制和十六进制输出时使用对应的位掩码。`IntegerFormats` 验证直接调用、泛型约束、装箱、进制、区域设置和精度边界。`NumericFactories` 还检查 `BigInteger` 与 `Int32` 使用各自程序集内的异常辅助方法。无格式的默认整数输出仍走原有快速路径。

`Single` 和 `Double` 的显式格式字符串交给 CoreLib 的 `Number.FormatFloat`。直接或受约束的 `TryFormat` 调用使用 `Number.TryFormatFloat` 将结果写入 UTF-16 或 UTF-8 缓冲区。先读接收者，再调用格式提供器，避免用户回调改变原值。装箱和复合格式的桥接路径仍可能创建临时字符串。

`FloatingFormats` 检查标准与自定义格式、无效格式、负零、极值、非正规数、NaN 和无穷大。传入 `--sweep` 可扩展位型样本。`FloatingSpanFormats` 另测多字节符号、切片边界、短缓冲区和回调重入。传入 `--alloc` 可查看预热后当前线程的分配计数，结果仅适用于该循环。

### 执行上下文

[`ThreadIds`](../evaluation/ThreadIds/Program.cs) 检查直接读取、反射调用和委托调用得到的托管线程 ID。只要 `Environment.CurrentManagedThreadId` 有 IL，编译器就保留该实现。对 .NET 10 CoreCLR 中没有方法体的 `InternalCall` 入口，运行库使用与 `Thread.CurrentThread.ManagedThreadId` 相同的 ID。

`ExecutionContext.Capture`、`Run`、`Restore`、流动抑制和 `AsyncLocal<T>` 的映射与通知使用 CoreLib 的 IL。运行时在创建委托任务、注册延续、启动线程和提交工作项时记录相应的上下文。`ConfigureAwait(false)` 可以改变恢复任务的位置，`AsyncLocal<T>` 的值仍然随异步方法恢复。线程池和取消注册的 `Unsafe` 入口不主动捕获调用方的执行上下文。

`ExecutionFlow` 检查上下文嵌套、异常恢复、挂起和恢复时的隔离、线程启动、回调、取消和变更通知。`CheckRuntime.ps1` 也会验证这些操作的托管方法体确实已生成。

同步等待期间，等待线程有时会从本地队列取出其他任务的续体。按照 [CoreLib 的内联条件](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/TaskContinuation.cs#L551-L575)，当等待线程带有自定义同步上下文或非默认调度器时，可移交的无绑定续体交给线程池。这样后续的 `await` 就不会误捕获被阻塞的界面线程。[`AwaitInlining`](../evaluation/AwaitInlining/Program.cs) 还检查已完成任务的同步路径和 `AsyncLocal` 的值。

当前文化与界面语言分别使用 CoreLib 的 `AsyncLocal` 设置和通知。线程未启动时指定的值会在启动后覆盖继承值。禁止流动执行上下文时，新工作项使用线程默认值。`CultureFlow` 会核对这些边界。语言数据和日历仍受当前运行库支持范围限制。

`PoolCounters` 检查可移植线程池的工作线程数、待处理队列和已完成工作项。数值取自 WindAOT 自己的调度器。`Timer.ActiveCount` 统计已经启动的计时器，包括到期前的 `Task.Delay` 和取消计时器。重复设定到期时间只算一个计时器。

### 取消、等待和并行枚举

在独立多线程程序中，默认时钟的 `Task.Delay` 和 `Task.WaitAsync` 超时由独立计时服务跟踪。发起线程可以继续处理界面事件或退出，无需主动进入任务等待。到期、取消和等待方共同使用同一个计时器状态，只有一方可以完成它。需要逐帧推进的宿主仍在自己的线程上处理计时器。[`DelayDispatch`](../evaluation/DelayDispatch/Program.cs) 在只处理同步上下文回调的事件循环中检查超时和取消。此机制参考了 [CoreLib 的延时任务](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Task.cs#L5495-L5535)和[可移植计时队列](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/TimerQueue.Portable.cs#L71-L117)。

`Task.Delay(TimeSpan, TimeProvider, CancellationToken)` 使用 CoreLib 的参数校验。自定义时钟通过 `ITimer` 安排到期回调。回调和取消可以在注册返回前发生，[ProviderDelay](../evaluation/TaskContracts/ProviderDelay.cs) 检查这些竞争与计时器释放。`Task.WaitAll` 和 `Task.WaitAny` 在等待超时或取消时撤销本次等待的登记，输入任务可以继续运行。

`RegistrationInterfaces` 检查 `CancellationTokenRegistration` 的装箱和接口派发。装箱后调用 `IDisposable.Dispose()` 与直接调用使用同一个注册句柄。值相等性和哈希遵循句柄身份，类型查询可以在没有调用接口方法的情况下识别接口。

`CancellationTokenRegistration.DisposeAsync` 和装箱后的 `IAsyncDisposable.DisposeAsync` 可以撤销尚未启动的回调。若另一线程正在执行该回调，释放操作返回未完成的 `ValueTask`。回调退出时统一完成等待任务，等待期间不占用线程池线程。`CancellationDisposeAsync` 覆盖回调重入、多个释放者、跨线程 `Send`、异常及回调退出与登记等待的竞争。

`CancellationToken.WaitHandle` 按需创建手动重置事件。首次请求取消时，`CancelAsync` 先更新令牌并发出信号，再把待执行的回调交给线程池。没有回调或已经请求过取消时返回缓存的已完成任务。尚未领取的回调仍然可以注销。对执行中的回调，其他线程上的 `Dispose` 会等待回调结束。回调中的异常由返回的任务报告。可用 `CancellationEvents`、`CancellationSend` 和 `CancellationSendRace` 核对时序、异常和同步上下文。

[`CancellationTokenSource.TryReset()`](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/CancellationTokenSource.cs) 供独占该对象且上一轮操作已结束的调用方复用。成功后旧令牌仍指向同一取消源，之前注册的回调不再接收后续取消通知。已经请求取消时返回 `false`，已释放时抛出 `ObjectDisposedException`。[`CancellationEvents`](../evaluation/CancellationEvents/Reset.cs) 覆盖系统计时器、关联令牌以及通过基类或 `IDisposable` 调用派生类的 `Dispose(bool)`。

`CancellationTokenSource(TimeSpan, TimeProvider)` 沿用 CoreLib 构造函数的参数校验。自定义时钟由提供方创建 `ITimer`，后续的 `CancelAfter` 和清理会调用该计时器的 `Change` 与 `Dispose`。调用提供方代码前释放取消源内部的锁，使回调可以重入。取消源的原生布局增加了一个指针，升级时请重新导出 C++ 并重建配套运行库。

零延迟构造会在返回时立即处于已取消状态。系统时钟的 `CancelAfter(0)` 把通知交给计时线程，回调可能在调用返回前开始。当前实现沿用 WindAOT 的后台计时线程，回调的线程池身份与 CoreCLR 可能不同。测试覆盖[自定义时钟与重入](../evaluation/CancellationEvents/CustomClocks.cs)、[亚毫秒截断、零延迟与重置竞争](../evaluation/CancellationEvents/ZeroDelay.cs)。

`SemaphoreSlim`、`ManualResetEventSlim` 和 `CountdownEvent` 使用目标框架提供的托管类型和方法。异步等待者、信号量许可、超时与取消的顺序由原始 IL 决定。底层的 `Lock` 与 `Monitor` 即使作用在同一个对象上，也分别维护所有权和等待队列。等待后会重新取得锁并恢复递归深度。运行时的争用计数记录首次获取失败后进入等待路径的次数。

`Parallel.ForEachAsync` 从 `System.Threading.Tasks.Parallel` 加载，包括同步源和异步源对应的枚举循环。自定义调度器的 `MaximumConcurrencyLevel` 通过虚调用取得。转换时需要对应的框架程序集。请保留自动引用，或显式传入依赖。

用 `ManagedWaits` 和 `ParallelBatch` 检查超时、取消与释放竞争、等待句柄、并行迭代异常、调度上限和一次性 `ValueTask` 的重复读取。`CheckRuntime.ps1` 还会核对闭包报告中保留的托管方法体。

## 开发时的回归

[基础类库与运行库的分工](BCL.md) 说明应用目录、异步调度等操作如何在原始 IL 与平台实现之间划分，以及怎样检查默认返回边界。

在 x64 开发者 PowerShell 中运行。以下命令构建可反复使用的原生运行库，再构建小型测试。发布前还应在独立目录构建一次完全自带运行库的导出工程。

```powershell
cmake -S runtime -B artifacts/runtime -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_CXX_STANDARD=11 -DDN2CPP_AOT_ONLY=ON
cmake --build artifacts/runtime --parallel 2
$rt = (Resolve-Path artifacts/runtime/dn2cpp-targets.cmake).Path
$cli = (Resolve-Path artifacts/tool/windaot.dll).Path
./evaluation/VerifyPackage.ps1 -Tool $cli
./evaluation/CheckWind.ps1 -Tool $cli -Out artifacts/tool-check -BuildNative -RuntimeExport $rt
./evaluation/CheckRuntime.ps1 -Tool $cli -Out artifacts/contracts -RuntimeExport $rt
./evaluation/CheckRuntime.ps1 -Tool $cli -Out artifacts/packed -RuntimeExport $rt -ManagedFrom artifacts/contracts -CompactTypeof -Cases GenericOwners,ReflectionBaseMethods
```

`-ManagedFrom` 使用上一次运行的托管 DLL 和启动配置。脚本核对入口散列，并对提供了 `managedFiles` 的结果逐个核对依赖和配置。这样即使两次原生构建之间出现了 Git 提交，托管程序集内的版本信息仍保持不变。需要更新样例源代码时请重新生成基线。

务必让工具、运行库源码、原生库和头文件来自同一版本、同一架构及同一套编译选项。
运行库布局或公开头文件修改后，使用新构建目录重新生成运行库和所有调用方，避免复用旧的预编译头与对象文件。
动态资源、外部语言包、依赖操作系统的调用和图形后端应在实际应用中额外验证。

在使用本地化 MSVC 的 Windows 上，开发者终端和无控制台进程可能使用不同的输出编码。导出的 CMake 工程会探测 `/showIncludes` 前缀。若旧工程在配置成功后仍缺少 `CMakeFiles/rules.ninja`，请用更新后的工具重新导出。下面的检查从可信导出工程中读取探测函数，分别用前台和隐藏进程编译一个小对象，确认 Ninja 能发现头文件修改。

```powershell
./evaluation/Test-MsvcShowIncludes.ps1 -ProjectDirectory artifacts/cpp
```

### 定位生成体积和编译耗时

在仓库根目录用 Python 3 读取上方快速试用生成的工程。脚本只读文件，两个可选参数可分别省略。

```powershell
python evaluation/measure-generated.py artifacts/cpp --build artifacts/cpp/build-x64 --report artifacts/example-check
```

`sources` 按公共头、主文件、方法体、元数据和数据文件统计字节数。`compile` 从 Ninja 日志取每个目标文件最近一次成功编译的耗时。并行任务会重叠，`sumTaskMs` 不能当作实际等待时间。预编译头单独统计。

调用 `Assembly.GetExportedTypes()` 会枚举镜像中可见的公开类型定义。嵌套类型的外层必须全部公开，封闭泛型实例不作为重复的定义列出。裁剪后的结果可能比未裁剪的完整程序集少。

当应用调用 `Assembly.GetReferencedAssemblies()` 时，生成器从裁剪前的程序集读取 `AssemblyRef` 记录，按原顺序保留显示名称。每次调用都会用托管的 `AssemblyName` 构造函数创建独立对象。因此可以查询原引用的版本，即使实际装入了另一个版本。这个接口选择与 CoreCLR 对齐。在 Windows x64 的 .NET 11.0.1 NativeAOT 对照中，同一份 `AssemblySurface` 输入在此处抛出了 `PlatformNotSupportedException`。测试也会单独检查公开类型集合。

当外部库按旧接口编译，发布时加载的接口只剩同名、同参数个数但签名不同的重载时，按参数个数绑定会导致调用约定错误。WindAOT 会检查两个应用程序集中的原始签名。已确认缺失的非泛型接口实例方法会使引用它的调用者在入口抛出 `MissingMethodException`。这个行为参考 [ILC 的导入错误处理](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/ILScanner.cs#L126-L134)。其他重载仍可执行。程序集缺失、泛型接口和未证实的解析失败不使用这条规则。

[ILC 解析方法引用](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/Common/TypeSystem/Ecma/EcmaModule.cs#L529-L600)时沿 `BaseType` 查找。接口的 `InterfaceImpl` 关系不参与这次查找。例如，旧客户端引用 `ITransfer.Move(int)`，新版把该声明移到了父接口 `IChannel`。即使新对象实现了同签名方法，旧引用仍然失效。原本就引用 `IChannel` 上未变声明的调用继续有效。

用 `--closure` 导出时，若有此类入口，`missing-methods.tsv` 给出 `methods.tsv` 中的调用者编号、IL 偏移和原始目标签名。`InterfaceVersions` 用例覆盖上述两种引用、委托绑定、方法内部的异常处理和仍兼容的重载。

当应用实际选中的依赖版本更高时，WindAOT 还会核对程序集名称、区域和公钥标记，并回查裁剪前的实现。对能确认已删除的顶层类型，受影响的方法在进入时抛出 `TypeLoadException`。对能确认已删除或被不同签名替代的普通方法，则抛出 `MissingMethodException`。其他调用者仍能运行，失败方法的副作用和内部异常处理均不会执行。类型缺失详见 `missing-types.tsv`，其中局部变量签名的偏移为 -1。

`MethodVersions` 用旧版程序集构建客户端，运行时只提供新版。对普通方法的判定限于直接声明、非泛型的类型和方法，排除可能来自基类的成员。方法的参数签名若引用已删除的类型，WindAOT 跟随 NativeAOT 抛出 `TypeLoadException`，此时 CoreCLR 可能抛出 `MissingMethodException`。完整异常消息可能因运行时而异。

若旧客户端引用实例字段而新程序集提供同名、不同类型的静态字段，WindAOT 会在进入该调用者时抛出 `MissingFieldException`，并在 `--closure` 的 `missing-fields.tsv` 中列出 IL 偏移和两份签名。Windows x64 .NET 11.0.1 的 `InterfaceVersions` 测试中，`int` 字段被替换为静态 `uint`。相同三个输入程序集在 CoreCLR 和 WindAOT 上触发上述异常，NativeAOT 则允许第一次读取。这一例按 CoreCLR 的字段类型检查处理。

同一用例还检查旧客户端通过 `ldfld`、`stfld`、`ldflda` 访问新版程序集中的静态字段。编译器按解析出的字段声明选择存储，消耗实例操作数并允许它为空，保留类型初始化和各封闭泛型类型的独立静态值。

`GeneratedIdentifiers` 用同长度的中文名称和下划线检查 C++ 字段名、类型名和泛型定义冲突，还验证类型名与静态字段名之间的分隔符没有歧义。生成器按声明顺序区分同名符号，并为过长的嵌套泛型标识符保留可读前缀和稳定摘要。反射继续使用原始托管名称。

使用 `--closure` 导出时，`sharing.tsv` 给出共享决策。沿 `dependency` 找到阻止共享的候选，再用同一张表中的 `id` 查询 `sharing-sites.tsv`。`ilOffset` 是方法体内的十进制 IL 字节偏移，`site` 提供相关操作或类型。这个编号与 `methods.tsv` 的方法编号相互独立。整组布局检查、字典填充等未定位到某条指令的决策可能没有对应位置。`measure-generated.py` 会在 `largestBlockers` 中附上已有的定位信息，也能读取旧版报告。

生成方法体时，编译器会直接读取紧接着被消费的部分整数和引用，省去一次临时赋值。跨分支、取过地址的存储、需要窄整数转换或浮点舍入的值仍按原方式求值。声明中的 `DN2CPP_MAYBE_UNUSED` 用来抑制未使用变量警告，省去已知有读取的声明上的标记不会改变机器码语义。`StackCopies` 同时核对生成形式、求值顺序、参数改写和丢弃返回值时的副作用。

`inspection` 只接受入口和输入程序集摘要一致的分析报告，按程序集和方法令牌列出展开次数较多的方法。检查 `differentSettings` 中的工具版本、目标和裁剪差异，并确认 `passed`。方法体数分为含 IL 和不含 IL 两类，后者包括编译器合成的方法。可达方法、分析阶段记录的方法体、共享后实际输出的函数数量含义不同。只有 Ninja 日志覆盖了清单中的全部 C++ 单元，`allUnitsInLog` 才为真。该字段不验证链接和执行结果。

### 泛型共享和反射表

依赖图接入范围、可达性计数和验证方法见[编译器依赖分析](DEPENDENCIES.md)。

`NullablePromises` 用例分别创建以两个枚举、`int`、`long` 和 `double` 为底层类型的可空任务结果。共享试编译中产生的占位类型只提供布局。运行时的 `TaskCompletionSource<T?>` 和 `Task<T?>` 使用各自真实的封闭类型及泛型实参。

对于裁剪后仍需反射的封闭类型和方法，WindAOT 分别保留身份和签名。对密封引用类型上的泛型虚方法，转换器先确定实际覆盖方法，再检查接收者布局和调用签名。无须访问接收者的工厂方法可以复用相同的实现。方法地址、静态字段和类型相关的构造行为仍需分别检查。

当函数需要读取 `typeof(T)` 或访问封闭类型的静态字段时，原始签名的入口可以把对应字典传给共享函数。委托与反射仍使用实际封闭方法。共享分析无法证明签名、布局或字典有效时，转换器保留独立方法体。

字典中的类型句柄可以用于部分 `System.Type` 参数、直接返回值、构造函数中的字段赋值和类型比较。共享方法比较 `typeof(T) == typeof(U)` 时会分别读取两个类型句柄。查询 `Name`、`FullName`、`Namespace` 和 `IsGenericTypeDefinition` 等属性时也会使用实际的类型对象。可写 `Span<T>` 仍会比较数组对象的实际类型和 `typeof(T[])`。例如把 `string[]` 作为 `object[]` 传入时，创建可写的 `Span<object>` 必须抛出 `ArrayTypeMismatchException`。

对紧邻委托构造的非虚实例方法取址，编译器逐个检查封闭实例原本选择的目标和签名。共享代码可以从字典读取一对值，分别是调用地址和封闭方法身份。这样两个指向同一实现的委托仍可以通过 `Delegate.Method` 区分。缺少实际绑定、需要适配器或使用虚分派时，保留原有路径。

`Array.Empty<T>()` 和泛型数组分配按实际元素类型查找数组句柄。`T` 本身为数组时，`T[]` 仍多一层。对于存放在 GC 可见线程块中的固定引用字段，字典保存 C++ 数据成员指针的描述符。实际访问会重新取得当前线程的存储。原生线程局部变量和存储形式依赖泛型实参的字段保留独立实现。

填充引用类型的分配槽时，编译器会核对该封闭类型是否已有构造依据。同一个类上其他方法需要字典，只能证明该类的字典可能被访问。仅因 `typeof` 保留的类型仍可获得类型句柄，无须因此保留它的虚方法实现。

同一组的封闭实例可能使用不同的方法。对于引用类型分配和已验证的实例委托绑定，编译器会检查每个槽的所有读取者。若某个封闭实例没有任何路径能读到这个槽，表中可以保留空位，其余实例仍能共享方法。接收者来自不同对象、控制流合并后身份不明确或有其他字典转发到该实例时，保留原有回退。发射阶段会再次检查读取者和转发关系。

重复的泛型方法表可以共用参数和目标索引序列。每条记录仍有独立地址。静态压缩记录利用定义列已知的表号缩短元数据令牌，解码时恢复完整的 32 位令牌。原生行和运行时创建的记录仍使用完整令牌。运行库与生成代码通过 `dn2cpp_metadata_row_layout_v18` 标记核对布局版本。若链接器提示缺少该符号，请重新导出工程，并用同一版工具附带的运行库重建所有目标文件。

拆分导出时，转换器将部分封闭泛型类型按编译单元组成只读数组，每张表最多 512 行。除嵌套泛型外，符号较长的普通泛型实例也可以入表。生成的 C++ 直接取数组元素地址。每个封闭类型仍有自己的类型记录和 `System.Type` 对象。启用热更新、混淆或内联 C++ 时，转换器继续使用独立类型符号。带 `--closure` 的导出如果使用了分表，可以在 `type-layout.tsv` 中查到原符号、表名和行号。

委托方法也可以按原符号排序后分表，每个绑定都有独立地址。普通绑定直接保存声明类型和完整的方法令牌。只有带方法泛型参数、虚分派或非默认槽位的绑定才额外保存参数、槽位和接收者选择信息。显式标记区分这两种记录，不占用指针位。启用 `--closure` 时，`delegate-layout.tsv` 记录原符号、表名和行号，便于检查共享代码对应的实际封闭方法。

带终结器的类型单独放置，避免函数指针转换导致同一张表中的其他记录也要在启动时初始化。拆分导出时，类字典和方法字典分别存放在每块最多 1024 个槽的数组中。每个封闭实例保留独立的起始地址和完整的槽序列，包括未使用的槽。单个字典超过上限时保留独立符号。启用 `--closure` 时，`context-layout.tsv` 记录各字典占用的起始位置和长度。

共享方法调用泛型虚方法时，如果调用目标与外层实参无关，就直接调用已经可达的封闭分派函数。若声明类型固定而方法实参随实例变化，编译器会在各自的泛型上下文中重新解析 `MethodSpec`，核对声明、封闭目标和完整的 C++ 函数指针类型。核对通过后，字典保存该实例的分派地址，运行时仍按接收者选择重写。缺少可达目标、只保留了部分接收者或签名不匹配时，调用者保留独立实现。

对于可共享的泛型结构体异步状态机，启动方法把该封闭状态机的字典传给 `MoveNext`。挂起时，任务调度器保存状态对象和一个类型匹配的恢复入口。同一状态机的多个内置等待点可以使用同一字典槽，恢复时通过封闭入口重新取得正确的字典。首次挂起才复制状态，复制后执行 GC 写屏障。自定义等待器可能观察到委托身份，仍保留独立实现。`SharedAsync` 用例检查并发恢复、跨 GC 保留的引用、泛型静态字段、异常和取消。

该设计参考了 .NET NativeAOT 的[泛型虚方法依赖分析](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/Common/Compiler/DependencyAnalysis/GVMDependenciesNode.cs)和[泛型字典](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/GenericDictionaryNode.cs)。WindAOT 在转换时生成 C++11 分派函数和查找表，目标端无需加载 NativeAOT。

以下命令将相关用例作为一批运行，复用上文构建的运行库。部分用例还在 `generic-output.json` 中记录共享方法、元数据表和字典的检查结果。`NullContext` 在测试输出目录内生成独立的 IL 副本，让 CoreCLR 和转译器执行同样的普通 `call` 指令，核对空接收者分支上的副作用和异常时机。

```powershell
$cases = 'GenericDispatch','GenericOwners','GvmFactories','GvmCalls','MethodSpecArrays','SharedThreadStatics','SharedTypeQueries',
         'SharedTypeSinks','ClosedDelegateEntries','SharedAsync','GenericConstruction','SpanCovariance','NullContext',
         'BindingSignatures','DefinitionTokens','TypeHandleTables'
./evaluation/CheckRuntime.ps1 -Tool $cli -Out artifacts/gvm -RuntimeExport $rt -Cases $cases -Jobs 2
./evaluation/CheckRuntime.ps1 -Tool $cli -Out artifacts/gvm-packed -RuntimeExport $rt -ManagedFrom artifacts/gvm -CompactTypeof -Cases BindingSignatures,DefinitionTokens -Jobs 2
```

## 与 NativeAOT 对照

在 Windows x64 的 Visual Studio 开发者 PowerShell 里运行以下命令。需要 .NET 11 SDK、NativeAOT 工具链、CMake 和 Ninja。测试使用仓库中的 [NativeWorkload](../evaluation/NativeWorkload/Program.cs)，包含整数运算、字典、按引用传递结构体、泛型虚调用和对象分配。

```powershell
./evaluation/CompareNative.ps1 -Tool $cli -Out artifacts/native-comparison -Jobs 2 -Rounds 4
```

脚本保存 ILC 响应文件，核对其实际应用 DLL 与 WindAOT 输入的 SHA-256，并用同一 DLL 的 .NET 输出检查每次原生运行。两套工具使用相同版本的 .NET 框架与 Release 配置，各自的基础库、裁剪和运行时实现仍有差异。

`comparison.json` 记录 PE 各节、构建各步用时、两边的每次实测与中位数。第 0 轮预热，其余轮次交换执行顺序。耗时包含从进程启动到退出的全过程，内存是每 10 毫秒读取的进程峰值工作集，末次采样后还可能增长。应在机器空闲时测量。NativeAOT 的 `publish` 包含编译托管输入的时间，WindAOT 从已有 DLL 开始。传入 `-RuntimeExport` 会复用已编译的运行库，报告会注明这项差别。

### ConsoleAppFramework 原生测试

Windows x64 对照使用 [ConsoleAppFramework.NativeAotTests](https://github.com/Cysharp/ConsoleAppFramework/tree/6733eea206609bb738372241a46f48be066ea205/tests/ConsoleAppFramework.NativeAotTests) 的隔离副本。仅将测试项目的目标框架从 `net10.0` 改为 `net11.0`。在 SDK 11.0.101 和 .NET 11.0.1 上，先发布官方 NativeAOT 版本，从 ILC 响应文件收集入口与依赖，再按 SHA-256 核对 WindAOT 的 22 个应用程序集。

直接执行两份程序及其 `--list-tests` 模式。两边都发现并通过了 `RunWithFilter` 和 `JsonInvalid`，无失败和跳过，退出码均为 0。无效 JSON 的解析错误是第二个测试的预期输出。使用 `--output Detailed` 时，两边的并发消息都可能交错。测试只覆盖这两个入口。框架实现和反射策略仍有差异。

## 与 0.2 系列的关系

当前入口以可执行程序集为主，也可按平台导出 Windows x64 DLL、Apple 原生库和 Android 共享库，见[平台专用选项](OPTIONS.md#平台专用选项)。原生工程包含独立的 C++ 运行库和第三方依赖。仓库保留上游 dn2cpp 的 Emscripten / WebAssembly 构建逻辑。旧系列的指定方法入口、导出库、WASI 等用法保留在 [legacy 分支](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。
两套工程的生成结果、内存布局和命令行并不完全相同。迁移时从同一份托管输入重新转换，保留旧成品供对照。
