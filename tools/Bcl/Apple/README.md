# 按部署版本重建 Apple PAL

[build.py](build.py) 读取[统一源码 BCL](../README.md#apple-平台与-portable-bcl) 和对应的 .NET 源码，生成可由 `--external-runtime-pack` 直接使用的外部包。适合应用的最低部署版本早于官方 PAL 要求、且本机 SDK 仍支持该部署版本的情形。例如 .NET 11.0.1 的 macOS 静态库要求 macOS 14.0，使用 Xcode 27.3 重建后可以选择 macOS 12.0。

## 输入

- 在 Mac 上使用 Xcode、Python 3、CMake 3.26+、Ninja、.NET 11 SDK。通过 `DEVELOPER_DIR` 选择 Xcode。可用 `xcodebuild -showsdks` 查询 SDK，再传入 `--sdk 27.3`。省略时使用当前 Xcode 对应平台的默认 SDK。
- 准备 [dotnet/runtime ee358105ac01d75539f3b08a5afd8230664af4ff 的原版归档](https://codeload.github.com/dotnet/runtime/tar.gz/ee358105ac01d75539f3b08a5afd8230664af4ff)。[产品锁](../../../src/WindAOT/Targets/net11.0.lock.json) 标明 .NET 11.0.1 与提交。[工具链锁](../CoreLib/toolchain.json) 中的 `archive` 是原始 gzip 文件的 SHA-256。可复用构建 CoreLib 时保存的文件。
- 输入包可用 `tools/Bcl/pack.py create --cores` 生成的 portable BCL，也可以用同一版本锁的微软 CoreCLR 原包对照。输入中须包含所有选中 RID。脚本保留输入包，在新的输出目录封装。每个 `--target` 单独编译，CPU 相同的 iOS 真机和模拟器也需要两个 RID。一次调用共享同一 `--min-os`，不同部署版本分开生成。
- macOS 的 `System.Globalization.Native` 使用完整的 ICU4C 头文件。可以传入 `--icu-include /path/to/icu/include`，或为 ICU4C 源码分别传入 `--icu-include /path/to/icu4c/source/common --icu-include /path/to/icu4c/source/i18n`。不传时沿用上游查找逻辑，包括 Homebrew 的 icu4c 目录。运行时使用 macOS 的 `libicucore`。iOS 直接使用 SDK 头文件。

## 从仓库根目录运行

先按 [BCL 文档](../README.md#apple-平台与-portable-bcl) 准备 `artifacts/apple-source-bcl`，将上面的原始归档放在 `artifacts/runtime.tar.gz`。以下命令使用 Bash 或 zsh。

```sh
dotnet build tools/Bcl/External -c Release -o artifacts/bcl-external
args=(--archive artifacts/runtime.tar.gz --bundle artifacts/apple-source-bcl
      --producer artifacts/bcl-external/External.dll)
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --min-os 12.0 \
  --target osx-arm64 --target osx-x64 --out artifacts/pal-mac12
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --min-os 15.0 \
  --target ios-arm64 --target iossimulator-arm64 --target iossimulator-x64 \
  --out artifacts/pal-ios15
```

脚本先校验源码包摘要，按需提取源码。上游 [configurecompiler.cmake](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/eng/native/configurecompiler.cmake) 将 macOS 最低版本设为 14.0。[父工程](CMakeLists.txt) 加载上游配置后、在 PAL 功能探测前恢复请求的版本。上游的 [minipal](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/minipal/CMakeLists.txt) 和 [原生库](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/CMakeLists.txt) 工程负责实际编译 C、Objective-C 和 Swift。跨 CPU 和移动端构建使用上游对应的 CMake 探测缓存。全程保留原始源码和 Mach-O 版本信息。

x64 上的 `gss_OID_desc` 结构在偏移 4 处存放指针。[上游的 GSS 实现](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/System.Net.Security.Native/pal_gssapi.c#L253-L256) 使用静态描述符，ld 需要对这个非对齐指针执行重定位。仅在 x64 构建目录的副本中，CMake 将此处改为引用 Apple GSS 提供的同一个 Kerberos 主体名称 OID（`GSS_KRB5_NT_PRINCIPAL_NAME`）。脚本检查原生归档确实引用了系统符号，在包来源中标注 `system-gss-oid`。这个操作不改动下载的源码包或微软发布的二进制归档。

脚本调用 [External](../External/Program.cs) 的 `stage`、`seal` 和 `verify`，保留经过校验的托管程序集和许可证，替换五个原生静态库。打包前还会核对每个对象的 SDK 与部署版本，检查目标架构、设备或模拟器平台以及 PAL 符号。全部通过后才移出临时目录。新包具有独立的来源标识和文件摘要，使用时需要显式指定外部包。更换 Xcode、SDK 或头文件后应重新封装和验证。

## 历史 SDK 的基础接口

要移植到旧 SDK，`--minimal` 可单独重建内存、errno、随机数和自动释放池接口。结果包只有 `libSystem.Native.a` 与 `libaotminipal.a` 两个原生归档，来源标识包括 `minimal-security-random`。用 `--sysroot` 指定独立 SDK，或用 `--sdk` 选择已安装的 SDK。两个参数并用时必须匹配。只有这一模式允许使用 `ios-armv6`、`ios-arm` 和 `osx-x86`。旧版目标需要在输入包中先生成各自的 portable CoreLib。

需要文件、用户信息、进程、终端、环境变量、字符串格式化和系统架构查询时，可在 `--minimal` 后加 `--with-io`。macOS 和 iOS 4.0 起的移动目标还包含 Foundation 的目录查询。

脚本运行[上游 LibsNative 探测](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/configure.cmake)，以目标 SDK 和部署版本编译对应的 System.Native 和 minipal 源文件。交叉编译时还需要 CMake、Ninja 和能链接目标程序的工具链。macOS 使用桌面控制台与信号处理，iOS 使用 Foundation 日志并禁用 `fork`。缺少编译器线程存储时，minipal 通过 `pthread_threadid_np` 逐次取得线程 ID，不缓存。如果 macOS SDK 缺少进程创建所需的 `posix_spawn` 选项，使用上游 POSIX 进程实现。打包前会强制链接两个归档的所有对象，检查重复的实现和未解析的符号。对于早于 `openat`、`mkdirat` 和 `unlinkat` 的部署目标，临时编译副本移除对应的三个导出，避免把缺失的系统调用带进应用。依赖这些导出的程序会在 WindAOT 导出时报告缺少的符号。

请参阅[基础 PAL 的构建与验证命令](../../../evaluation/Apple/LEGACY.md#从固定源码构建基础-pal)。这两种精简配置都不包含全球化、完整的文件和网络支持、证书或 TLS。SDK 未声明目标 CPU 或部署版本时，构建脚本允许尝试编译基础归档并发出提示。最终链接仍需兼容的系统库。

## 用同一份应用 IL 验证

```sh
dotnet build src/WindAOT -c Release -o artifacts/tool
dotnet build evaluation/BclAbi -c Release -o artifacts/input
dotnet artifacts/tool/windaot.dll artifacts/input/BclAbi.dll \
  --platform macos --target arm64 --min-os 12.0 \
  --external-runtime-pack artifacts/pal-mac12 -o artifacts/mac12-cpp
cmake -S artifacts/mac12-cpp -B artifacts/mac12-native -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/mac12-native --target app --parallel 1
python3 -B evaluation/RuntimePacks/check_native.py --project artifacts/mac12-cpp \
  --input artifacts/input/BclAbi.dll --rid osx-arm64 \
  --image artifacts/mac12-native/bin/BclAbi --out artifacts/mac12-native.json
```

对 x64 使用独立构建目录并替换 `--target` 和 `--rid`。本机不能执行相应架构时给 `check_native.py` 加上 `--inspect-only`。iOS 可选择 `--platform ios --target arm64 --abi device` 或 `--abi simulator`，配合 `--min-os 15.0 --external-runtime-pack artifacts/pal-ios15`。命令行探针可选 `--apple-entry managed`，检查镜像时传 `bin/BclAbi.app/BclAbi`。

## 本地验证范围

开发机是 macOS 27.2 ARM64，Xcode 27.3，Apple Clang 21，CMake 3.31.10，macOS 使用 ICU4C 68 头文件。SDK 27.3 的 `SDKSettings.json` 对 macOS 和 iOS 分别规定 12.0 与 15.0 的部署下限。上游源码可单独编译出带 macOS 11.0 标记的 ARM64 对象。完整五库重建和应用链接均按 SDK 声明拒绝低于部署下限的请求。

| RID | 部署版本 | 五库对象与外部包 | BclAbi 编译和链接 | 执行 |
| --- | --- | --- | --- | --- |
| osx-arm64 | 12.0 | 90 个对象通过 | 通过 | macOS 27.2 主机和 12.5.1 虚拟机通过 |
| osx-x64 | 12.0 | 90 个对象通过 | 通过 | 未运行，无 Rosetta |
| ios-arm64 | 15.0 | 77 个对象通过 | 通过 | 未运行 |
| iossimulator-arm64 | 15.0 | 77 个对象通过 | 通过 | iOS 17.0 与 27.2 模拟器通过，另运行 ApplePal |
| iossimulator-x64 | 15.0 | 77 个对象通过 | 通过 | 未运行 |

这五项使用同一份 `net11.0` BclAbi.dll 和各 RID 的 portable BCL。另用 macOS 12.0 ARM64 外部包在本机运行了 [ApplePal](../../../evaluation/ApplePal/README.md)，链接器开启 `-fatal_warnings`。Unicode、线程、GC、反射、异常、文件及时间戳、区域排序与时区、DNS、RSA、X.509 和 TLS 1.2 回环测试均通过。

使用官方 CoreCLR 对照包时，也在含空格和中文的目录内重建并封装了 `osx-arm64` 和 `ios-arm64`，二者共用 15.0 部署目标。该组合通过 `--check`，仅作静态对照。

SDK 支持的最低版本、应用依赖的 API 和操作系统实测是不同的条件。[Monterey 运行记录](../../../evaluation/Apple/README.md#macos-monterey) 列出同一组二进制文件在两版 macOS 上的结果。未在 macOS 12.0 或 iOS 15 上执行。历史 32 位工具链需要配套的 SDK、平台源码和静态库，参阅[历史目标说明](../README.md#apple-平台与-portable-bcl)。
