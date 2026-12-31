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
