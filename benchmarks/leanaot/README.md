# LeanCLR 与 LeanAOT 对照

Windows x64，使用 [coreclr-full 的固定提交](https://github.com/focus-creative-games/leanclr/tree/7cc5628b546b70b304b6da4470a0f5ccabf6bb5f)。需要 PowerShell 7.2+、Git、.NET SDK、.NET 10 x64 运行时以及包含 MSVC、Windows SDK、CMake 3.19+ 和 Ninja 的 VS C++ 工作负载。本机验证使用 SDK 11.0.101、Microsoft.NETCore.App 10.0.16、MSVC 19.52.37032。首次构建会还原 LeanAOT 的 NuGet 依赖。已有同一提交的干净检出时可传 `-LeanRoot`。

在仓库根目录运行，`-FrozenRoot` 指向统一的 Release 输入目录，其下应有 `Micro/Micro.dll`。

```powershell
pwsh -File benchmarks/leanaot/Build.ps1 -FrozenRoot benchmarks/artifacts/x64/il
pwsh -File benchmarks/leanaot/Build.ps1 -FrozenRoot benchmarks/artifacts/x64/il -Diagnostics
```

每次在 `artifacts/leanaot/<时间戳>` 下创建独立输入副本、生成源码、构建日志、EXE 和 `manifest.json`，控制台打印清单路径。LeanAOT 会重建自己的生成目录，因此只给它全新目录。运行时编译缓存按执行配置和诊断开关分开。构建默认两路并行，可用 `-Jobs 1`。

## Micro

使用 CORECLR_NET10、NATIVE 宿主、MINIMAL 单线程、MARK_SWEEP 和 Release，关闭 GC 调试。用上游 `aot-tester` 的构建目录副本转交 `string[]` 并返回托管入口的整数退出码。原版宿主只接受无参入口。`--require-aot-entry` 要求入口成功绑定 AOT。除入口适配外，Micro 没有附加平台绑定。

将性能版清单传给 `benchmarks/Measure.ps1 -Manifest <清单路径> -VerifyOnly` 可复核摘要。对每项运行 `0 1 1024` 验证时，fixed、dispatch、alloc、live 分别得到 `3845567086`、`1913093249`、`3830771976`、`3095219867`。非法样本名返回 2。

在 `Micro/generated/Micro.module_registration.cpp` 中按方法元数据令牌核对，20 个定义中有 19 个 IL 方法体，全部注册 AOT，余下为抽象方法。系统库仍由解释器和运行时原生绑定执行。将 System.Private.CoreLib 加入 `-a`，用 XML 规则仅选择 Int128、UInt128 和 Stopwatch，在生成调用桥时触发 `Native calli signature census exceeded its closed-generic budget`。没有增大上游硬编码预算。

诊断版同时启用运行时和生成代码的 PGO 计数，清单设置 `diagnostics=true`，由计时驱动拒绝。可用以下命令检查实际调用，每个样本新开一个进程。

```powershell
$m = Get-Content -Raw -LiteralPath (Read-Host '诊断版 manifest.json 路径') | ConvertFrom-Json
$cmd = $m.runtimes[0].micro
$prefix = $cmd.args
Push-Location $cmd.cwd
try {
    foreach ($case in 'fixed','dispatch','alloc','live') {
        & $cmd.exe @prefix $case 0 1 1024 2> "$case.tsv"
        if ($LASTEXITCODE) { throw "$case failed" }
    }
} finally { Pop-Location }
```

TSV 列依次为绑定方式、调用次数、程序集、十进制元数据令牌、类型与方法名。计数来自上游 PGO，只统计被记录的方法。原生内部调用不一定出现，带异常处理的方法可能在抛异常后转交解释器，不能把方法数折算成原生执行时间占比。

本机按上述参数运行，四份记录的并集覆盖 Micro 的全部 19 个具体方法，均为 AOT。每次运行还记录了两个解释执行的 `Stopwatch.GetTimestamp` 调用。计时源最终通过运行时绑定读取 Windows 计数器。

| 样本 | 诊断版观察到的调用 |
|---|---|
| fixed | `Program.Fixed` 为 AOT。Int128 和 UInt128 的乘法、除法各执行 1024 次，均走解释器 |
| dispatch | 四个 `Apply` 分别执行 176、290、391 和 167 次，合计 1024 次 AOT |
| alloc | `Cell` 构造 1024 次和 `Fold` 1 次均为 AOT |
| live | `Cell` 构造 1153 次和 `Interior` 1 次均为 AOT。托管 `GC.Collect` 入口执行 1 次，走解释器 |
