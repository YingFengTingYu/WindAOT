# WindAOT for macOS

将本地构建的归档解压到空目录，在该目录内运行以下命令。保留整个目录以及原始文件名。带有 `windaot.dll` 的托管版需要 .NET 11，原生版直接运行 `./windaot`。使用 Xcode 命令行工具、CMake 和 Ninja 构建原生示例。

```sh
shasum -a 256 -c SHA256SUMS
./windaot --version
arch=$(uname -m)
if [ "$arch" = x86_64 ]; then arch=x64; fi
./windaot example/Portability.dll --platform macos --target "$arch" --check --report check
./windaot example/Portability.dll --platform macos --target "$arch" -o project
cmake -S project -B build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build build --target app --parallel 2
./build/bin/Portability
```

工具优先使用随附的 `packs/`。原生薄工具的 `framework/` 仅包含主机 RID 的 CoreCLR 框架和对应的 NativeAOT 静态 PAL。无内置包的托管版可读取本地 NuGet 缓存中同一 RID 的两个 11.0.1 包。请通过 `--runtime-pack` 指向包含所需目标的已锁 BCL，或通过 `--external-runtime-pack` 选择可信的外部 BCL。转换期间不会自动下载目标包。

导出 iOS 时用 `--platform ios --abi device --target arm64` 选择设备，用 `--platform ios --abi simulator --target arm64` 或 `--target x64` 选择模拟器。可用 `--apple-sdk` 选择 SDK 版本，用 `--min-os` 指定部署目标。设备和模拟器需要各自的 BCL 与 PAL。使用原生平台 TFM 时还需要匹配的 .NET 工作负载。构建应用、工程资源和签名设置详见导出目录内的 `BUILD.md`。仅处理可信输入。
