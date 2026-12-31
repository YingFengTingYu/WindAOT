# 使用独立的 iPhoneOS SDK

普通 `net11.0` 输入可以使用工作负载未覆盖的设备 SDK。这里用 [BclAbi](../BclAbi/Program.cs) 验证历史 ABI 到最终 IPA 的路径。SDK、C++ 标准库头文件、原生 PAL 均由本地工具链提供。仓库不附带 Apple SDK、第三方历史二进制库或签名材料。

## 准备外部包

先按 [portable BCL 文档](../../tools/Bcl/README.md#apple-平台与-portable-bcl) 生成包含 `ios-arm` 和 `ios-arm64` 的源码包。锁定的 `ios-arm` 提供托管实现，启用程序实际调用的原生功能还需要同一 ABI 的 PAL。不要把高版本 ARM64 库留在旧目标中。

下例使用 Bash 或 zsh。`bundle` 指向上述源码包，`pal` 下的 `arm/` 和 `arm64/` 分别含对应版本的 `libSystem.Native.a` 和 `libaotminipal.a`。运行前按实际路径设置变量。脚本只替换新建暂存目录中的原生文件。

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

`sysroot` 是本机的 `iPhoneOS9.3.sdk` 绝对路径。若旧 SDK 没有所需的 libc++ 头文件，可以用 `--libcxx` 单独指定。链接仍使用所选 SDK 的库。新版本标头可能警告目标已超出其支持范围，链接成功不能证明运行时兼容性。

```sh
export CMAKE_BUILD_PARALLEL_LEVEL=1
headers="$(xcrun --sdk iphoneos --show-sdk-path)/usr/include/c++/v1"
python3 -B evaluation/Apple/check_legacy.py --tool "$tool" --external "$pack" \
  --sysroot "$sysroot" --libcxx "$headers" --target armv7 --min-os 9.0
```

[脚本](check_legacy.py) 从 SDK 元数据读取版本并显式传给 `--apple-sdk`，随后将 `-DCMAKE_OSX_SYSROOT="$sysroot"` 传给 Ninja 生成器。它检查外部包、指针宽度、UIKit 入口、CPU、设备平台、部署版本、实际链接的 SDK、Info.plist 及 IPA 内容。运行结束删除本次导出与编译目录。检查不触发签名、安装或设备启动。

如果只有 SDK 和编译器，可以单独检查两个 Objective-C 入口。下例对 ARMv6 生成目标文件，并检查 Mach-O 版本、CPU、入口和导入。该模式不需要 PAL，也不编译 C++ 运行时或链接应用。

```sh
python3 -B evaluation/Apple/check_legacy.py --hosts-only --sysroot "$sysroot" \
  --target armv6 --min-os 3.1
```

UIKit 控制台把两个阻塞读取器和托管入口分配给独立的 `NSThread`，通过主线程更新界面。部署版本早于 iOS 4 时直接把控制器的视图挂载到窗口上。使用 iPhoneOS 9.3 SDK 并启用 `-Werror=unguarded-availability`，ARMv6 的 iOS 2.0、3.1、4.2 两种入口均通过目标文件检查。缺少 ARMv6 的匹配 PAL 与链接库，尚未验证完整应用。

## 线程存储

[Clang 的 Darwin 目标](https://github.com/llvm/llvm-project/blob/main/clang/lib/Basic/Targets/OSTargets.h) 按系统、架构和设备类型分别决定是否支持原生线程局部变量。CMake 使用实际选定的 CPU、部署版本和 SDK 编译、链接一个 `thread_local` 探针。支持时沿用编译器提供的存储。缺少支持时，自带 GC 选择 pthread 接口，运行时与生成的标量 `[ThreadStatic]` 共用[每个映像一个 pthread 键的实现](../../runtime/core/dn2cpp_thread_local.h)。

每个线程的存储独立。退出时先按逆序析构有清理逻辑的对象，期间保留标量槽，便于外部线程注销和释放固定根。包含托管引用的 `[ThreadStatic]` 仍保存在由 GC 扫描的块中。Apple 动态库首次进入托管代码前保持对映像的引用，避免宿主关闭句柄后仍有线程引用已卸载的析构函数。

在支持原生线程存储的 Mac 上，可用以下命令单独覆盖 pthread 路径。`modern` 指向包含本机 RID 的现代锁定包。库宿主会反复从新建的原生线程进入托管代码，检查 GC 后的标量与托管对象，随后验证线程退出后的隔离性。

```sh
python3 -B evaluation/Apple/check.py --tool "$tool" --pack "$modern" \
  --rid osx-arm64 --run --libraries --pthread-tls
```

## 本轮记录

使用自建 portable CoreLib、外部历史 PAL、iPhoneOS 9.3 SDK 和 Apple Clang 21，C++11 头文件来自本机较新的 iPhoneOS SDK。以下均为设备切片。

| 架构 | 最低系统 | 编译和链接 | 镜像与包 | 实际执行 |
| --- | --- | --- | --- | --- |
| ARMv7 | 7.0 | 通过 | `LC_VERSION_MIN_IPHONEOS`、pthread、IPA 完整性通过 | 未运行 |
| ARM64 | 7.0 | 通过 | 同上，另验证模拟器拒绝该镜像 | 未运行 |
| ARMv7 | 9.0 | 通过 | 原生线程存储、IPA 完整性通过 | 未运行 |

另在 macOS ARM64 上选择 pthread 存储执行仓库的 [SharedThreadStatics](../SharedThreadStatics/Program.cs)，两种 GC 模式均通过。此项检查了泛型共享、静态初始化、线程本地标量、托管引用和 GC 后的值。它不能代替在旧版 iOS 上运行。
