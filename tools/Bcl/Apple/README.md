# 按部署版本重建 Apple PAL

[build.py](build.py) 从锁定的 .NET 源码为指定的 Apple 平台和 ABI 编译原生 PAL。visionOS、watchOS 需要将各自的 PAL 与对应的 [portable BCL](../README.md#apple-平台与-portable-bcl) 封装。macOS、iOS、Mac Catalyst、tvOS 也可用这条路径调整部署版本。例如 .NET 11.0.1 的 macOS 静态库要求 macOS 14.0，使用 Xcode 27.3 重建后可以选择 macOS 12.0。

- `--bundle <目录> --producer <External.dll>` 生成可直接传给 `--external-runtime-pack` 的外部包。
- `--native-only` 仅输出 `<输出目录>/<rid>/*.a`，无需先准备托管程序集。只拿到这些归档时还不能作为运行时包使用。自行封装时请保留许可文件，并用 [External](../External/Program.cs) 的 `seal` 和 `verify` 检查整个包。

## 输入

- 在 Mac 上使用 Xcode、Python 3、CMake 3.26+（visionOS 用 3.28+）、Ninja。生成外部包还需 .NET 11 SDK。通过 `DEVELOPER_DIR` 选择 Xcode。可用 `xcodebuild -showsdks` 查询 SDK，再传入 `--sdk 27.3`。省略时使用当前 Xcode 对应平台的默认 SDK。也可用 `--sysroot` 指向独立 SDK，两个参数并用时版本必须匹配。
- 准备 [dotnet/runtime ee358105ac01d75539f3b08a5afd8230664af4ff 的原版归档](https://codeload.github.com/dotnet/runtime/tar.gz/ee358105ac01d75539f3b08a5afd8230664af4ff)。[产品锁](../../../src/WindAOT/Targets/net11.0.lock.json) 标明 .NET 11.0.1 与提交。[工具链锁](../CoreLib/toolchain.json) 中的 `archive` 是原始 gzip 文件的 SHA-256。可复用构建 CoreLib 时保存的文件。
- 输入包可用 `tools/Bcl/pack.py create --cores` 生成的 portable BCL，也可以用同一版本锁的微软 CoreCLR 原包对照。输入中须包含所有选中 RID。脚本保留输入包，在新的输出目录封装。每个 `--target` 单独编译，CPU 相同的 iOS 真机和模拟器也需要两个 RID。一次调用共享同一 `--min-os`，不同部署版本分开生成。
- macOS 的 `System.Globalization.Native` 使用完整的 ICU4C 头文件。可以传入 `--icu-include /path/to/icu/include`，或为 ICU4C 源码分别传入 `--icu-include /path/to/icu4c/source/common --icu-include /path/to/icu4c/source/i18n`。不传时沿用上游查找逻辑，包括 Homebrew 的 icu4c 目录。运行时使用 macOS 的 `libicucore`。其他 Apple 目标使用所选 SDK 的头文件。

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

### Mac Catalyst、tvOS、visionOS 与 watchOS

把 `args` 中的输入目录换成包含相应 RID 的源码 BCL，按需运行下面的命令。一次构建的多个 RID 共用同一个最低部署版本。脚本顺序编译各切片，每次使用一个编译任务。

```sh
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --min-os 13.1 \
  --target maccatalyst-x64 --out artifacts/pal-catalyst-intel
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --min-os 14.0 \
  --target maccatalyst-arm64 --out artifacts/pal-catalyst-arm
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --min-os 15.0 \
  --target tvos-arm64 --target tvossimulator-arm64 --target tvossimulator-x64 \
  --out artifacts/pal-tv
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --min-os 1.0 \
  --target visionos-arm64 --target visionossimulator-arm64 --out artifacts/pal-vision
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --min-os 9.0 \
  --target watchos-arm64_32 --target watchossimulator-arm64 --target watchossimulator-x64 \
  --out artifacts/pal-watch
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --min-os 26.0 \
  --target watchos-arm64 --out artifacts/pal-watch-lp64
```

例如只需要 visionOS 模拟器切片时，可单独生成五个静态库。

```sh
python3 -B tools/Bcl/Apple/build.py --archive artifacts/runtime.tar.gz \
  --native-only --target visionossimulator-arm64 --min-os 1.0 --out artifacts/pal-only
ls artifacts/pal-only/visionossimulator-arm64/
```

Mac Catalyst 使用 macOS SDK 内的 `iosmac` 目标，`--sdk` 选的是 macOS SDK 版本，`--min-os` 是 Catalyst 版本。脚本读取 SDK 的 `VersionMap.macOS_iOSMac`，并在 .NET 上游设置编译器参数之后还原用户要求的 `-macabi` 三元组。tvOS 使用上游 tvOS 工程。

[mobile.cmake](mobile.cmake) 为上游尚未列举的 visionOS 与 watchOS 设置同一套 Apple 移动端源码开关。两者均禁用 `fork` 和 `sendfile`，使用移动端的全球化与钥匙串实现。visionOS 沿用 iOS 的源文件清单，watchOS 沿用 tvOS 的无 GSS 清单。CMake、Clang、Swift 和链接器始终针对实际 SDK 与目标 ABI 构建。tvOS 和 watchOS 不提供 `GSS.framework`，因此也不生成 `libSystem.Net.Security.Native.a`。需要该库的托管调用在导出时报告缺少 PAL。

watchOS 设备的 `arm64_32` 使用 AArch64 指令集和 ILP32，脚本要求目标编译器报告 4 字节指针。仅在该架构下，CMake 在构建目录的副本中为 .NET X.509 链的 64 位索引加入范围检查，避免直接窄化为 32 位 `CFIndex`。`arm64` 设备为 LP64，当前 Clang 会将低于 26.0 的部署请求自动升至 26.0。脚本提前拒绝这种不一致的请求。模拟器的 `arm64` 使用独立的 Mach-O 平台与部署范围。

### 构建与校验原理

脚本先校验源码包摘要，按需提取源码。上游 [configurecompiler.cmake](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/eng/native/configurecompiler.cmake) 将 macOS 最低版本设为 14.0。[父工程](CMakeLists.txt) 加载上游配置后、在 PAL 功能探测前恢复请求的版本。上游的 [minipal](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/minipal/CMakeLists.txt) 和 [原生库](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/CMakeLists.txt) 工程负责实际编译 C、Objective-C 和 Swift。跨 CPU 和移动端构建使用上游对应的 CMake 探测缓存。全程保留原始源码和 Mach-O 版本信息。

x64 上的 `gss_OID_desc` 结构在偏移 4 处存放指针。[上游的 GSS 实现](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/System.Net.Security.Native/pal_gssapi.c#L253-L256) 使用静态描述符，ld 需要对这个非对齐指针执行重定位。仅在 x64 构建目录的副本中，CMake 将此处改为引用 Apple GSS 提供的同一个 Kerberos 主体名称 OID（`GSS_KRB5_NT_PRINCIPAL_NAME`）。脚本检查原生归档确实引用了系统符号，在包来源中标注 `system-gss-oid`。这个操作不改动下载的源码包或微软发布的二进制归档。

完整构建和 `--minimal --with-io` 会强制链接全部归档成员，检查原生库依赖。脚本会检查移动端的 `System.Native` 导入，防止 CMake 符号探测将不可用的 `fork` 路径编译进 PAL。两种输出模式都会核对归档架构，逐个检查成员的 Mach-O 位数、CPU、子类型、平台、SDK 与部署版本。外部包模式还会调用 [External](../External/Program.cs) 的 `stage`、`seal` 和 `verify`，保留经过校验的托管程序集和许可证，替换整套原生静态库，并检查 PAL 符号。全部通过后才移出临时目录。新包具有独立的来源标识和文件摘要，使用时需要显式指定外部包。更换 Xcode、SDK 或头文件后应重新封装和验证。

### GSS 名称属性

锁定的 .NET 11.0.1 [产品源代码](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime/src/native/libs/System.Net.Security.Native/pal_gssapi.c#L565-L660)比独立 runtime 归档多出名称属性查询及能力查询。当前 Apple SDK 的 GSS 框架未声明 `gss_get_name_attribute`。完整包按[产品版的可选接口约定](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime/src/native/libs/configure.cmake)提供[兼容实现](gss_name_attribute.c)。查询报告不可用，清除已认证标志并返回空值。调用成功只代表完成了查询。这里不能取得或验证 Kerberos PAC。认证过程和 TLS 策略均不变。tvOS、watchOS 和精简包仍不带 GSS。

在 macOS 上可用[独立 ABI 探针](../../../evaluation/ApplePal/gss_attribute.c)检查带非零初值的输出，并核对桌面解析表。与原版 NativeAOT 静态库对照时省略 `-DCHECK_GSS_RESOLVER` 并改用该归档的目标版本和路径。

```sh
libs=artifacts/pal-mac12/targets/osx-arm64/native
xcrun --sdk macosx clang -target arm64-apple-macos12.0 -std=c11 -Wall -Wextra -Werror \
  -DCHECK_GSS_RESOLVER -Wl,-fatal_warnings evaluation/ApplePal/gss_attribute.c \
  "$libs/libSystem.Net.Security.Native.a" -framework GSS -o artifacts/gss-attribute
artifacts/gss-attribute
```

## 历史 SDK 的基础接口

要移植到旧 SDK，`--minimal` 可单独重建内存、errno、随机数和自动释放池接口。结果包只有 `libSystem.Native.a` 与 `libaotminipal.a` 两个原生归档，来源标识包括 `minimal-security-random`。`ios-armv6`、`ios-arm`、`osx-x86`、`watchos-armv7k` 和 `watchossimulator-x86` 使用这一模式。旧版目标需要在输入包中先生成各自的 portable CoreLib。

需要文件、用户信息、进程、终端、环境变量、字符串格式化、系统架构、线程和时间查询时，可在 `--minimal` 后加 `--with-io`。macOS 和 iOS 4.0 起的移动目标还包含 Foundation 的目录查询。

可选的 `--minimal --with-crypto` 增加 `libSystem.Security.Cryptography.Native.Apple.a`，也可与 `--with-io` 同用。来源标识追加 `-commoncrypto`。此模式要求支持 `swiftcall` 的 Apple Clang，使用系统 Security 和 CommonCrypto。摘要入口沿用 .NET 11 的 Swift 调用约定，无需安装 Swift 运行库。除系统随机数、摘要和 HMAC 外，iOS 5 及以上和其余支持的部署目标还包含对称密码上下文和 PBKDF2。脚本逐项检查导出和依赖，并对整个归档强制链接。

这个可选模块不含 X.509、钥匙串、CryptoKit 或 `SslStream` 实现。缺少证书导入入口时不能选择托管 Mbed TLS。应用实际依赖的函数仍按符号核验。已有完整包和不带此参数的精简包保持原有选择。见[能力与验证范围](../../../docs/APPLE-BCL.md#精简包的-commoncrypto)。

脚本运行[上游 LibsNative 探测](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/configure.cmake)，以目标 SDK 和部署版本编译对应的 System.Native 和 minipal 源文件。交叉编译时还需要 CMake、Ninja 和能链接目标程序的工具链。macOS 使用桌面控制台与信号处理，iOS 使用 Foundation 日志并禁用 `fork`。缺少编译器线程存储时，minipal 逐次查询线程 ID。若目标 SDK 不提供 `pthread_threadid_np` 声明，使用 `thread_info` 的 `THREAD_IDENTIFIER_INFO`，读取内核线程 ID。如果 macOS SDK 缺少进程创建所需的 `posix_spawn` 选项，使用上游 POSIX 进程实现。打包前会强制链接两个归档的所有对象，检查重复的实现和未解析的符号。对于早于 `openat`、`mkdirat` 和 `unlinkat` 的部署目标，临时编译副本移除对应的三个导出，避免把缺失的系统调用带进应用。依赖这些导出的程序会在 WindAOT 导出时报告缺少的符号。

同一配置还会探测 kqueue、网络接口和 IPv6 数据包信息，具备所需 API 的 SDK 加入上游 Socket、DNS 及网络变更接口。对于缺少 `net/if_types.h` 的 iOS、tvOS、watchOS SDK，额外编译链接 `getifaddrs`、索引与名称互转、MTU 和路由统计查询。确认所需结构和接口可用后，在临时构建目录中提供[五个 Darwin 接口类型常量](legacy_if_types.h)，其余未知类型仍由上游映射为 Unknown。缺少 `netinet/tcp_var.h` 时，协议全局统计与活动连接查询仍返回 `ENOTSUP`。iPhoneOS 4.0 的头文件要求先包含 `sys/socket.h`，旧式收包选项见[ARMv6 网络验证](../../../docs/APPLE-BCL.md#旧版-ios-收包接口)。如果探测失败，则不提供相应的网络接口。应用需要的符号缺失时，导出会报错。

脚本按部署目标检查 `connectx` 和 `disconnectx` 的引入版本，早于 macOS 10.11 或 iOS 9.0 时改用普通连接，并在临时副本中修正回传的首包字节数。另以实际调用探测文件时间、实时时钟和纳秒时钟。保留 [Mach 单调时钟](legacy_ticks.c)，低版本使用 `gettimeofday` 和微秒精度的文件时间回退。强制链接后另查导入表。详见[旧 SDK 测试记录](../../../docs/APPLE-BCL.md#精简-io-pal)。

请参阅[基础 PAL 的构建与验证命令](../../../evaluation/Apple/LEGACY.md#从固定源码构建基础-pal)。精简配置不包含全球化、证书或托管 TLS。不加 `--with-crypto` 时没有独立的 Apple 加密归档。[框架安全随机数](../../../docs/APPLE-BCL.md#精简包的安全随机数)可复用 System.Native 的系统熵源。网络接口需要 `--with-io`。SDK 未声明目标 CPU 或部署版本时，构建脚本允许尝试编译基础归档并发出提示。最终链接仍需兼容的系统库。

### watchOS 2 设备与历史模拟器

Xcode 27.3 的设备 SDK 已不提供 armv7k 系统库，链接器也已移除该架构。Xcode 7.3.1 中的 WatchOS 2.2 SDK 提供 armv7k，WatchSimulator 2.2 SDK 提供 i386。两者用 `--minimal --with-io` 可额外编译线程、套接字、DNS 和 kqueue 接口。设备 SDK 没有 `sys/socketvar.h`，脚本只在临时副本中去掉该内部头文件依赖，保留上游对 Darwin socket linger 秒数的 16 位限制。这个版本还没有 `clock_gettime`，因此上游 `pal_time.c` 所需的两个单调时钟接口由 [mach_absolute_time](legacy_ticks.c) 提供。使用该包的应用需开启 `--invariant-globalization true`。

以下命令沿用前文的 `args`。令 `legacy` 指向两个历史 SDK 所在的目录，`tc` 指向带 ld64-305 的 [Apple CommandLineTools 目录](../../../evaluation/Apple/LEGACY.md#在新-mac-上交叉链接-i386)。Apple 芯片 Mac 需能通过 Rosetta 运行这个旧版链接器。模拟器的 `libsystem_sim_*` 明确重导出三个宿主接口，在已不提供 i386 支持的主机上需要为这些间接依赖指定对应的宿主链接桩。应用与 PAL 始终使用模拟器的 `libSystem`。

```sh
(
  export LDFLAGS="-fuse-ld=\"$tc/usr/bin/ld\" -mlinker-version=305"
  python3 -B tools/Bcl/Apple/build.py "${args[@]}" --minimal --with-io \
    --target watchos-armv7k --sysroot "$legacy/WatchOS2.2.sdk" --min-os 2.0 \
    --out artifacts/pal-watch-armv7k
  for file in kernel pthread platform; do
    stub="$tc/SDKs/MacOSX10.13.sdk/usr/lib/system/libsystem_$file.tbd"
    export LDFLAGS="$LDFLAGS -Wl,-dylib_file,/usr/lib/system/libsystem_$file.dylib:\"$stub\""
  done
  python3 -B tools/Bcl/Apple/build.py "${args[@]}" --minimal --with-io \
    --target watchossimulator-x86 --sysroot "$legacy/WatchSimulator2.2.sdk" --min-os 2.0 \
    --out artifacts/pal-watch-i386
)
```

### tvOS 9 的设备与模拟器

Xcode 7.3.1 的 AppleTVOS 9.2 和 AppleTVSimulator 9.2 提供了 tvOS 9.0 所需的系统库。沿用上文的 `args` 和 `legacy`，使用当前链接器。此处同样包含 socket、DNS、kqueue 和基于 `mach_absolute_time` 的计时接口，应用需开启 `--invariant-globalization true`。

```sh
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --minimal --with-io \
  --target tvos-arm64 --sysroot "$legacy/AppleTVOS9.2.sdk" --min-os 9.0 \
  --out artifacts/pal-tv-arm64
python3 -B tools/Bcl/Apple/build.py "${args[@]}" --minimal --with-io \
  --target tvossimulator-x64 --sysroot "$legacy/AppleTVSimulator9.2.sdk" --min-os 9.0 \
  --out artifacts/pal-tv-x64
```

[历史应用验证](../../../evaluation/Apple/LEGACY.md#tvos-9-和-watchos-2)包含 C++ 头文件、链接器选择和完整探针命令。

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

### 扩展平台的 PAL

以下 13 个切片均已完成源码编译、归档成员检查、全量强制链接和外部包校验。表中记录实际构建使用的部署版本。应用还需满足宿主和依赖库的 API 要求，运行结果需另行验证。

| 目标与 CPU | SDK | 部署版本 | Mach-O 平台 | 每个切片的库数 / 对象数 |
| --- | --- | --- | --- | --- |
| Mac Catalyst x64 / arm64 | macOS 27.3 | 13.1 / 14.0 | 6 | 5 / 77 |
| tvOS arm64 真机、arm64 与 x64 模拟器 | AppleTVOS / AppleTVSimulator 27.3 | 15.0 | 3 / 8 | 4 / 76 |
| tvOS arm64 真机、x64 模拟器 | AppleTVOS / AppleTVSimulator 9.2 | 9.0 | 3 / 8 | 2 / 27、2 / 29 |
| visionOS arm64 真机与模拟器 | XROS / XRSimulator 27.3 | 1.0 | 11 / 12 | 5 / 77 |
| watchOS arm64_32 / arm64 真机 | WatchOS 27.3 | 9.0 / 26.0 | 4 | 4 / 76 |
| watchOS arm64 与 x64 模拟器 | WatchSimulator 27.3 | 9.0 | 9 | 4 / 76 |
| watchOS armv7k 真机 | WatchOS 2.2 | 2.0 | 4 | 2 / 27 |
| watchOS i386 模拟器 | WatchSimulator 2.2 | 2.0 | 9 | 2 / 29 |

历史对象使用 `LC_VERSION_MIN_TVOS` 或 `LC_VERSION_MIN_WATCHOS`，由 CPU 区分真机与模拟器。另以 visionOS 2.0 模拟器部署目标验证了显式 `--sdk`、`--sysroot` 和 `--native-only`。混入相同 CPU 的另一平台对象、在同一归档混入 arm64 与 arm64_32、将模拟器归档移植到真机包的反向检查均按预期失败。

本轮还使用 SDK 27.3 重建了下表中的五个 macOS 和 iOS 切片并通过相同的链接与封装检查。macOS 使用 ICU4C 64.1 头文件。

### macOS 和 iOS 既有记录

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
