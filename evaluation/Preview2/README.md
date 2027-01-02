# Preview 2 收尾回归

2027-01-02 在 Windows 主机上验证了本轮改动。各项检查跟随对应改动进行，使用了不同时间的工作树。历次平台结果另见[平台矩阵](../../docs/PLATFORMS.md)。本轮没有重跑全量 Windows 套件，也没有运行 Linux 官方 BCL 套件。

## XP 客机

同一组 12 个程序分别为两种架构导出。在每台客机内，每个程序按 `DN2CPP_GC_INCREMENTAL=0` 和 `1` 各运行一次。收集器比对镜像 SHA-256、系统版本、运行模式、退出码和用例要求的输出。[逐项回执](xp.json)保留 PE 摘要、主机对照、客机结果和耗时。时间单位为毫秒，XP 计时分辨率下的零值只表示用时很短。

| 客机与 RtlGetVersion | 目标 OS 与子系统 | 编译、链接及 PE 检查 | 客机两种模式均通过 |
| --- | --- | --- | --- |
| XP SP3 x86，5.1.2600 | 5.1 | 12/12 | 12/12 对 |
| XP Professional x64 SP2，5.2.3790 | 5.2 | 12/12 | 12/12 对 |

两台客机合计 48 次执行，退出码均为 0。构建驱动在 Windows build 26300 上自动执行的同镜像对照结果单列，未计入客机次数。每种架构有 4 个镜像的 PE 摘要含未核实的导入，合计各 40 条次，含重复项、按序号导入等。静态规则另会提示补丁级别要求。客机结果只覆盖这两个补丁级别和所执行的路径。

使用 .NET 11.0.1 目标包、MSVC 19.16.27054、SDK 10.0.26100.0 头文件与 UM 库、10.0.17763 的静态 UCRT、Release、`/MT` 和 Unity GC。驱动关闭 curl，`HttpLoopback` 验证默认框架 HTTP。测试覆盖动态加载、系统提供程序、浮点比较、密码操作、区域日期、取消与等待、线程局部数据、归档和回调生存期。

**版本边界**　XP 导出工具标记为 `298e012c`，包含当时工作树的 GC 与 TLS 配置改动。后来调整的预编译库校验、Linux 加载器、XP 参数诊断和同步自 main 的反射修复未全部进入这批镜像。后续 CLI 已用 `LegacyImports` 核对两个 XP 目标的默认静态检查和显式 `--portable-http` 的拒绝路径。不要把这些结果当作发布包逐字节复测。

### 复现

按 [WindowsLegacy](../WindowsLegacy/README.md) 准备兼容 CRT、锁定的包、源归档和 x86 启动器。分别在 x86 与 x64 开发者环境里执行以下脚本。使用不同的空输出目录、受信任的共享目录和标签。先设置 `$cli`、`$pack`、`$archive` 和 `$share`。切换客机前停止启动器、移除共享并正常关机。

```powershell
$cpu = $env:VSCMD_ARG_TGT_ARCH
if ($cpu -notin 'x86','x64') { throw 'Use an x86 or x64 developer shell.' }
$minimum = if ($cpu -eq 'x86') { '5.1' } else { '5.2' }
$system = if ($cpu -eq 'x86') { 'xp' } else { 'xp64' }
$out = "artifacts/preview2-$cpu"
$suite = 'evaluation/WindowsLegacy/run.py'
$cases = 'LegacyImports','LegacyProviders','LegacyFloatOrder','LegacyCrypto',
    'LegacyCipher','WindowsDateData','LegacyCancellation','TaskWaitAllArray',
    'ThreadLocalValues','ArchiveFiles','HttpLoopback','UnmanagedCallbackReachability'
$selection = foreach ($case in $cases) { '--case'; $case }
py -B $suite build --tool $cli --archive $archive --runtime-pack $pack --arch $cpu --min-os $minimum --out $out --jobs 3 @selection
if ($LASTEXITCODE) { throw 'Check the build logs.' }
py -B $suite stage --out $out --share $share --label "p2-$cpu"
# 在对应客机启动 Guest.exe，等 12 个 .result 都出现后，再运行下行。
py -B $suite collect --out $out --share $share --label "p2-$cpu" --system $system
```

## 其他验证

| 范围 | 本轮观察 |
| --- | --- |
| Windows ARM32 | 在 x64 主机使用 v143、SDK 10.0.22621.0 和 [Build.ps1](../WindowsArm32/Build.ps1) 交叉编译。工具标记为 `b7b2ef55`，包含构建脚本工作树改动。[ARMNT PE 与 SDK 导入检查](arm32-static.json)通过，独立延迟导入检查确认 `WindArmProbe!wa_layout`。本轮未在 ARM32 客机运行探针。[早期运行证据](../WindowsArm32/README.md)单列。 |
| 配置与构建 | [MSBuild 传参](../DeploymentBuild/Check.ps1)、[全球化优先级](../CheckGlobalizationOptions.ps1)、[Ninja 依赖与配置冲突](../NinjaIncludes/Check.cmake)、[运行库导入](../check_runtime_export.py)、[工具链选择](../DeploymentElf/Toolchains.cmake)通过。Windows PE 规则 82 项、NDK r27d 的 Android ELF 规则 17 项符合预期，均含负例。 |
| GC | [字长与增量回收探针](../UnityGCArchitecture/README.md)在 MSVC x86、x64，Unity、upstream 四种组合通过。XP 应用使用默认 Unity。 |
| TLS 与密码 | [原生配置矩阵](../PortableTLS/Managed/check_providers.cmake)及[托管分派](../RuntimePacks/check_crypto.py)检查通过。Windows x64 编译了 Mbed TLS 和 HTTP 传输，临时原生客户端通过本机明文、拒绝直接 HTTPS 和拒绝 HTTPS 重定向检查。未在本轮重跑全套握手。 |
| Linux 与 Android 相关局部检查 | [ICU 78 加载器](../LinuxPalLink/README.md)在 WSL 的带后缀、模拟无后缀、缺少排序库三种条件下通过。Bionic x64、arm64、x86、arm32 小程序完成交叉链接与 ELF 检查，x64 另编译加载器相关对象。未运行设备程序。 |
| 维护工具 | [PE 度量](../test_measure_pe_code.py)、[发布目录准备](../test_stage_selfhost_release.py)及 [WindowsLegacy 离线校验](../WindowsLegacy/README.md)通过。三个托管适配器构建通过，迁移后的 [Endian](../Endian/Program.cs) 和 [BrotliIo](../BrotliIo/Program.cs) 做了主机托管对照。 |

Windows ARM64、Apple 设备与模拟器运行回归、Linux 各 libc 的完整应用与官方 BCL 结果仍由相应环境独立验证。没有新增 Windows 2000、龙芯旧世界或 WASM 发布目标。
