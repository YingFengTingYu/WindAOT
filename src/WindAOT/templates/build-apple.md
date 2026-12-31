## Apple

本次导出固定为 `@ABI@`，最低系统 `@MIN_OS@`。使用安装了相应 SDK 的 Mac。选择另一套 Xcode 时，先设置 `DEVELOPER_DIR`，并使用新的构建目录。

```sh
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build build --target app --parallel 2
```

Xcode 工程由同一份 CMake 生成。使用 `--xcode-project` 导出时直接打开下方的工程。移动目录后请在新的构建目录重新配置。

```sh
cmake -S . -B xcode -G Xcode
open xcode/WindApplication.xcodeproj
cmake --build xcode --config Release --target app --parallel 2
```

选择 `program` scheme 和与导出 ABI 一致的运行目的地。Ninja 产物在 `build/bin`，Xcode 产物按配置分目录。Bundle 内的资源在 macOS 的 `Contents/Resources` 或 iOS 应用根目录。只有 iOS 真机的应用有 `ipa` 目标，运行 `cmake --build xcode --config Release --target ipa --parallel 2` 后在 `xcode/ipa/Release` 取包。设备安装需要正确的团队、签名与描述文件。未签名的 IPA 仅用于检查包结构。动态库与静态库由调用者负责应用生命周期和分发时签名。
