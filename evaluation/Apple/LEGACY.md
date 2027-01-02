# 历史 Apple SDK 与 32 位移植

普通 `net11.0` 输入可以使用工作负载未覆盖的 SDK。这里用 [BclAbi](../BclAbi/Program.cs) 验证历史 ABI 到最终 IPA 的路径，用[跨平台原生库夹具](../WindowsNativeLibrary/) 验证静态归档和 C++ 宿主。仓库不附带 Apple SDK、第三方历史二进制库或签名材料。

## 准备外部包

先按 [portable BCL 文档](../../tools/Bcl/README.md#apple-平台与-portable-bcl) 构建所需 RID 的源码包，令 `bundle` 指向该目录。`ios-armv6`、`ios-arm` 和 `osx-x86` 提供托管实现，启用程序实际调用的原生功能还需要同一 ABI 的 PAL。设备 SDK 的路径用 `sysroot` 指定，`archive` 为同一提交的 [.NET 源码归档](../../tools/Bcl/Apple/README.md#输入)。

### 从固定源码构建基础 PAL

`--minimal` 生成独立的外部包，包含内存、errno、随机数及自动释放池接口。它适用于依赖较少的程序和原生库，需要 `--invariant-globalization true`。macOS 上的 `Console.WriteLine` 还需要文件和终端接口，可用 `--minimal --with-io` 构建。缺少符号时导出器会指出具体依赖。完整的全球化、文件、网络和加密功能请选用相应部署目标的[五库 PAL](../../tools/Bcl/Apple/) 或自备外部包。

`minimal.py` 在单独的构建目录编译 .NET 的四个 System.Native 源文件和 minipal 的随机数实现。开启 `--with-io` 后还会编译平台对应的 I/O 源文件，并用 `-force_load` 链接所有归档成员。早期 SDK 没有 CommonRandom，临时源码改用 Security 的 [SecRandomCopyBytes](https://developer.apple.com/documentation/security/secrandomcopybytes(_:_:_:))。失败时仍返回上游的失败码。最终链接和静态库的 `.rsp` 均保留相应的 Framework 依赖。

`tool` 指向编译好的 WindAOT 命令行程序。下面的命令要求所选的五个 RID 都在 `bundle` 中。只验证其中一种时可以仅准备对应 RID 并执行相应命令。

```sh
set -e
export CMAKE_BUILD_PARALLEL_LEVEL=1
dotnet build tools/Bcl/External -c Release -o artifacts/legacy-producer
producer="$PWD/artifacts/legacy-producer/External.dll"
work=$(mktemp -d)
build_pal() {
  python3 -B tools/Bcl/Apple/build.py --minimal --archive "$archive" \
    --bundle "$bundle" --producer "$producer" "$@"
}
build_pal --target ios-arm --target ios-arm64 --min-os 7.0 --sysroot "$sysroot" --out "$work/ios7"
build_pal --target ios-armv6 --min-os 4.2 --sysroot "$sysroot" --out "$work/ios4"
build_pal --target osx-x86 --min-os 10.9 --out "$work/i386"
build_pal --target osx-arm64 --min-os 12.0 --out "$work/mac"
pack="$work/ios7"
```

### 使用现有的原生 PAL

如果已有配套实现，可改用以下命令封装。`pal` 下的 `arm/` 和 `arm64/` 分别含对应版本的 `libSystem.Native.a` 和 `libaotminipal.a`。运行前按实际路径设置变量。脚本只替换新建暂存目录中的原生文件。

```sh
set -e
dotnet build tools/Bcl/External -c Release -o artifacts/legacy-producer
producer="$PWD/artifacts/legacy-producer/External.dll"
work=$(mktemp -d)
pack="$work/pack"
dotnet "$producer" stage "$bundle" "$pack" ios-arm ios-arm64
for arch in arm arm64; do
  libs="$pack/targets/ios-$arch/native"
  if test -d "$libs"; then mv "$libs" "$work/stock-$arch"; fi
  mkdir "$libs"
  cp "$pal/$arch/libSystem.Native.a" "$pal/$arch/libaotminipal.a" "$libs/"
done
dotnet "$producer" seal "$pack" local-ios-legacy 11.0.1
dotnet "$producer" verify "$pack"
```

封装时请保留所用组件的许可声明，另行核实来源。以上两个归档仅覆盖本探针所需的原生依赖，示例启用 `--invariant-globalization true`。使用区域性、证书、TLS 等功能时须补齐相应平台实现和系统依赖。

## 构建检查

下面复现 [iPad mini 4 验证](#ipad-mini-4-真机验证)用的两套链接配置。`sysroot` 是从 Xcode 7.3.1 取得的 `iPhoneOS9.3.sdk` 绝对路径，`tc` 指向独立的 macOS 10.13 Command Line Tools 目录。两种架构均使用 Apple Clang 21 和 `tc` 中的 libc++ 头文件，系统库来自设备 SDK。仅 ARMv7 显式选择 ld64-305。更换工具链时按实际链接器和 SDK 调整版本参数，并使用新的 CMake 构建目录。

实测使用 CMake 3.31.10 和 Ninja。改用 `-G Xcode` 时，Xcode 27.3 在识别编译器时即拒绝这套旧 SDK 和部署目标，报告的 iOS 部署范围从 15.0 开始。使用它附带的 Clang 仍可通过 Ninja 构建。

```sh
export CMAKE_BUILD_PARALLEL_LEVEL=1
headers="$tc/usr/include/c++/v1"
check_legacy() {
  python3 -B evaluation/Apple/check_legacy.py --tool "$tool" "$@"
}
(
  export LDFLAGS="-mlinker-version=305 -fuse-ld=\"$tc/usr/bin/ld\" -Wl,-sdk_version,9.3"
  check_legacy --external "$pack" --sysroot "$sysroot" --libcxx "$headers" --target armv7 --min-os 7.0
)
check_legacy --external "$pack" --sysroot "$sysroot" --libcxx "$headers" --target arm64 --min-os 7.0
```

[脚本](check_legacy.py) 从 SDK 元数据读取版本并显式传给 `--apple-sdk`，随后将 `-DCMAKE_OSX_SYSROOT="$sysroot"` 传给 Ninja 生成器。它检查外部包、指针宽度、UIKit 入口、CPU、设备平台、部署版本、实际链接的 SDK、Info.plist 及 IPA 内容。运行结束删除本次导出与编译目录。检查不触发签名、安装或设备启动。

如果当前 SDK 只有可用的头文件，`--archive-only` 指定 `--apple-output static` 和 `-DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY`，逐个检查归档内的 Mach-O 对象、平台、版本及所需符号。选择这一模式不会放宽对最终链接产物的检查。`--run-host` 则使用可执行的本机架构，以 `.a` 和 `.rsp` 直接链接独立 C++ 宿主，在两种 GC 模式下从原生线程调用托管导出。

```sh
macsdk="$(xcrun --sdk macosx --show-sdk-path)"
check_legacy --archive-only --external "$work/ios4" --sysroot "$sysroot" \
  --target armv6 --min-os 4.2 --libcxx "$headers"
check_legacy --archive-only --external "$work/i386" --sysroot "$macsdk" \
  --target i386 --min-os 10.9
check_legacy --run-host --external "$work/mac" --sysroot "$macsdk" \
  --target arm64 --min-os 12.0
```

### ARMv7 初始化指针

按 [AAPCS32 的代码指针约定](https://github.com/ARM-software/abi-aa/blob/main/aapcs32/aapcs32.rst#L586-L588)，位 0 为 1 表示 Thumb，为 0 表示 ARM。如果链接器丢失了 Thumb 位，dyld 在进入 `main` 前就可能以错误的指令集调用构造函数。CPU、平台、部署版本和签名检查都可能通过。

iOS ARMv7 应用和动态库会先用当前构建配置链接一个[独立构造函数](../../src/WindAOT/templates/apple/Armv7Init.cpp)。[检查脚本](../../src/WindAOT/templates/apple/CheckArmv7.cmake) 按专用代码段定位函数，在 `__mod_init_func` 中核对它的地址和指令集位，允许其他条目使用不同的指令集。探针只用于构建，不执行、不打进应用。静态归档没有最终链接，使用归档的宿主需自行核对其链接器。检查覆盖当前 C++ 配置，不能逐项证明外部库或不同编译选项产生的初始化指针正确。

可以在配置好工程后单独执行 `cmake --build build --target wind_armv7_check --config Release`。若出现 `Invalid ARMv7 initializer pointer`，用上面的 `LDFLAGS` 方式选择兼容的 Apple 链接器，重新配置并构建。工程根据链接结果判断兼容性，不限定链接器或 SDK 版本。仅测试解析逻辑时，在仓库根目录运行 `python3 -B evaluation/Apple/test_armv7.py`，无需历史 SDK。

若 SDK 仅带 `SDKSettings.plist`，工程还会按产品种类和[构建配置](https://cmake.org/cmake/help/v3.20/variable/CMAKE_TRY_COMPILE_CONFIGURATION.html)分别测试 `-platform_version`。在 Ninja Multi-Config 下用不同链接器构建 Debug 和 Release 时，两者独立决定是否传入这个选项。`check_legacy.py` 还用 `nm -m` 将 ARMv7 探针目标文件的 Thumb 标记与代码段交叉核对，并检查探针未进入应用。

### 在新 Mac 上交叉链接 i386

`--link-host` 把已链接并检查过的 C++ 宿主保存到一个新文件，便于在另一台 Mac 或兼容的模拟环境中运行。本次使用 Apple 的 macOS 10.13 SDK、配套的 libc++ 头文件和 ld64-305。新 Xcode 的 `ld` 虽然列出了 i386，但实际链接拒绝该架构。旧版链接器是 x86_64 程序，在 Apple 芯片上通过 Rosetta 执行。

下面的 `tc` 指向独立的 CommandLineTools 目录，保留原始的 `usr/bin`、`usr/lib`、`usr/include` 和 `SDKs` 结构。使用与实际链接器版本匹配的 `-mlinker-version` 让 Clang 生成旧版 ld64 支持的选项。

```sh
mac13="$tc/SDKs/MacOSX10.13.sdk"
build_pal --target osx-x86 --sdk 10.13 --sysroot "$mac13" --min-os 10.9 --out "$work/mac13"
(
  export LDFLAGS="-fuse-ld=\"$tc/usr/bin/ld\" -mlinker-version=305"
  check_legacy --external "$work/mac13" --sysroot "$mac13" \
    --libcxx "$tc/usr/include/c++/v1" --target i386 --min-os 10.9 \
    --link-host "$work/native-host-i386"

  build_pal --target osx-x86 --with-io --sysroot "$mac13" --min-os 10.9 --out "$work/mac13-io"
  dotnet build evaluation/BclAbi -c Release -o "$work/managed"
  "$tool" "$work/managed/BclAbi.dll" --platform macos --target x86 --min-os 10.9 \
    --apple-sdk 10.13 --apple-output executable --apple-sign off --invariant-globalization true \
    --external-runtime-pack "$work/mac13-io" -o "$work/cli"
  export CXXFLAGS="-nostdinc++ -isystem \"$tc/usr/include/c++/v1\""
  export OBJCXXFLAGS="$CXXFLAGS"
  cmake -S "$work/cli" -B "$work/build" -G Ninja -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_OSX_SYSROOT="$mac13"
  cmake --build "$work/build" --target app
  xcrun otool -l "$work/build/bin/BclAbi" | grep -A4 LC_VERSION_MIN_MACOSX
)
```

其他命令行探针也能沿用上面的编译步骤。将项目名和输入 DLL 换成下表对应的项目，每次使用新的输出目录。直接导出 `GenericReflectionCalls.dll` 时，附加 `--rdxml evaluation/GenericReflectionCalls/rd.xml`。在客机的可写临时目录里分别设置 `DN2CPP_GC_INCREMENTAL=0` 和 `1` 启动各程序。要构建 x64 对照组，将包的目标改为 `osx-x64`，`check_legacy.py` 选择 `--target x86_64`，WindAOT 选择 `--target x64`。

### 单独检查 UIKit 入口

如果只有 SDK 和编译器，可以单独检查两个 Objective-C 入口。下例对 ARMv6 生成目标文件，并检查 Mach-O 版本、CPU、入口和导入。该模式不需要 PAL，也不编译 C++ 运行时或链接应用。

```sh
python3 -B evaluation/Apple/check_legacy.py --hosts-only --sysroot "$sysroot" \
  --target armv6 --min-os 3.1
```

UIKit 控制台把两个阻塞读取器和托管入口分配给独立的 `NSThread`，通过主线程更新界面。部署版本早于 iOS 4 时直接把控制器的视图挂载到窗口上。使用 iPhoneOS 9.3 SDK 并启用 `-Werror=unguarded-availability`，ARMv6 的 iOS 2.0、3.1、4.2 两种入口均通过目标文件检查。基础 PAL 需要 `posix_memalign`，最低 iOS 3.0。添加 `--with-io` 还需要 iOS 3.2 引入的 pthread 接口及可链接的 SDK。该 SDK 缺少 ARMv6 链接库。

## ARMv6 的 64 位原子操作

Darwin ARMv6 的 64 位字段可能只按 4 字节对齐。对这些地址使用 Clang 的 64 位原子内建函数，会引入早期 iOS 缺少的 `__atomic_*` 辅助函数。该目标的 `Interlocked` 和 `Volatile` 共用[同一把 pthread 锁](../../runtime/core/intrinsics/dn2cpp_apple_armv6_atomics.inc)，在锁内复制 8 字节对象表示。指针和 32 位操作保持原有实现。

`--archive-only --target armv6` 在原有宿主用例之外加入 [Armv6Atomics](Armv6Atomics/Probe.cs)，检查导出和归档中残留的原子依赖。运行时断言覆盖整数回绕、交换、位运算、负零与 NaN 载荷。独立原生宿主调用 WindAOT 生成的 `Check` 方法，在 [touchHLE 0.3.0](https://github.com/touchHLE/touchHLE/releases/tag/v0.3.0) 下对 4 字节对齐的三个字段执行通过。该宿主使用 [common-3.0.sdk](https://github.com/touchHLE/common-3.0-sdk) 链接 ARMv6 指令集的独立测试程序，最低版本为 iPhone OS 3.0。这项测试未经过完整应用的初始化和导出包装，也未运行 Apple 系统或真机。

## 用 iPhoneOS 4.0 SDK 验证 ARMv6

[Apple Developer 历史下载](https://developer.apple.com/download/all/?q=Xcode%203.2.3) 中的 Xcode 3.2.3 和 iOS SDK 4.0.2 含有独立的 `iPhoneSDK4_0.pkg`。本次使用其设备 SDK，`SDKSettings.plist` 标识为 `iphoneos4.0`，系统版本文件为 4.0.2 (8A400a)。归档命令沿用上面的 `build_pal` 和 `check_legacy`，把 `sysroot` 指向该 SDK 根目录，`headers` 指向独立的 libc++ 头文件目录。

```sh
build_pal --target ios-armv6 --min-os 4.0 --sysroot "$sysroot" --out "$work/ios40"
check_legacy --archive-only --external "$work/ios40" --sysroot "$sysroot" \
  --target armv6 --min-os 4.0 --libcxx "$headers"
```

Apple Clang 21 配合 Command Line Tools 10.13 的 libc++ 头文件通过归档检查。早期 ARM 头文件在严格 C++ 模式下隐藏一组 C99 数学声明，ARMv6 编译使用 GNU C++ 方言。缺少 `F_DUPFD_CLOEXEC` 的 iOS SDK 使用 `F_DUPFD` 后设置 `FD_CLOEXEC`。该平台的 PAL 不允许启动子进程。

### 链接未签名的 ARMv6 应用

设备 SDK 的 `crt1.3.1.o`、`libSystem`、`libgcc_s.1`、`libstdc++.6`、UIKit、Foundation 和 Security 含 ARMv6 切片。该 SDK 不含 libc++，自带的 libstdc++ 也缺少现代 C++ 异常接口。可以在本机构建一份供 `BclAbi` 使用的 C++ 静态库。它使用 [LLVM 4.0.1](https://releases.llvm.org/4.0.1/) 的 libc++ 和 libc++abi 源码，以及设备 SDK 里的 ARM `unwind.h` 和 `libgcc_s.1`。该目标使用 SjLj 异常处理。

将 `cxx` 和 `abi` 分别设为解包后的 `libcxx-4.0.1.src` 和 `libcxxabi-4.0.1.src` 绝对路径。沿用上面构建的 `ios40` 外部包和独立的 Command Line Tools 10.13 目录 `tc`。测试环境使用 Apple Clang 21 和 ld64-305。无需安装旧 Xcode 或更改 `xcode-select`。

```sh
(
  set -e
  lib="$work/armv6-cxx.a"
  python3 -B evaluation/Apple/build_armv6_cxx.py --libcxx "$cxx" --libcxxabi "$abi" \
    --sysroot "$sysroot" --min-os 4.0 --out "$lib"
  export CFLAGS="-marm -mfpu=vfpv2" CXXFLAGS="-marm -mfpu=vfpv2"
  export OBJCFLAGS="$CFLAGS" OBJCXXFLAGS="$CXXFLAGS"
  export LDFLAGS="-mlinker-version=305 -fuse-ld=\"$tc/usr/bin/ld\" -nodefaultlibs -Wl,-dead_strip \"$lib\" -lgcc_s.1 -lSystem"
  check_legacy --external "$work/ios40" --sysroot "$sysroot" \
    --target armv6 --min-os 4.0 --libcxx "$cxx/include"
)
```

[构建脚本](build_armv6_cxx.py) 从 SDK 本身读取版本，检查两份系统库的 ARMv6 切片，并且只写入新的输出路径。生成的静态库只包含这个探针所需的部分实现，其他程序可能需要补充源文件。它不随工具或运行时包分发。修改最低系统版本时，须同步调整 PAL、C++ 和应用的部署目标并重新检查 SDK 中的 API。

在同一个 SDK 中也验证了 iPhone OS 3.0 部署目标。将上述 `build_pal`、`build_armv6_cxx.py` 和 `check_legacy` 的 `--min-os` 一同改为 `3.0`，PAL 目录与静态库使用新路径。保留原始 SDK 路径，最终镜像的 `LC_VERSION_MIN_IPHONEOS` 应分别报告版本 3.0 和 SDK 4.0。该组合使用 `crt1.o`，4.0 组合使用 `crt1.3.1.o`。

### 运行边界

- 上述命令通过了 UIKit 应用链接和未签名 IPA 检查。另一次使用 Command Line Tools 10.13 的 libc++ 头文件和相同来源的静态库，保留了部署目标为 4.0 的标准应用。该应用在 [touchHLE 0.3.0](https://github.com/touchHLE/touchHLE/releases/tag/v0.3.0) 中启动后，在静态初始化阶段遇到未解析的 `__stack_chk_guard`。单独提供栈保护的宿主在多线程 GC 初始化中还会遇到 `pthread_main_np` 或 `pthread_setcancelstate`。这三个符号都存在于设备 SDK 的 `libSystem`。
- 另在本地诊断宿主中使用同一份 `BclAbi.dll`，以生成的 `__managed__Main` 进入托管代码。对最低部署版本 3.0 和 4.0 分别编译宿主，在两种 GC 模式下均得到 `abi ptr=4 long=4 nfloat=4 little=True`、`PASS BCL ABI` 和返回值 0。该宿主自行维护栈保护，注册根区，并使用单线程 BDWGC。测试构建将部分原子操作交给 GNU libatomic，避开模拟器[未实现的独占写指令](https://github.com/touchHLE/touchHLE/blob/8eb3418b3343bc1e3d1a330b55cb1d708a015721/src/cpu/dynarmic_wrapper/lib.cpp#L115-L140)。这些设置只用于独立实验。
- touchHLE 模拟部分系统接口。这轮实验没有启动 Apple 操作系统，也没有走设备签名、安装和 UIKit 生命周期。下节单独记录标准 UIKit 应用在 iPad 上的运行结果。

## 旧 iOS 的托管 BCL 测试

[LegacyBcl](LegacyBcl/Program.cs) 从 UIKit 控制台进入真实的 .NET 代码。它和下节已经在 iPad 上跑过的 `BclAbi` 是两个应用。这里的三份新 IPA 只完成了编译、链接、打包和静态检查，尚未在 iPad mini 4 的 iOS 10 上运行。

[本轮校验记录](LegacyBclResults.json)按配置列出七次设备打包，五个独立的模拟器构建，五个 Mac 构建以及原生摘要和收包检查。设备条目中的 `expectedGroupsWithIPv6` 是验收预期。所有设备条目的 `signed` 和 `ran` 均为 false。设备程序为区分图标和签名使用不同的程序集名称，不能按模拟器程序的哈希认定已实机运行。

| 应用 | 最低 iOS / SDK | 完整通过时的预期计数 | 本轮检查 |
| --- | --- | --- | --- |
| `BclARM64` | 7.0 / 9.3 | 18 OK，0 FAIL，2 SKIP | ARM64，LP64，单切片未签名 IPA |
| `BclARMv7` | 7.0 / 9.3 | 18 OK，0 FAIL，2 SKIP | ARMv7，ILP32，包含 Thumb 初始化检查 |
| `BclARMv6` | 4.0 / 4.0 | 12 OK，0 FAIL，3 SKIP | ARMv6，ILP32，pthread 线程存储，无 Socket |

三包共测数字、GUID、安全随机数、日期和时钟、集合与 JSON、GZip、进程自身与受限 API、反射、文件读写和异常、复制覆盖、异步读写、线程与同步、内存映射。ARMv7 和 ARM64 另测 [localhost 解析、TCP、IPv4 和 IPv6 UDP、明文 HTTP 及回环接口](LegacyBcl/Network.cs)。无 IPv6 时多跳过一组并少通过一组。只使用本机回环。精简包按不变区域性导出，单列跳过文化数据、其他密码运算及证书和 TLS。

复用前文的 `build_pal`、`check_legacy`、`tc`、`cxx` 和 `$work/armv6-cxx.a`。将 `sdk4`、`sdk9` 分别指向 iPhoneOS 4.0 和 9.3 的设备 SDK，执行以下 Bash 命令。保存路径必须不存在。脚本对照输入 DLL 哈希、实际导入、目标及最低版本、应用内文件和 IPA 内容后才保存。

```bash
(
  set -e
  export CFLAGS="-Werror=unguarded-availability"
  export CXXFLAGS="$CFLAGS" OBJCFLAGS="$CFLAGS" OBJCXXFLAGS="$CFLAGS"
  for arch in arm64 armv7; do
    if [ "$arch" = armv7 ]; then
      rid=ios-arm
      export LDFLAGS="-mlinker-version=305 -fuse-ld=\"$tc/usr/bin/ld\" -Wl,-sdk_version,9.3"
    else
      rid=ios-arm64
      unset LDFLAGS
    fi
    build_pal --with-io --target "$rid" --sysroot "$sdk9" --min-os 7.0 --out "$work/io-$arch"
    check_legacy --legacy-bcl --target "$arch" --external "$work/io-$arch" --sysroot "$sdk9" \
      --libcxx "$tc/usr/include/c++/v1" --min-os 7.0 --save-ipa "$work/$arch.ipa"
  done
  export CFLAGS="-Werror=unguarded-availability -marm -mfpu=vfpv2"
  export CXXFLAGS="$CFLAGS" OBJCFLAGS="$CFLAGS" OBJCXXFLAGS="$CFLAGS"
  ldflags="-mlinker-version=305 -fuse-ld=\"$tc/usr/bin/ld\" -nodefaultlibs"
  export LDFLAGS="$ldflags -lgcc_s.1 -lSystem"
  build_pal --with-io --target ios-armv6 --sysroot "$sdk4" --min-os 4.0 --out "$work/io-armv6"
  export LDFLAGS="$ldflags -Wl,-dead_strip \"$work/armv6-cxx.a\" -lgcc_s.1 -lSystem"
  check_legacy --legacy-bcl --target armv6 --external "$work/io-armv6" --sysroot "$sdk4" \
    --libcxx "$cxx/include" --min-os 4.0 --save-ipa "$work/armv6.ipa"
)
```

用匹配的开发签名分别安装，保留独立的应用 ID 和单切片。建议按 ARM64、ARMv7、ARMv6 的顺序运行。记录 RID、位宽、末行计数和顶部 `Exit code`。通过要求各组符合预期且退出码为 0。出现失败时拍下 `FAIL` 和错误文字。卡住时先记录最后一条 `RUN`，重启后查看顶部的 `Previous run ended at`。应用把上次非空的 `Documents/LegacyBcl.log` 复制到 `Documents/LegacyBcl.previous.log` 再写新记录。日志读写失败会单独报错。只点击图标一次不能当作两种 GC 均通过。

相同测试逻辑还在 iOS 27.2 的 iPad mini 第六代 arm64 模拟器上以独立应用运行。两种 GC 下基础版均通过 12 组，网络版均通过 18 组，核对了日志、上次运行提示及退出状态。macOS 10.9 x64 目标的网络版在 Rosetta 下两种 GC 输出也与 CoreCLR 一致。上述对照均不能替代旧 iOS 实机结果。

### 加测系统密码运算

在新的输出目录重复上述命令，给两处 `build_pal --with-io` 都加上 `--with-crypto`，并给两处 `check_legacy --legacy-bcl` 加上 `--legacy-crypto`。应用 ID 与各自基础版相同，测试时每种架构选择一版。ARMv6 增加 SHA-256 和 HMAC，包括快照、状态复制和短缓冲区，预期为 14 OK、0 FAIL、3 SKIP。ARMv7 与 ARM64 另加 PBKDF2 和 AES-CBC 已知答案、解密与填充，预期为 22 OK、0 FAIL、2 SKIP。仍跳过 X.509 和 TLS。回环网卡统计与 TCP、UDP 分组独立判定。

如果已从应用容器取出日志，可用[日志检查脚本](check_legacy_log.py)逐行校验目标、组名、顺序、允许的跳过项和本轮计数。另行核对退出状态和设备记录，日志文件本身无法证明设备型号、系统版本或 GC。基础版去掉 `--crypto` 参数。

```sh
python3 -B evaluation/Apple/check_legacy_log.py --rid ios-arm64 --crypto extended arm64.log
python3 -B evaluation/Apple/check_legacy_log.py --rid ios-arm --crypto extended armv7.log
python3 -B evaluation/Apple/check_legacy_log.py --rid ios-armv6 --crypto basic armv6.log
```

Mac arm64 和 iOS 27.2 arm64 模拟器两种 GC 分别通过 14 组和 22 组。Mac 的逐行输出与 CoreCLR 一致。模拟器核对了控制台与容器日志，第二次启动还比对了上轮备份的每个字节。缺少组、重复组、目标错误、非预期跳过或缺少末行的日志会被拒绝。

### ARMv6 网络测试

保留原有 ARMv6 基础测试配置。若 iPhoneOS 4.0 的 `--minimal --with-io` 构建记录显示 `WIND_HAVE_RFC2292` 和 `WIND_HAVE_LEGACY_INTERFACES` 均成功，在 ARMv6 的 `check_legacy` 命令加上 `--legacy-network` 即可加测六组回环网络。该开关也允许选择 `--no-legacy-network` 单独检查基础功能。新旧精简包不能混用，缺少网络入口时导出失败。iOS 3.2 的基础 I/O 路径不启用旧收包适配。

含 `--legacy-crypto` 的 ARMv6 网络版预期为 20 OK、0 FAIL、2 SKIP。无 IPv6 时为 19 OK、0 FAIL、3 SKIP。判读时可用 `python3 -B evaluation/Apple/check_legacy_log.py --rid ios-armv6 --network --crypto basic armv6.log`。它与基础 ARMv6 版共用应用 ID，按需选用。SDK 4.0、最低版本 4.0 的未签名 IPA 已验证，实际 iOS 10 设备运行待测。

在 Mac arm64 和 iPad 模拟器的旧收包对照包上，20 组在两种 GC 下均通过。macOS 10.9 的 x64 网络与密码扩展版在 Rosetta 下两种 GC 各通过 22 组，i386 只完成链接及 ABI 核对。十份模拟器日志另经脚本逐行复核。

### 设备内 HTTPS 回环

[LegacyHttps](LegacyHttps/Program.cs) 单独检查 `HttpClient` 和可选的 `--portable-http`。使用 [原生服务端](LegacyHttps/Server.c) 在本进程中生成一次性 P-256 根和服务器身份。只在应用的临时目录写入公开根 PEM，首个请求前用 `DN2CPP_HTTP_CAINFO` 指定它，测试结束后删除。私钥保留在内存中。应用无需联网或更改系统信任库。

服务端只在 `127.0.0.1` 的动态端口接受连接。先用 `localhost` 检查 TLS 1.2、HTTP/1.1、请求路径、状态码和正文，再用相同端口及证书检查 `127.0.0.1` 的名称错误。第二次必须在服务端握手阶段收到致命告警，客户端也必须明确报告名称不匹配。连接超时和没有收到报文都不足以通过。

使用[旧 iOS 构建命令](#旧-ios-的托管-bcl-测试)，将两处 `--legacy-bcl` 替换为 `--legacy-https`，使用新的 `--save-ipa` 路径。沿用各自的 SDK、链接器和部署版本，选择带网络支持的精简 I/O 包。本次使用的三份外部包也含 CommonCrypto。无需附加 `--legacy-network` 或 `--legacy-crypto`。三个应用分别显示为 WebARM64、WebARMv7 和 WebARMv6。签名后从图标启动，保持前台，核对目标、位宽、系统版本、以下三行和退出码 0。

```text
PASS HTTPS localhost TLS 1.2 HTTP/1.1, requests=1
PASS HTTPS 127.0.0.1 name mismatch, requests=0
PASS Legacy HTTPS
```

在 Mac 上可使用相同的托管和原生输入。以下命令中的 `minimal` 指向匹配的 osx-arm64 精简包。

```sh
probe="$PWD/evaluation/Apple/LegacyHttps"
dotnet build "$probe" -c Release -m:1 --artifacts-path "$work/https-obj" -o "$work/https-il"
"$tool" "$work/https-il/LegacyHttps.dll" --platform macos --abi osx-arm64 \
  --external-runtime-pack "$minimal" --invariant-globalization true --tls-provider system \
  --portable-http --apple-native "$probe/Server.c" -o "$work/https-project"
cmake -S "$work/https-project" -B "$work/https-build" -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_PROJECT_WindApplication_INCLUDE="$probe/TestServer.cmake" -DCMAKE_EXPORT_COMPILE_COMMANDS=ON
cmake --build "$work/https-build" --target app --parallel 2
for mode in 0 1; do
  DN2CPP_GC_INCREMENTAL="$mode" DN2CPP_GC_STATS=1 "$work/https-build/bin/LegacyHttps"
done
```

[测试专用的 CMake 配置](LegacyHttps/TestServer.cmake)让 curl、Mbed TLS 和服务端在同一进程内使用一致的 pthread 配置。构建设备包时逐个核对实际编译命令和三份静态库。此项没有检查托管 `SslStream`、系统证书链或钥匙串，也没有改变普通应用的编译配置。

[验证记录](LegacyHttps/Results.json)包含 Mac arm64、Rosetta 各 6 次和两个 iPad 模拟器各 13 次独立启动的结果。i386 只完成链接和 ABI 检查。三份旧 iOS 设备包均未签名，尚待真机运行。

### 从图标运行官方用例

可在上述自测之外单独安装 [LegacyOfficial](LegacyOfficial/Program.cs)。它复用 [230 项不变区域性清单](../ApplePal/README.md#精简包的官方用例)及原版运行器。先在 Mac 上用相同输入准备两份 CoreCLR 对照，再为三种架构分别生成未签名 IPA。仍使用上文的 SDK、链接器和带 `--with-io --with-crypto` 的对应外部包。

```bash
(
  set -e
  prepared="$work/official-input"
  python3 -B evaluation/ApplePal/check_official.py --source "$SOURCE" --packages "$PACKAGES" \
    --invariant --prepare-only --results "$prepared"
  export CFLAGS="-Werror=unguarded-availability"
  export CXXFLAGS="$CFLAGS" OBJCFLAGS="$CFLAGS" OBJCXXFLAGS="$CFLAGS"
  for arch in arm64 armv7; do
    if [ "$arch" = armv7 ]; then
      export LDFLAGS="-mlinker-version=305 -fuse-ld=\"$tc/usr/bin/ld\" -Wl,-sdk_version,9.3"
    else
      unset LDFLAGS
    fi
    check_legacy --legacy-official "$prepared" --target "$arch" --external "$work/io-$arch" \
      --sysroot "$sdk9" --libcxx "$tc/usr/include/c++/v1" --min-os 7.0 --save-ipa "$work/test-$arch.ipa"
  done
  export CFLAGS="-Werror=unguarded-availability -marm -mfpu=vfpv2"
  export CXXFLAGS="$CFLAGS" OBJCFLAGS="$CFLAGS" OBJCXXFLAGS="$CFLAGS"
  ldflags="-mlinker-version=305 -fuse-ld=\"$tc/usr/bin/ld\" -nodefaultlibs"
  export LDFLAGS="$ldflags -Wl,-dead_strip \"$work/armv6-cxx.a\" -lgcc_s.1 -lSystem"
  check_legacy --legacy-official "$prepared" --target armv6 --external "$work/io-armv6" \
    --sysroot "$sdk4" --libcxx "$cxx/include" --min-os 4.0 --save-ipa "$work/test-armv6.ipa"
)
```

三份应用在设备上分别显示为 `TestARM64`、`TestARMv7` 和 `TestARMv6`，共用同一份入口 DLL。iOS 点图标启动不会传入 xUnit 的命令行参数。入口显式调用 `SingleFileTestRunner.Main` 并传入 `-parallel none -xml` 和容器内路径，保持与基准相同的调度方式。只给测试入口关闭 XML 的默认网络解析，按本地文件流读取结果。原生验证使用 Release 配置和 C/C++ 的 `-O0 -DNDEBUG`。

通过时屏幕顶部是 `Exit code 0`，末尾有 `PASS <RID> BCL 230/230 verified`。只看退出码可能漏掉零项或跳过。入口核对本次 XML 的汇总、每项状态和排序后的名称摘要，任何差异均返回非零。再次启动会先把已有的 `Documents/LegacyOfficial.xml` 移至 `Documents/LegacyOfficial.previous.xml`。这些文件位于应用沙箱内。记录设备版本、目标、屏幕结果和实际启动方式。

[本轮官方用例记录](LegacyOfficialResults.json)保留设备包、入口、运行器、原生映像和 XML 摘要。三份未签名设备包的入口和运行器均与 Mac arm64、iPad mini 第六代 arm64 模拟器的托管输入逐字节一致。ARMv7 的 11 个初始化指针均保留 Thumb 位。尚未在旧 iOS 上启动这些新应用。

| 目标 | 最低版本 / SDK | 本轮验证 |
| --- | --- | --- |
| macOS arm64 | 14.0 / 27.3 | macOS 27.2，两种 GC 各 230 项通过 |
| macOS x86_64 | 10.9 / 10.13 | macOS 27.2 Rosetta，两种 GC 各 230 项通过 |
| macOS i386 | 10.9 / 10.13 | 编译、链接、部署版本与 ABI 检查 |
| iPad 模拟器 arm64 | 15.0 / 27.3 | iOS 27.2，两种 GC 及无附加环境变量启动各 230 项通过 |
| iPad 模拟器 x86_64 | 15.0 / 27.3 | iOS 26.5 转译运行，两种 GC 及无附加环境变量启动各 230 项通过 |
| iOS ARM64、ARMv7 | 7.0 / 9.3 | 编译、链接、ABI 与 IPA 校验，未签名 |
| iOS ARMv6 | 4.0 / 4.0 | 编译、链接、ABI 与 IPA 校验，未签名 |

x86 系列由相同源码单独构建，保留了独立的输入摘要。各运行目标均与 CoreCLR 的 230 个名称一致，无失败、错误或跳过。两个模拟器还逐字节核对了上一轮 XML。独立检查向同一入口的判定函数送入 10 组异常结果，包括零项、少项、重名替换、错误计数和跳过，均被拒绝。

### 一个应用检查两组结果

要在 iOS 10 上验证 BCL，可先只装 ARM64，再按需用另两份单切片对照。每种架构只需安装一个[合包测试](LegacyBcl/Suite.cs)。应用先运行带网络与密码的自测，再用同一进程运行 230 项官方用例。三个单切片有不同的应用 ID，可单独安装。两个原有入口继续用于分别冷启动、排查原生崩溃或卡住的位置。

用本分支的 `check_official.py --invariant --prepare-only` 在空目录重新准备输入，旧版入口没有供合包调用的 `LegacyOfficial.Run`。沿用[独立官方包的构建命令](#从图标运行官方用例)，两处 `--legacy-official "$prepared"` 改为 `--legacy-suite "$prepared"`，另选新的 `--save-ipa` 输出路径。ARMv6 必须有新版收包支持。三者都使用 `--minimal --with-io --with-crypto` 的外部包和 `--portable-http`。导出前对照 CoreCLR 基线、入口和依赖摘要，导出后逐个核实托管输入。映射测试临时目录以稳定 PDB 路径，不更改产品默认设置。

| 图标 | RID | 最低 iOS / SDK | 自测通过 / 失败 / 跳过 | 官方通过 |
| --- | --- | --- | --- | --- |
| RunARM64 | ios-arm64 | 7.0 / 9.3 | 22 / 0 / 2 | 230 / 230 |
| RunARMv7 | ios-arm | 7.0 / 9.3 | 22 / 0 / 2 | 230 / 230 |
| RunARMv6 | ios-armv6 | 4.0 / 4.0 | 20 / 0 / 2 | 230 / 230 |

无 IPv6 时少通过一组、多跳过一组。两个固定跳过项是命名文化数据及 X509/TLS。ARMv6 的 iOS 4 配置没有编入 AES-CBC 与 PBKDF2。网络只在本机回环。不会安装系统根或修改信任设置。

用匹配的开发签名安装，点图标启动，测试结束前保持前台并避免锁屏。核对本次退出状态和屏幕末尾的系统版本、`SELF PASS` 计数、`OFFICIAL PASS 230/230 verified` 和 `OVERALL PASS` 对应的 RID 及位宽。退出成功时控制台输出 `[WindAOT] Main returned 0`。部分系统还会在导航栏显示 `Exit code 0`。从后台恢复仍是同一次运行，需先结束进程再点图标才能复测。即使自测出现托管异常，仍会尝试官方用例，总判定保持失败。若发生原生崩溃，记录最后一条 `RUN`。如果在托管入口之前退出，磁盘上可能只有旧结果。

应用的 Documents 中保留本轮 `LegacyBcl.log`、`LegacyOfficial.xml` 和 `LegacyRun.log`，以及可用时的 `.previous` 备份。最后一份日志记录启动阶段及前两份文件的摘要。复制三份本轮原始文件后，在仓库根目录运行下列命令，校验组别、跳过原因、XML 每项名称、文件摘要和合并判定。需保留仓库内的 ApplePal 清单和校验模块。其他部署版本按编译时配置显式传 `--crypto basic`（低于 iOS 5）或 `--crypto extended`。

```sh
python3 -B evaluation/Apple/check_legacy_log.py --suite --rid ios-arm64 "$results/RunARM64"
python3 -B evaluation/Apple/check_legacy_log.py --suite --rid ios-arm "$results/RunARMv7"
python3 -B evaluation/Apple/check_legacy_log.py --suite --rid ios-armv6 "$results/RunARMv6"
```

[逐目标验证记录](LegacySuiteResults.json)列出自测、官方运行器和三个未签名设备包的摘要，尚无本轮 iOS 10 实机成绩。控制组使用相同的托管输入，为实际运行环境重新编译。图标上的 ARM 名称用于识别输入配置，比较时以进程输出的 RID 和位宽为准。

| 运行目标 | 输入 | 结果 |
| --- | --- | --- |
| macOS 27.2 arm64 | 三份 | 每份两种 GC 通过 |
| macOS 27.2 Rosetta，10.9 部署目标 | RunARMv7 | 两种 GC 通过 |
| iPad mini 第六代模拟器，iOS 27.2 arm64 | RunARM64、RunARMv6 | 每份两种 GC 及一次不附加环境变量的启动通过 |
| 同型号模拟器，iOS 26.5 x86_64 | RunARMv7 | 两种 GC 及一次不附加环境变量的启动通过 |
| macOS i386，10.9 部署目标 | RunARMv7 | 编译、链接及 ABI 检查，未运行 |

17 次原生启动均达到上表自测计数，官方用例每次 230 项逐项匹配，无跳过。模拟器均核对本轮三个文件和上轮备份。Mac 另用 `/usr/bin/time -l` 对四个原生程序的两种 GC 各冷启动三次，24 次均通过。最高常驻内存约为 161.1 MiB。这个数不能预测旧设备的内存上限。

官方 `TranslateVeryLongExpression` 会创建一千万个字符的字符串。如果停在 `RUN OFFICIAL 230` 后应用退出，应保留本轮阶段记录，检查系统终止原因，再用[独立官方包](#从图标运行官方用例)冷启动区分。若只是网卡组失败，还要区分接口枚举、路由和统计权限与 TCP、UDP 收发。不能把中断、缺失结果或旧备份算作通过。

## iPad mini 4 真机验证

2027 年 1 月 2 日，在一台 iPad mini 4（`iPad5,1`，iOS 10.0.2，14A456）上分别安装三份开发签名的单切片应用。三份应用都使用 [a9792c1a](https://github.com/YingFengTingYu/WindAOT/commit/a9792c1a18cae317580902992a0cc7217f1d5b80) 的同一份 `net11.0` [BclAbi](../BclAbi/Program.cs) 输入、原始 UIKit 控制台入口、各自的 portable CoreLib 和匹配的基础 PAL。通过 `--apple-native` 加入的本地观察代码从进程主映像读取 CPU 类型和子类型，将日志保存到应用的 Documents 目录。

| 切片与 RID | CPU / 子类型 | 指针 / C long / NFloat 字节 | 设备 SDK | 最低 iOS | 链接器 | 停顿式 GC | 增量 GC |
| --- | --- | --- | --- | --- | --- | --- | --- |
| ARMv6 `ios-armv6` | 12 / 6 | 4 / 4 / 4 | 4.0 | 4.0 | ld64-305 | 通过 | 通过 |
| ARMv7 `ios-arm` | 12 / 9 | 4 / 4 / 4 | 9.3 | 7.0 | ld64-305 | 通过 | 通过 |
| ARM64 `ios-arm64` | 16777228 / 0 | 8 / 8 / 8 | 9.3 | 7.0 | ld-27200 | 通过 | 通过 |

每个切片分别以 `DN2CPP_GC_INCREMENTAL=0` 和 `1` 冷启动，按运行时日志核对实际 GC 模式。六次均输出 `PASS BCL ABI` 和 `[WindAOT] Main returned 0`。全部保留原始断言，覆盖宽度、布局、端序、`UInt128`、`Vector128` 和字符处理。

ARMv7 首版使用 Xcode 27.3 自带的 ld-27200。应用能完成签名和安装，但两次启动都在首个初始化函数 `_observe + 4` 收到 `SIGILL`，此时 `CPSR.T=0`。目标文件标记了 12 个 Thumb 初始化函数，链接后对应指针的最低位全部为 0。保留原目标文件和 iPhoneOS 9.3 SDK，仅改用与 Apple LLVM 9.0.0 配套的 ld64-305 重链，12 个指针的最低位均为 1，随后两次冷启动通过。独立 C 程序也能复现，普通 ARM 指令的对照在两套链接器下都正确。详见[检查和重建方法](#armv7-初始化指针)。

用于签名的三个输入均采用 .NET 11.0.1 源码构建的 PAL。ARMv6 使用 `--minimal` 和前述独立 C++ 库，ARMv7 和 ARM64 共用 `--minimal --with-io` 构建的外部包。托管输入 `BclAbi.dll` 的 SHA-256 为 `6a69fae0b46d379292f22fb55e58597199e2c42d7121cb923c27bc9e2adcb07f`。

ARMv7 编译仍有 7 条 `-Watomic-alignment` 性能警告，涉及按 4 字节对齐的 64 位原子操作。上述启动和 ABI 测试没有衡量这些操作的性能。

实测范围限于这台有越狱历史的 ARM64 设备及其 iOS 10.0.2 系统，本次使用普通开发签名安装。表中最低版本均为各应用的部署配置。尚未在原生 ARMv6、ARMv7 处理器或 iOS 4.0、7.0 上实跑，也未做 GC 压力测试。

### 在 Mac 上复核链接结果

使用同一份托管输入和观察代码，[加入链接器检查的 1d9929a6](https://github.com/YingFengTingYu/WindAOT/commit/1d9929a62fa416a633cf08e5ce88d2ee32b2b784) 重建了三个未签名 IPA。逐项比对解压内容，均与各自送签前的输入一致。比较不包含 ZIP 时间戳或重签名产生的数据。

随后固定到 [ff4f85c3 的反射运行时](https://github.com/YingFengTingYu/WindAOT/commit/ff4f85c3d806a9c21cc5abcd5a1735788f96668a)，对比该提交与[合入链接器检查的 263f29b3](https://github.com/YingFengTingYu/WindAOT/commit/263f29b30d8df6e0e0cbd1a7bdfbb9391e7c5153)。三份 IPA 共 105 个条目逐项一致，ARMv7 的 12 个初始化指针均与链接映射中的 Thumb 函数匹配。与较早的真机输入相比，新运行时的 ARMv6、ARMv7 主程序字节发生变化，ARM64 保持一致。这轮仅在 Mac 上编译、链接和验包，未重新上机。

## 线程存储

[Clang 的 Darwin 目标](https://github.com/llvm/llvm-project/blob/main/clang/lib/Basic/Targets/OSTargets.h) 按系统、架构和设备类型分别决定是否支持原生线程局部变量。CMake 使用实际选定的 CPU、部署版本和 SDK 编译、链接一个 `thread_local` 探针。支持时沿用编译器提供的存储。缺少支持时，自带 GC 选择 pthread 接口，运行时与生成的标量 `[ThreadStatic]` 共用[每个映像一个 pthread 键的实现](../../runtime/core/dn2cpp_thread_local.h)。

每个线程的存储独立。退出时先按逆序析构有清理逻辑的对象，期间保留标量槽，便于外部线程注销和释放固定根。包含托管引用的 `[ThreadStatic]` 仍保存在由 GC 扫描的块中。Apple 动态库首次进入托管代码前保持对映像的引用，避免宿主关闭句柄后仍有线程引用已卸载的析构函数。

在支持原生线程存储的 Mac 上，可用以下命令单独覆盖 pthread 路径。`modern` 指向包含本机 RID 的现代锁定包。库宿主会反复从新建的原生线程进入托管代码，检查 GC 后的标量与托管对象，随后验证线程退出后的隔离性。

```sh
python3 -B evaluation/Apple/check.py --tool "$tool" --pack "$modern" \
  --rid osx-arm64 --run --libraries --pthread-tls
```

## 本轮记录

首先使用固定的 .NET 11.0.1 源码、各目标自建的 portable CoreLib 和 `--minimal` 生成外部包。除另行注明的 4.0 设备 SDK 外，iOS 测试使用 iPhoneOS 9.3 SDK，另指定兼容的 C++11 头文件。macOS 使用 SDK 27.3，另外使用 SDK 10.13 交叉链接 i386。编译器为 Apple Clang 21。

| CPU 与最低系统 | 编译和归档 | 最终链接 | 实际执行 |
| --- | --- | --- | --- |
| ARMv6，iPhone OS 3.0，SDK 4.0 | 通过 | UIKit 应用、未签名 IPA 和原生宿主通过 | touchHLE 独立诊断宿主双 GC 通过，未执行标准应用 |
| ARMv6，iOS 4.0，SDK 4.0 | 123 个对象通过 | UIKit 应用、未签名 IPA 和原生宿主通过 | touchHLE 仅诊断宿主通过，标准 UIKit 应用在 [iPad](#ipad-mini-4-真机验证) 上双 GC 通过 |
| ARMv6，iOS 4.2 | 123 个对象通过，无未解析的原子辅助函数 | SDK 9.3 缺少 ARMv6 系统库，完整应用未链接 | 未运行 |
| i386，macOS 10.9 | 124 个对象通过 | SDK 10.13 和 ld64-305 链接宿主、八个 CLI 通过 | Mojave 10.14.6 模拟环境，两种 GC 均通过 |
| x64，macOS 10.9 | 136 个对象通过 | SDK 10.13 和 ld64-305 链接宿主、三个 CLI 通过 | Mojave 10.14.6 模拟环境和 macOS 27.2 Rosetta，两种 GC 均通过 |
| ARMv7，iOS 7.0 | 通过 | UIKit 应用和未签名 IPA 通过 | [iPad，iOS 10.0.2](#ipad-mini-4-真机验证)，ld64-305 重链后双 GC 通过 |
| ARM64，iOS 7.0 | 通过 | UIKit 应用和未签名 IPA 通过 | [iPad，iOS 10.0.2](#ipad-mini-4-真机验证)，双 GC 通过 |
| ARM64，macOS 12.0 | 169 个对象通过 | 仅用导出的 `.a` 和 `.rsp` 链接通过 | macOS 27.2 上原生宿主，两种 GC 均通过 |

还用 `--minimal --with-io` 重建了五种 PAL，包含系统架构查询、环境变量、字符串格式化和目录查询。macOS i386、x64、ARM64 和 iOS ARMv7、ARM64 逐个通过 `-force_load` 全成员链接和 `-Wl,-fatal_warnings` 检查。核对后两者的导入表，均未引用 `fork`、`execve`、`openat`、`mkdirat` 或 `unlinkat`。两种 iOS 架构另用该包完成了 `BclAbi` 的应用链接和未签名 IPA 检查。macOS ARM64 以部署版本 12.0 生成的 `BclAbi` 在主机的两种 GC 下均返回 0。

### macOS i386 实跑

在 Apple 芯片上通过社区项目 [Virtual Intel Mac 2.3.3](https://github.com/nfzerox/VirtualIntelMacOnAppleSilicon/releases/tag/2.3.3) 模拟 1 个 Intel CPU、4 GiB 内存。用 Apple 签名的安装包和该项目的安装器建立 macOS Mojave 10.14.6（18G103）测试机。关闭网络和共享目录，通过只读光盘传入产物。客机 `uname -mp` 返回 `x86_64 i386`。在客机中核对 SHA-256 和 `file` 的架构后，i386 共执行 19 次，x64 共执行 9 次，全部得到预期返回值。每种架构包含一次原生 C++ 对照。下表为 i386 的结果。

| 程序 | 验证内容 | 结果 |
| --- | --- | --- |
| 原生 C++11 对照 | 指针宽度为 4，运算结果为 42 | 返回 0 |
| [静态库宿主](NativeHost.cpp) | `--minimal`，打印 `PASS Apple native library` | 两种 GC 均返回 0 |
| [BclAbi](../BclAbi/Program.cs) | `--minimal --with-io`，小端序，指针、C long 和 NFloat 均为 4 字节 | 两种 GC 均返回 0 |
| [SharedThreadStatics](../SharedThreadStatics/Program.cs) | 同一外部包，检查泛型和线程局部数据 | 两种 GC 均返回 0 |
| [RuntimePlatform](../RuntimePlatform/Program.cs) | 直接与反射读取进程、系统架构及指针宽度 | 两种 GC 均返回 0，进程 X86、系统 X64、RID `osx-x86` |
| [GenericReflectionCalls](../GenericReflectionCalls/Program.cs) | 使用项目的运行时指令，七项泛型反射检查通过 | 两种 GC 均返回 100 |
| [MappedFilePortable](../MappedFilePortable/Program.cs) | 映射视图可见性和写回 | 两种 GC 均返回 0 |
| [AsyncFiles](../AsyncFiles/Program.cs) | 异步读写和文件清理 | 两种 GC 均返回 0 |
| [ArrayGcChecks](../ArrayGcChecks/Program.cs) | 92 项检查，65,536 个链接、4,096 个已存引用 | 两种 GC 均返回 0 |
| [TaskContracts](../TaskContracts/Program.cs) | 线程池、延续、取消、计时器和异步结果宽度 | 两种 GC 均返回 0 |

x64 对照使用上表的前五个程序，原生宿主也使用 `--minimal --with-io`。相同的 x64 文件在客机和 [Rosetta](https://support.apple.com/zh-cn/102527) 下均返回 0。`RuntimePlatform` 都报告 X64 进程和 `osx-x64`，系统架构在客机中为 X64，在 Rosetta 下为 Arm64。

这组结果仅覆盖该模拟环境。客机使用模拟器配套的启动和显示组件，Intel 硬件与原生系统的签名策略未验证。10.9 是 Mach-O 记录的部署下限。Apple 恢复服务未授权下载 Mavericks，因此 10.9 未实跑。

### 既有外部 PAL

另用现有的历史 System.Native 与 minipal 归档进行设备构建。下表为这些外部实现的结果。

| 架构 | 最低系统 | 编译和链接 | 镜像与包 | 实际执行 |
| --- | --- | --- | --- | --- |
| ARMv7 | 7.0 | 通过 | `LC_VERSION_MIN_IPHONEOS`、pthread、IPA 完整性通过 | 未运行 |
| ARM64 | 7.0 | 通过 | 同上，另验证 Mach-O 检查能拒绝把该镜像当作模拟器程序 | 未运行 |
| ARMv7 | 9.0 | 通过 | 原生线程存储、IPA 完整性通过 | 未运行 |

另在 macOS ARM64 上选择 pthread 存储执行仓库的 [SharedThreadStatics](../SharedThreadStatics/Program.cs)，两种 GC 模式均通过。此项检查了泛型共享、静态初始化、线程本地标量、托管引用和 GC 后的值。它不能代替在旧版 iOS 上运行。

## tvOS 9 和 watchOS 2

准备 Xcode 7.3.1 的四个独立 SDK，保留其目录结构和符号链接。用[历史 PAL 配方](../../tools/Bcl/Apple/README.md#watchos-2-设备与历史模拟器)分别生成四个外部包。以下示例使用新版 Clang、Apple Command Line Tools 10.13 的 libc++ 头文件和老 SDK 的系统库。令 `legacy` 指向四个 SDK 的父目录，`tc` 指向上述 Command Line Tools 根目录，`tool` 指向构建好的 WindAOT。

```sh
(
  export CXXFLAGS="-nostdinc++ -isystem \"$tc/usr/include/c++/v1\""
  export CMAKE_BUILD_PARALLEL_LEVEL=1
  probe() {
    python3 -B evaluation/Apple/check_probe.py --tool "$tool" --rid "$1" \
      --sysroot "$legacy/$2.sdk" --sdk "$3" --min-os "$4" --invariant \
      --external "$PWD/artifacts/pal-$5"
  }
  probe tvos-arm64 AppleTVOS9.2 9.2 9.0 tv-arm64
  probe tvossimulator-x64 AppleTVSimulator9.2 9.2 9.0 tv-x64
  export LDFLAGS="-fuse-ld=\"$tc/usr/bin/ld\" -mlinker-version=305"
  probe watchos-armv7k WatchOS2.2 2.2 2.0 watch-armv7k
  for file in kernel pthread platform; do
    stub="$tc/SDKs/MacOSX10.13.sdk/usr/lib/system/libsystem_$file.tbd"
    export LDFLAGS="$LDFLAGS -Wl,-dylib_file,/usr/lib/system/libsystem_$file.dylib:\"$stub\""
  done
  probe watchossimulator-x86 WatchSimulator2.2 2.2 2.0 watch-i386
)
```

tvOS 使用当前链接器。只有 `SDKSettings.plist` 的老 SDK 可能导致新 Clang 把部署目标当作链接 SDK 版本。导出工程探测链接器是否支持 `-platform_version`，从所选 SDK 的元数据传入实际版本，再检查最终镜像。armv7k 和 i386 需要仍支持该 CPU 的链接器。i386 命令中 macOS 的三个桩仅满足 Apple 模拟器库对宿主符号的间接引用。

watchOS 2 的启动壳来自对应 SDK 的 WatchKit stub，托管入口、运行时、PAL 及资源在 `PlugIns/Probe.appex` 中。检查覆盖编译后的 storyboard、入口和扩展之间的标识符、各自的 CPU 与扩展的 Mach-O 最低版本、未配置签名身份的 IPA 内容。此处只检查编译与链接。实际部署早期 watchOS 还需配套 iOS 宿主、对应的描述文件和签名。
