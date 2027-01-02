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

选择 `program` scheme 和与导出 ABI 一致的运行目的地。Ninja 产物在 `build/bin`，Xcode 产物按配置分目录。Bundle 内的资源在 macOS 的 `Contents/Resources` 或 iOS 应用根目录。iOS、tvOS、visionOS 和 watchOS 的真机应用提供 `ipa` 目标，运行 `cmake --build xcode --config Release --target ipa --parallel 2` 后在 `xcode/ipa/Release` 取包。设备安装需要正确的团队、签名与描述文件。未签名的 IPA 仅用于检查包结构。动态库与静态库由调用者负责应用生命周期和分发时签名。

静态库请使用 `bin` 对应配置下的完整 `.a` 和同名 `.rsp`。使用匹配的 SDK、架构和部署参数调用 `clang++`，在应用目标文件后追加 `path/libName.a @path/libName.rsp`。响应文件列出实际需要的系统库和 Framework。动态库的安装名使用 `@rpath`，宿主应按自身的应用布局配置运行路径。
