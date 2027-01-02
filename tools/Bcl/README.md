# WindAOT 的目标 BCL

给 Windows、Linux、Android 和各 Apple 平台 转换同一份应用 DLL 时，每次先选定一个目标，再做裁剪和代码生成。默认基线为 `net11.0`、`11.0.1`、`windaot-v1`。同一份应用 IL 可以复用。目标 CoreLib、裁剪结果、C++ 工程和原生输出都按目标区分。机器上运行编译器的 SDK 不参与 BCL 版本选择。

## 两种使用方式

| 方式 | CLI / MSBuild | 信任和完整性 |
| --- | --- | --- |
| 内置或官方维护 | 不传参数使用工具旁的 `packs/`。`--runtime-pack <目录>` 或 `WindAOTRuntimePack` 可指定同一锁下的独立安装 | 先校验编译器中嵌入的[版本锁](../../src/WindAOT/Targets/net11.0.lock.json)，再校验清单、分层摘要和目标文件 |
| 外部 | `--external-runtime-pack <目录>` 或 `WindAOTExternalRuntimePack` | 用户明确选择发布方。按外部清单校验源、版本、目标、依赖、IL 与原生契约和文件摘要。允许实现与内置版本不同 |

两种参数互斥。默认优先选择随工具安装的整套目录。若 `packs` 被文件占用、无法访问、缺清单、缺 RID、缺文件或摘要不符，转换就停止。显式目录也遵守同样规则。移动工具和包时保留内部目录结构。`-r` 只补充应用依赖，不能把程序旁的 BCL 或另一个 CoreLib 拼到选中集合里。

为了支持现有薄工具，未安装 `packs/` 且未传参数时，允许用标记了本 RID 的 `framework/`，或在 `NUGET_PACKAGES`、默认用户 NuGet 缓存里读取**同一锁的官方包**。路径和目录名不足以通过校验，实际实现程序集必须逐字节符合该 RID 的登记摘要。这个兼容入口仅覆盖 24 个官方 RID。macOS 的 NativeAOT 薄工具在 `framework/native/` 中携带目标 PAL。从 NuGet 读取时，Apple 目标需要同一缓存中同一 RID、同一版本的 CoreCLR 和 NativeAOT 两个包。Linux 的独立静态 PAL 还须通过 CMake 的版本、RID 和文件摘要校验。不会加载 `dotnet/shared` 中的宿主 CoreLib、遍历 SDK 找最新补丁、自动选 Mono、从别的 RID 取缺失文件或联网还原。多个平台共同交付时建议直接安装完整 `packs/`。

桌面默认 OS 为工具所运行的平台，省略 `--target` 或选择 `auto` 时，Windows 和 Linux 默认 x64，Apple 默认 arm64，Intel Mac 上的 macOS、Mac Catalyst 和支持 x64 的模拟器默认 x64。跨平台任务请显式指定 OS 和 CPU。Android 使用 `--abi`。`runtimeconfig.json` 中的框架依赖视作最低版本，精确请求、禁用补丁升级和自包含应用要求精确匹配。较早版本应用如被重新定向会显示请求值和选择值。高于基线或不满足精确条件的请求会失败。即使只有 DLL，也会检查应用及本地依赖对框架的程序集引用，拒绝过高的程序集版本、不匹配的公钥标记或非中性区域性。

```powershell
$tool = "artifacts/tool/windaot.dll"
$app = "artifacts/input/BclAbi.dll"
dotnet $tool $app --platform windows --target x86 --check --report artifacts/check-x86
dotnet $tool $app --platform linux --target ppc64 --invariant-globalization true -o artifacts/ppc64
dotnet $tool $app --platform android --abi riscv64 --min-os 35 --invariant-globalization true --check
dotnet $tool $app --platform linux --target x64 --external-runtime-pack D:/my-packs --check
```

`windaot.json` 和 `--check --report` 的 `summary.json` 均保存目标、请求版本、实现版本、来源、契约、托管集合摘要和实际 CoreLib 摘要。随包安装和显式外部包还记录清单摘要。`Inputs`、`AssemblyLoadSet`、ILDiet 和资源查找使用同一个经验证的集合。裁剪前以原始路径和文件摘要确认成员身份，跨裁剪按输入编号传递。转换结束重读输入摘要，写出 PAL 和许可文件时再对实际复制的字节核验。

## 选型依据

检查的上游为 [dotnet/runtime ee358105](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff) 和 [产品 VMR d203efbc](https://github.com/dotnet/dotnet/tree/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime)。[NeutralBCL 原型](https://github.com/YingFengTingYu/WindAOT/blob/e65ff9ca9cc18e021b5e6202332289c09d85ac77/docs/NEUTRAL-BCL-EXPERIMENT.md) 在 x86、x64 和大端 s390x 上把小段公共 IL 与原生适配分开。它没有覆盖完整 CoreLib 的编译条件、运行时私有布局或整个系统库的互操作契约。

| 上游选择 | 可保留部分 | 转换成本和决定 |
| --- | --- | --- |
| [CoreCLR](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/System.Private.CoreLib) | 共享 C# 源码、BCL 公开身份、已适配的 MethodTable 和 InternalCall 约定 | 采用此 CoreLib 契约。14 组官方实现可独立作为对照。完整包从固定源按目标编译 IL，避免把特定机器的 ReadyToRun 原生代码交给另一架构 |
| [Mono](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/mono/System.Private.CoreLib) | 共享 API 和部分共享源码 | 私有句柄、反射、GC、异常及内部调用与 CoreCLR 有差异。新增目标不依赖 Mono。旧 Android 包仅由显式冻结兼容入口读取，不给新包供件 |
| [NativeAOT](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib) | 非 CoreLib 的原版实现 IL，以及目标匹配的部分原生静态库 | 复用已审计的文件。移植整套 CoreLib 将引入 EEType、Rh* 运行时帮助函数、编译器固有函数和裁剪约定，需另做一套运行时适配 |

[共享项目](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System.Private.CoreLib.Shared.projitems) 会按目标选择整份源文件。Mono.Cecil 可读取和核对签名、重定向仍在 IL 中的调用，或对已知输入做可审计的小范围转换。编译时消失的 `#if` 分支、被折叠的常量、已删除的字段以及未编入的 Windows/Unix 文件实现都无法仅靠修改 IL 常量恢复。例如 [BitConverter](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/BitConverter.cs) 的端序常量、Int128 字段顺序、IntPtr 检查溢出路径和 RandomAccess 的 OS 实现必须在正确条件下构建。此方案不重写整套 BCL，也不按应用名称或程序集入口做替换。

## 包结构和复现

[审计器](Audit/Program.cs) 检查同一产品提交的 24 对微软 CoreCLR 和 NativeAOT 包，分别覆盖 Windows x86、x64、arm64，Linux glibc 和 musl 的 arm、arm64、x64，Linux Bionic 的 arm64、x64，Android arm、arm64、x64，macOS x64、arm64，iOS 与 tvOS 的设备 arm64、模拟器 x64 和 arm64，以及 Mac Catalyst x64、arm64。对 NativeAOT的 180 个实现程序集，24 份构建中没有一个 DLL 在所有 RID 上逐字节相同。只清零模块 MVID 并比对其余元数据、方法头与 IL、异常处理表、局部变量签名、资源和 FieldRVA 数据后，84 个候选在 24 组上通过，另 96 个名字按 OS 保留。这个检查是保守的文件选择依据，不能证明所有硬件路径语义等价。

| 层 | 11.0.1 产物 | 可共享范围 |
| --- | --- | --- |
| 版本 | TFM、产品提交、契约、48 个 nupkg 的 SHA-512、程序集集合和原生文件 SHA-256 | 仅限该基线 |
| 公共 IL | 84 个未经改写的 DLL，取自 NativeAOT linux-x64 的 managed 目录 | 经过审计的 OS 和 CPU 组合 |
| OS IL | 每个平台 96 个未经改写的 DLL，分别取自 win-x64、linux-x64、android-arm64、osx-arm64、ios-arm64、iossimulator-arm64、maccatalyst-arm64、tvos-arm64、tvossimulator-arm64 | 同一平台，需通过目标 ABI 门槛 |
| CPU / ABI | 每个目标独立编译的 CoreCLR `System.Private.CoreLib.dll` | 不跨目标复用。每个目标总计 181 个实现程序集 |
| 原生 PAL | 按需加入经过校验的目标静态库、Android 原生库或 WindAOT 自带的系统适配 | 按 OS、CPU、浮点调用约定、libc 和最低系统版本区分 |

官方对照包保留每个 RID 的完整 181 个原文件，独立于上述十个共享目录。两套都使用 `windaot-runtime.json`。每层在 `layers/<sha256>/` 存一次，目标自有文件在 `targets/<rid>/`。集合摘要按文件名序数排序，依次输入 UTF-8 文件名、单个 NUL 和文件的 32 字节 SHA-256，再取 SHA-256。清单没有本机绝对路径。整包验证拒绝重复 JSON 属性、未登记文件、链接和额外目录。

按这份锁生成的 75 目标源码包，逐目标平铺托管文件需 1,914,863,664 字节，共享后为 607,856,608 字节，减少 68.26%。加上 PAL、清单和许可证共 1,257 个文件、653,053,732 字节。这里计算文件内容的未压缩长度。

从仓库根目录使用 Python 3.9+。先按 [CoreLib 构建说明](CoreLib/README.md) 准备固定的源码、SDK、ILLink、生成器和平台工具链。输出只能作为 WindAOT 的输入。目标 CoreLib 使用上游公钥身份和延迟签名，不具有微软发布签名。已有完整内置包的使用者可以直接跳过生产步骤。

```powershell
$cores = "artifacts/bcl-corelib/results"
$cache = "$HOME/.nuget/packages"
# 可重复指定 --packages。缺包时只有显式 --download 会获取，写入独立的 NuGet 格式目录。
python -B tools/Bcl/pack.py create --packages $cache --download artifacts/bcl/packages --cores $cores --all --out artifacts/bcl/source
python -B tools/Bcl/pack.py verify artifacts/bcl/source
python -B tools/Bcl/pack.py create --packages $cache --packages artifacts/bcl/packages --download artifacts/bcl/packages --all --out artifacts/bcl/official
python -B tools/Bcl/pack.py verify artifacts/bcl/official
dotnet build src/WindAOT -c Release -o artifacts/tool "-p:WindAOTBclBundle=$((Resolve-Path artifacts/bcl/source).ProviderPath)"
python -B tools/Bcl/pack.py verify artifacts/tool/packs
```

要精简安装，可将 `--all` 换成多个 `--target win-x64 --target linux-ppc64` 等选项。使用空的输出目录，切换目标集合时先验证新目录，避免把两套文件叠在一起。生产工具和用户工具各自校验摘要。源码生产模式与官方原包对照模式使用独立目录，不能在同一清单里混用。

## Apple 平台与 portable BCL

WindAOT 的统一源码包由 `pack.py create --cores` 生成，清单记录 `origin=source`。这个 portable BCL 为每个 RID 编译自己的 CoreLib IL，并复用经审计的公共层和平台层。省略 `--cores` 可生成 `origin=official` 的微软 CoreCLR 原包对照。两种包都可以通过 `--runtime-pack` 指定，也可放在工具旁的 `packs/`。独立维护的 BCL 用下一节的 `--external-runtime-pack`。HTTP 传输选项 `--portable-http` 和 Linux 密码后端 `--crypto-backend portable` 均不改变 BCL 来源。

| 目标 RID | WindAOT 目标参数 | 11.0.1 静态 PAL 所需最低系统 | 默认部署目标 |
| --- | --- | --- | --- |
| `osx-arm64`、`osx-x64` | `--platform macos --target arm64` 或 `x64` | macOS 14.0 | 14.0 |
| `ios-arm64` | `--platform ios --abi device --target arm64` | iOS 13.0 | 15.0 |
| `iossimulator-arm64` | `--platform ios --abi simulator --target arm64` | iOS 14.0 | 15.0 |
| `iossimulator-x64` | `--platform ios --abi simulator --target x64` | iOS 13.0 | 15.0 |
| `maccatalyst-arm64`、`maccatalyst-x64` | `--platform maccatalyst --target arm64` 或 `x64` | Catalyst 17.0 | 17.0 |
| `tvos-arm64` | `--platform tvos --abi device --target arm64` | tvOS 13.0 | 15.0 |
| `tvossimulator-arm64`、`tvossimulator-x64` | `--platform tvos --abi simulator --target arm64` 或 `x64` | tvOS 14.0 / 13.0 | 15.0 |
| `visionos-arm64`、`visionossimulator-arm64` | `--platform visionos --abi device` 或 `simulator` | 自建 PAL | 1.0 |
| `watchos-armv7k`、`watchos-arm64_32`、`watchos-arm64` | `--platform watchos --abi device --target <CPU>` | 自建 PAL | 8.0 / 9.0 / 26.0 |
| `watchossimulator-x86`、`watchossimulator-x64`、`watchossimulator-arm64` | `--platform watchos --abi simulator --target <CPU>` | 自建 PAL | 2.0 / 9.0 / 9.0 |

`--apple-sdk` 选择 SDK 版本，`--min-os` 设置部署目标。平台绑定、SDK 和应用使用的 API 还可能要求更高版本。普通 `net11.0` IL 和平台 TFM 的应用均按目标 ABI 选包。真机和模拟器的 arm64 使用独立的 CoreLib、平台层及原生库。

visionOS 和 watchOS 均使用普通 `net11.0` 和原生宿主。它们仅复用已审计的纯 IL 层。visionOS 选用 iOS 的设备或模拟器层，watchOS 选用 tvOS 对应层，后者的 `System.Net.Security` 无需不可用的 GSS.framework。每个 RID 单独编译目标 CoreLib，并按 Mach-O 平台和 CPU 构建原生归档。`watchos-arm64_32` 的进程架构是 ARM64，`IntPtr`、`nint`、`CLong` 和 `NFloat` 都是 32 位。

以下示例从 [CoreLib 构建说明](CoreLib/README.md) 的 `artifacts/apple-a` 生成包含四个扩展平台的 portable BCL。可用 Bash 或 zsh，输出目录须不存在。

```sh
rids=(osx-arm64 osx-x64 ios-arm64 iossimulator-arm64 iossimulator-x64
      maccatalyst-arm64 maccatalyst-x64 tvos-arm64 tvossimulator-arm64 tvossimulator-x64
      visionos-arm64 visionossimulator-arm64 watchos-armv7k watchos-arm64_32 watchos-arm64
      watchossimulator-x86 watchossimulator-arm64 watchossimulator-x64)
targets=()
for rid in "${rids[@]}"; do targets+=(--target "$rid"); done
bundle=artifacts/apple-source-bcl
python3 -B tools/Bcl/pack.py create --packages "$HOME/.nuget/packages" \
  --download artifacts/bcl/packages --cores artifacts/apple-a "${targets[@]}" --out "$bundle"
python3 -B tools/Bcl/pack.py verify "$bundle"
dotnet run --project evaluation/RuntimePacks -c Release -- --apple "$bundle"
dotnet artifacts/tool/windaot.dll artifacts/input/BclAbi.dll --runtime-pack "$bundle" \
  --platform ios --abi simulator --target arm64 --min-os 15.0 --check
```

visionOS 与 watchOS 的源码包仅含托管实现和许可证。使用前按[Apple PAL 配方](Apple/README.md)构建相应切片，使用 `--external-runtime-pack` 指向配套的完整外部包。只选纯 IL 包时，导出会明确报告缺少的 PAL。

其余十个目标按各自 RID 提取 NativeAOT 的 `libSystem.Native.a`、`libaotminipal.a`、`libSystem.Globalization.Native.a`、`libSystem.Net.Security.Native.a` 和 `libSystem.Security.Cryptography.Native.Apple.a`。其中 tvOS 不提供 `libSystem.Net.Security.Native.a`，如应用需要其中的 GSS 接口，导出会报告具体导入。外部包可在 `targets/<rid>/native/` 中提供所需子集。`libSystem.Native.a` 始终需要，必须导出安全随机数及自动释放池入口。若引用 `minipal_*`，则所链接的档案必须提供实现，可放在 `libaotminipal.a` 或同一静态库。其余能力按 `generated/apple-pal-imports.txt` 的实际导入检查。缺少全球化实现时可显式选择 `--invariant-globalization true`。每个存档须为单架构 BSD ar，逐个检查 Mach-O 对象的 CPU、子型、平台及最低版本，并核对已定义的外部符号。切换到更早部署目标时需提供相应的外部 PAL，不能只修改部署标记。

需要部署到 macOS 12 等早于官方 PAL 下限的系统时，可用[Apple PAL 重建脚本](Apple/README.md)从同一份固定的 .NET 源码生成五个静态库，搭配 portable BCL 封装成外部包。部署版本须在所选 SDK 支持范围内。脚本也可独立重建 iOS 真机或模拟器的五个静态库。

历史目标 `osx-x86`、`ios-arm`（ARMv7）、`ios-armv6` 可作为附加的 `--target` 生成源码包。它们只有 IL 和许可证。可用 `tools/Bcl/Apple/build.py --minimal` 编译并封装[基础 PAL](../../evaluation/Apple/LEGACY.md#从固定源码构建基础-pal)，或用 `External stage` 提取后，在 `seal` 前补齐匹配的 32 位 PAL。基础版本只提供内存、errno、随机数和自动释放池，导出仍会检查每个导入。未补齐时 `--check` 会报告缺少相应库或符号，矩阵脚本将缺少 `libSystem.Native.a` 的目标单列为 `missingPal`。

在具有 Apple Clang 和 ar 的 Mac 上，运行 `dotnet run --project evaluation/RuntimePacks -c Release -- --apple-objects` 可检查旧版 Mach-O 对象和存档。该探针不链接系统库。完整应用仍需兼容这些架构的历史 SDK、编译器和设备。

### 本地工具包验证

在 macOS 上，可使用 PowerShell 7.2+ 运行 [PackWind.ps1](../../evaluation/PackWind.ps1) 创建和解压本地测试归档，核对清单并导出示例。原生薄工具自动带上本机框架和五份 PAL。若传入 `-p:WindAOTBclBundle`，则携带并验证整套 `packs/`，该包需包含本机 RID。托管工具向脚本传入 `windaot.dll`，原生工具传入 `windaot`。归档不会上传或提交公证。

```sh
dotnet publish src/WindAOT -c Release -r osx-arm64 -p:PublishAot=true -o artifacts/local-tool
pwsh -NoProfile -File evaluation/PackWind.ps1 -Tool artifacts/local-tool/windaot -Out artifacts/local-kit
```

## 自行提供外部包

使用 [External](External/Program.cs) 生成独立的 `windaot-external-v1` 清单。可从受控原包或源码包生成初始目录，也可直接放入自己的实现。微软包需先提取目标 `runtimes/<rid>/lib/net11.0` 中的实现 DLL。不要放入 `.Ref` 包、其他目标的原生映像或 NativeAOT 的私有 CoreLib。

```powershell
dotnet build tools/Bcl/External -c Release
$producer = "tools/Bcl/External/bin/Release/net11.0/External.dll"
$mine = "artifacts/custom"
dotnet $producer stage artifacts/bcl/official $mine linux-x64 win-x64 android-arm64
# 在 seal 前替换实现并保留来源及分发许可。仅打包所需的目标。
dotnet $producer seal $mine example.vendor 11.0.1
dotnet $producer verify $mine
dotnet artifacts/tool/windaot.dll $app --platform linux --target x64 --external-runtime-pack $mine --check
```

* `targets/<rid>/managed/` 包含全部必需的实现 DLL。`seal` 读取真实的程序集元数据和产品版本，记录 `source`、`version`、`implementationVersion`、编译器契约、固定位宽、字节序、C ABI、架构码和文件清单。外部基线允许同一 `11.0.x` 的自有补丁和实现标签。换包时请在新目录重新封装。
* CoreLib 要求 `System.Private.CoreLib, Version=11.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e`，以及匹配的 `System.Runtime` 和 CoreCLR 布局。检查实现 IL 中的 OS、架构、指针、端序、Int128、NFloat、CLong、CULong、MethodTable 偏移及程序集引用闭包。十个无上游枚举的目标及与 ARMv7 共用架构码的 Linux armv5 还需 `WindAOT.Target`。检查不覆盖任意自定义代码的语义，外部实现须自己运行后面的门槛测试。
* `targets/<rid>/native/` 可声明平台能力。Linux 允许 `libSystem.Native.a`、`libSystem.Globalization.Native.a`、`libSystem.Security.Cryptography.Native.OpenSsl.a` 和独立部署的 `libSystem.Security.Cryptography.Native.OpenSsl.so`。校验存档成员 ELF、导出符号、机器类型、位宽、端序和实际使用的导入。Android v1 允许一对匹配的 `libSystem.Native.so` 与 `libSystem.Globalization.Native.so`，检查 SONAME、架构及 API。Android 还可在这一对之外同时提供 `libSystem.Security.Cryptography.Native.Android.so` 和 `libSystem.Security.Cryptography.Native.Android.jar`，声明 `android-crypto` 能力。导出时核对 JNI 入口、原生导入和 Java 类。Windows 使用内置的系统适配。无额外原生文件时省略目录。能力缺失就报错，不从其他包补齐。
* `targets/<rid>/notices/` 可放 `LICENSE.TXT` 和 `THIRD-PARTY-NOTICES.TXT`。使用上游资产时保留适用的许可。清单摘要可侦测漂移，**无法认证发布者**。接收方应通过受信渠道核对发布方和清单摘要，CI 固定该摘要并存档。接受任意用户修改的 BCL 等同于信任这套代码。

Linux 导入还会检查文件头中与调用约定冲突的标志。ARM 动态库按照 [AAELF32 的 ELF 头定义](https://github.com/ARM-software/abi-aa/blob/main/aaelf32/aaelf32.rst#elf-header) 区分浮点调用约定。可重定位目标文件通常不会记录这一标志，还需要目标链接器核对其 AEABI 属性。PPC64、MIPS、LoongArch 及 [RISC-V](https://github.com/riscv-non-isa/riscv-elf-psabi-doc/blob/master/riscv-elf.adoc#file-header) 也分别检查 ABI 位。静态库中任一成员与目标冲突都会拒绝整个包，即使发布方重新计算过摘要。缺少可判别信息的对象文件仍要通过真实链接和运行测试。

## 特化和原生边界

| 目标 | `sizeof(void*)` | `sizeof(CLong/CULong)` | `sizeof(NFloat)` | 模型 |
| --- | ---: | ---: | ---: | --- |
| 32 位 Windows、Linux、Android、macOS、iOS、watchOS（含 arm64_32） | 4 | 4 | 4，float | ILP32 |
| 64 位 Linux、Android 和 Apple 平台 | 8 | 8 | 8，double | LP64 |
| 64 位 Windows | 8 | 4 | 8，double | LLP64 |

* 大端目标为 Linux s390x、ppc64、ppc32、mips32、mips64 和 sparc64。除整数读写之外，需核对非对齐访问、Decimal、Int128/UInt128 字段顺序、RVA 初始化和 SIMD 元素编号。仅改 `IsLittleEndian` 或转换 `sizeof` 无法修复错误的字段类型。
* `TargetProfile` 固定 OS、CPU、指令集、ABI、libc、架构码和最低系统版本。生成的 CMake 验证编译器、指针宽度、字节序、C long 和处理器宏。例如 Linux arm32 为 ARMv7 硬浮点，armv5 和 armv6 为软浮点，ppc64 和 ppc64le 分别采用 ELFv1 和 ELFv2。原生布局仍需实测结构体对齐、P/Invoke、回调、返回寄存器和系统调用。Windows 需区分 UTF-16、句柄和 Win32 调用约定，Linux 关注 glibc 和 time64，Android 关注 Bionic、JNI、SDK API 与 NDK。
* [CoreLib 生成器](CoreLib/build.py) 从上游实际项目项编译。30 个目标缺少该版本 CoreCLR 私有异常上下文，剔除四个私有 VM 展开文件及相应的四个链接根。WindAOT 自己负责异常展开、对象头、GC 根、写屏障、固定、终结器、反射、内部调用和 ISA 分派。禁用 GC 或用默认值吞掉异常都不属于验收。`Marshal.Copy` 保留原版参数检查及 `Span.CopyTo` 的重叠语义。
* Windows 覆盖 x86、x64、arm64 和实验性 [arm32](../../evaluation/WindowsArm32/README.md)。`win-arm` 使用独立的 Windows ARMNT CoreLib。桌面程序默认使用 `--min-os 6.2`，也接受 6.3 和 10.0。实际运行取决于目标系统的 API 和桌面程序签名策略。
* Linux glibc 覆盖 x86、x64、arm32、arm64、armv5、armv6、ppc32、ppc64、ppc64le、s390x、riscv32、riscv64、mips32、mips32le、mips64、mips64le、sh4、loongarch32、loongarch64、sparc64。另有 18 个 musl 目标（上述 CPU 除 loongarch32、sparc64）以及 [Bionic](../../evaluation/LinuxBionic/) 的 x86、x64、arm32、arm64。用 `--linux-libc` 选择，三种 libc 的目标标识和原生依赖各自独立。[CoreLib 声明对照](CoreLib/README.md#evidence-and-controls)另列微软 Bionic 包和 Linux 源码配置的差异。没有公开 Architecture 枚举的十种 Linux 架构 保留精确目标标识，枚举值为 -1。Linux mips64 和 mips64le 分别是大端和小端 N64，不能混用 Android 的小端 mips64。实验性 loongarch32 限 LA32S ILP32D，配套社区工具链、glibc 和 QEMU 的限制见[验证记录](../../docs/LINUX-ARCHITECTURE-MATRIX.md)。
* Android 现代工程覆盖 armeabi-v7a、arm64-v8a、x86、x86_64 和显式 riscv64。r16b 的七 ABI 工程包含前四个和 armeabi、mips、mips64。合计八个。历史三项架构码依次为 100、101、102，RISC-V64 为 9。现代 RISC-V64 需要 API 35+。当前默认包的 Android x86、实验目标和 r16b 使用显式 Invariant 全球化。`--android-sdk` 支持已锁定的源码包和官方原包，须匹配捕获的 RID、补丁版本、原生 PAL 和 SDK 的 JNI 绑定。外部 v1 清单尚无 SDK 启动契约，不能用于该入口。

### 证书链和 TLS

`--crypto-backend` 对应 `WindAOTCryptoBackend`。显式选择目前限 Linux。`auto` 沿用平台和已审核的 PAL。`openssl` 使用真实 OpenSSL。`mbedtls` 与 `portable` 是同一选择。`disabled` 拒绝相关密码操作。CMake 后端必须与托管选择一致。切换时重新导出，使用新的构建目录。

显式 OpenSSL 延迟加载可执行文件旁的 `libSystem.Security.Cryptography.Native.OpenSsl.so`。内置包按锁指定的微软 CoreCLR 原生文件部署，外部包按自己的 `native/` 文件部署，可从导出工程 `pal/` 复制到可执行文件旁。启动不要求加载该库。首次使用时核对文件摘要和系统 OpenSSL 的可用性。动态 PAL 缺失或不符会拒绝加密调用。此路径需要 Linux `/proc`。默认模式所用的静态 `.a` 是另一种链接契约，不能用动态库替代。

[托管策略](../../src/WindAOT.IL/Targets/CryptoProvider.cs) 分开处理证书链和流式 TLS。只在已验证的框架模块上选择 PAL。真实 OpenSSL 保留上游 [GetVersionLookup](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslX509ChainProcessor.cs#L1468-L1487) 的静态版本检查。`--tls-provider`（`WindAOTTlsProvider`）可显式选择 `system`、`openssl`、`mbedtls` 或 `disabled`。Windows、Android 与 Apple 使用平台密钥时可单独选择 Mbed TLS。Linux 还需指定相应的原语后端。适配器在托管链与流入口检查支持的策略，不伪造 OpenSSL 版本。详见[组合、依赖与实测范围](../../docs/MANAGED-TLS.md)。

[证书链契约](../../evaluation/PortableTLS/Chain/provider-chain-contract.md)、[原版对照](../../evaluation/PortableTLS/Chain/stock-bcl-contract.md)、[客户端](../../evaluation/PortableTLS/TLS/tls-contract.md)、[服务端](../../evaluation/PortableTLS/TLS/tls-server-contract.md)和[跨提供方互操作](../../evaluation/PortableTLS/TLS/tls-wire-contract.md)保留原生实验结果。当前以[公开托管 API 回归](../../evaluation/PortableTLS/Managed/README.md)判定集成进度。Mbed TLS 路径已经在 Windows x64 和 Android x86_64 模拟器上验证显式离线自定义根、主机名和用途检查。Linux 的新托管适配目前仅核对静态分派。系统信任、吊销检查和 ALPN 等未实现的策略会明确失败。

扩展时，公共 C++11 实现负责密码对象、所有权、链状态和 TLS 状态机。各 OS 单独适配安全随机源、证书库、时间与 I/O。接入系统信任时，Windows 需要用户、计算机和不信任库，Linux 需要系统及用户信任源，Android 需要按 API 和应用策略解析信任源。新增能力需在对应平台和 ABI 运行正反例及跨提供方握手。

## 维护与准入

1. 新增目标时先登记 `TargetProfile`、CoreLib 的架构、位宽、端序、C long、NFloat、系统和编译宏，确定实际工具链、三元组、浮点 ABI、系统库和最低 API。没有上游枚举时使用精确的私有目标元数据。先拿最小应用检验原生 ABI，禁止借另一 RID 的 CoreLib 通过检查。
2. 升级 .NET 时新建并审阅基线头，固定 runtime 与 VMR 提交、SDK、Roslyn、MSBuild、引用包、ILLink、生成器和 NuGet 作者证书。重新检查项目项、宏、资源、描述符和源码补丁，比较签名、P/Invoke、InternalCall、类布局及方法体变化。每个目标在两个独立路径构建，比较 DLL 摘要。有差异先查原因。新 major/minor 还需升级读取器、契约和工具目标框架，不能只改版本字符串。
3. 对官方 nupkg 重新做签名、产品提交及资产审计。比较旧锁和候选锁。若库跨 CPU 出现差异，将该文件拆成目标层或从固定源码重编，不放宽比较规则。升级时可以先冻结在上一组已验基线。只有在官方包完整的 RID 上，才可显式改用同一锁的官方对照包。
4. 在空缓存里移动包再验证。错误 RID、指针、大小端、C ABI、错误版本、缺件、重复属性、重算摘要后换错 CoreLib、ELF 或 Mach-O 都应失败。各平台复用同一应用 SHA，逐个验证 `--check` 的实际目标、零未解决缺口、零失败方法体和所有默认行为告警。用开关 ILDiet 的对照确认框架来源。
5. 原生准入需要真正的链接、加载与执行。分别记录编译通过、模拟器执行、真机执行三个状态。检查指针、布局、GC 压力、异常展开、SIMD、反射、资源、互操作、网络和文件 I/O。密码与 TLS 要增加无后端、错误证书、错误主机名、过期、吊销及双向互操作等正反例。静态分析和 cross-link 不能单独授予这些能力。

```powershell
dotnet build tools/Bcl/Audit -c Release
python -B tools/Bcl/pack.py audit --auditor tools/Bcl/Audit/bin/Release/net11.0/Audit.dll --packages $cache --packages artifacts/bcl/packages --cores $cores --out artifacts/candidate
git diff --no-index -- src/WindAOT/Targets/net11.0.lock.json artifacts/candidate/candidate.lock.json
dotnet build evaluation/BclAbi -c Release
$app = "evaluation/BclAbi/bin/Release/net11.0/BclAbi.dll"
dotnet run --project evaluation/RuntimePacks -c Release -- artifacts/bcl/source artifacts/bcl/official
python -B evaluation/RuntimePacks/check.py --tool $tool --input $app --out artifacts/installed
python -B evaluation/RuntimePacks/check.py --tool $tool --input $app --runtime-pack artifacts/bcl/source --out artifacts/matrix
python -B evaluation/RuntimePacks/check.py --tool $tool --input $app --runtime-pack artifacts/bcl/official --no-ildiet --out artifacts/controls
python -B evaluation/RuntimePacks/check.py --tool $tool --input $app --external-runtime-pack $mine --out artifacts/independent
python -B evaluation/RuntimePacks/check_android.py --tool $tool --input $app --out artifacts/android
python -B evaluation/RuntimePacks/check_external.py --tool $tool --producer $producer --input $app --source artifacts/bcl/source --official artifacts/bcl/official --out artifacts/external-check
dotnet build evaluation/PortableTLS/Managed/PolicyProbe.csproj -c Release
dotnet build evaluation/BclPalPolicy -c Release
python -B evaluation/RuntimePacks/check_crypto.py --tool $tool --producer $producer --source artifacts/bcl/source --policy evaluation/PortableTLS/Managed/bin/Release/net11.0/PolicyProbe.dll --guard evaluation/BclPalPolicy/bin/Release/net11.0/BclPalPolicy.dll --out artifacts/provider-check
```

`check_external.py` 和 `check_crypto.py` 还接受 `--openssl-pal <linux-x64 动态 PAL 路径>`。Linux 上可用 `python3 -B evaluation/RuntimePacks/check_pal.py <linux-x64 导出目录>` 验证 CMake 选择。将 [BclAbi](../../evaluation/BclAbi/Program.cs) 和 [MarshalCopy](../../evaluation/MarshalCopy/Program.cs) 导出后与目标机器事实和原版 .NET 的结果逐项核对。[BclPalPolicy](../../evaluation/BclPalPolicy/Program.cs) 在仅选择 `--crypto-backend portable` 时读取 DER 叶证书，验证未选择托管实现的链与流式握手会被拒绝，且握手输出为零字节。显式 Mbed TLS 的正负用例见[托管回归](../../evaluation/PortableTLS/Managed/README.md)。

可用 [check_native.py](../../evaluation/RuntimePacks/check_native.py) 同时检查应用摘要、PE、ELF 或 Mach-O 机器类型、数据模型和实际执行结果。Apple 可执行文件还需匹配设备或模拟器 ABI、最低版本及指定的 SDK。仅检查镜像时可传 `--inspect-only`，报告会记录 `execution=not-run`。直接运行时省略 `--runner`。跨端运行时将模拟器命令放在最后。

```sh
python3 -B evaluation/RuntimePacks/check_native.py --project artifacts/ppc64 --image artifacts/build/bin/BclAbi \
  --input artifacts/input/BclAbi.dll --rid linux-ppc64 --out artifacts/native-ppc64.json \
  --runner qemu-ppc64 -L /usr/powerpc64-linux-gnu
```

### 迁移顺序及工作量估计

以下按一位熟悉编译器和原生 ABI 的开发者估计，不含采购硬件和等待外部平台的时间。

| 步骤 | 范围 | 预计人日 |
| --- | --- | ---: |
| 迁移现有构建 | 先并行产出原包对照和统一包。为每个目标独立导出，接入锁文件和离线验收 | 2–4 |
| 新增同一 OS 的常规 CPU | 已有上游源码分支、工具链及可复用的 WindAOT PAL | 2–5 |
| 新增特殊 ABI | 独立验证指令集、端序、异常、GC、原生布局和系统适配 | 8–20 |
| 更新 .NET 补丁 | 比较两套审计报告、重建、跑矩阵、复核 PAL | 2–5 |
| 升级大版本 | 适配运行时私有布局、裁剪器、元数据和新内部调用 | 15–30 |
| 证书链与 TLS 的初始集成估算 | 托管链、双方握手、错误映射、I/O 和安全回归。当前覆盖范围见[托管 TLS](../../docs/MANAGED-TLS.md) | 首个平台 25–50，后续每个平台 8–20 |

先让持续集成保存工具、锁、清单、目标和入参摘要，保留旧版本目录作为人工回退点。旧 Android 工程和 SDK 捕获单独迁移。待每个目标通过相应门槛后再移除历史适配。回退时整体切回上一套工具与包，不混合两次产物。
