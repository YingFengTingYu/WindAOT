# Apple SDK 动态 Framework

应用可以通过项目中的 `NativeReference` 引用一个 Framework，也可以通过 `ProjectReference` 引用包含 Framework 的 .NET 绑定项目。例如，在应用或绑定项目的 `.csproj` 中声明以下依赖。

```xml
<ItemGroup>
  <NativeReference Include="Libraries/Origin.framework" Kind="Framework" />
  <NativeReference Include="Libraries/Relay.xcframework" Kind="Framework" />
</ItemGroup>
```

使用 `--apple-sdk-project` 导出时，macios 工作负载按平台、模拟器 ABI 和 CPU 选择 XCFramework 成员。WindAOT 再按 CPU 提取通用二进制切片，区分静态归档和动态库，并校验 Mach-O 平台、最低系统和应用标识。静态归档只参与链接。动态 Framework 必须同时在 SDK 的链接和嵌入列表中。

动态库在临时副本中重写安装名和已知的库间依赖。应用使用 `@rpath` 查找同包的 Framework。导出工程只含普通文件，编译时才创建 macOS 或 Mac Catalyst 版本目录的相对符号链接。构建先复制二进制和资源，在启用签名时先签各个 Framework，再签应用。设备默认不签名，生成的 IPA 只能用于检查产物。

| 平台 | 应用内目标路径 | 运行时搜索路径 |
| --- | --- | --- |
| macOS 和 Mac Catalyst | `Contents/Frameworks` | `@executable_path/../Frameworks` |
| iOS、tvOS 设备和模拟器 | `Frameworks` | `@executable_path/Frameworks` |

支持扁平的 Framework，macOS 和 Mac Catalyst 也支持单版本的 `Versions/Current` 布局。Catalyst 库的 `LSMinimumSystemVersion` 使用 macOS 版本，Mach-O 使用 Catalyst 版本。WindAOT 按选定 SDK 的 `VersionMap` 映射两者，再取较高要求。版本末尾省略的补丁号按零处理。Framework 应包含匹配的 FMWK 清单和可执行文件。依赖可以引用系统库或者随应用一起提供的 Framework。若供应方安装名需要增长，原生库应为修改预留足够的 Mach-O 头部空间，例如链接时使用 `-Wl,-headerpad_max_install_names`。导出不复制原签名、头文件和模块元数据。独立动态库、应用扩展、Framework 内嵌代码、非标准链接、多个实体版本及不能解析的其他动态依赖会报错。

## 复现

脚本会在临时目录编译多个平台的原生库，生成独立的 Objective-C 绑定项目及 SDK 应用。应用直接引用 Origin，并通过绑定项目引用 Relay 的 XCFramework。Relay 依赖 Origin，使用 `NSBundle` 读取自身的资源。托管入口分别测试 `__Internal`、`@rpath` 和由工作负载生成的 Objective-C 绑定。

增量构建覆盖只删除一个 Framework 资源的情况，检查旧文件从产品中消失并重新验证签名。Xcode 构建使用外层目标实际选定的签名身份。关闭签名时，内部 Framework 也不签名。打包步骤在替换上次生成的 Framework 之前检查应用目录和上级路径，拒绝通过符号链接写入其他目录。

在仓库根目录运行。可用 `--tool` 指定 WindAOT，并将 `--pack` 改为本地 Apple 实现包的位置。

```sh
python3 -B evaluation/AppleSdk/check_embedded.py macos --pack artifacts/apple-bcl --run --negative
python3 -B evaluation/AppleSdk/check_embedded.py simulator --pack artifacts/apple-bcl --xcode --simulator "$UDID"
python3 -B evaluation/AppleSdk/check_embedded.py device --pack artifacts/apple-bcl --xcode
python3 -B evaluation/AppleSdk/check_embedded.py maccatalyst --pack artifacts/apple-bcl --run --negative
python3 -B evaluation/AppleSdk/check_embedded.py maccatalyst --pack artifacts/apple-bcl --xcode --arch x64 --run
python3 -B evaluation/AppleSdk/check_embedded.py tvos-simulator --pack artifacts/apple-bcl --simulator auto
python3 -B evaluation/AppleSdk/check_embedded.py tvos-device --pack artifacts/apple-bcl --xcode --negative
```

默认选择 ARM64 和 Ninja。macOS、Mac Catalyst 和模拟器还可以指定 `--arch x64`。只有 `--run` 或 `--simulator` 会运行程序。模拟器使用 `simctl spawn`。`--simulator auto` 只在执行时创建并启动一台模拟器，随后关闭并删除。指定已启动的模拟器 UDID 时，脚本不负责启动和关机。设备只在本地生成 IPA 并核对包内二进制和未签名状态。ARM64 的 `--negative` 会分别检查同一 CPU 上的错误 ABI、越界资源链接和过高的最低系统版本。

Xcode 的 Catalyst 测试对默认临时签名和两个证书身份分别执行 `-showBuildSettings`，确认本地签名设置只用于临时身份。它还检查主程序及内层 Framework 的平台号、签名和实际运行结果。切换证书的测试只读取构建设置，无需证书或开发团队。此处没有验证正式签名和公证。

## 本地验证范围

- macOS ARM64 的 Ninja 工程完成了编译、链接、逐层签名校验和本机运行。版本化 Framework 和独立绑定项目均可用。包含 XCFramework 的单架构样例输出 `53 70 75`，三个错误输入均被拒绝。已有静态引用回归返回 `53`。
- iOS ARM64 模拟器的 Xcode 工程从通用输入中提取 ARM64 切片，两个扁平动态 Framework 和外层应用均通过严格验签。iOS 17.0 和 27.2 均通过 `simctl spawn` 执行，在两种 GC 模式下均返回 `52`。三个错误输入均被拒绝。
- iOS 设备 ARM64 的 Xcode 工程从两个 XCFramework 选用设备切片，完成编译、链接和 IPA 打包。主程序及两个 Framework 的平台均为 IOS，最低版本 15.0，均未签名。设备安装、签名和真机运行待测。
- Mac Catalyst ARM64 在 Ninja 下运行版本化 Framework，返回 `54 71 76`。应用和两个 Framework 的 Mach-O 平台均为 6。指定 macOS 14.0 的清单可用于 Catalyst 17.0。替换为 macOS ARM64 切片、越界链接或过高的版本时均被拒绝。
- tvOS ARM64 设备工程使用 Xcode 生成未配置签名身份的 IPA。应用和两个动态 Framework 都是平台 3。第二次构建只删 Origin 的资源，验证了 IPA 的文件内容。替换为模拟器切片、越界链接和过高的版本均被拒绝。未在设备上执行。
- tvOS 模拟器的 ARM64 和 x64 都返回 `55 72 77`。两个动态 Framework 和应用均为平台 8，资源删除后重新验签通过。ARM64 额外验证真机切片替换、越界链接及过高版本都会被拒绝。
