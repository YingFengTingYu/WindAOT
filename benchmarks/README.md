# Windows 同源基准

在仓库根目录用 PowerShell 7.2 或更新版本执行。需要 .NET 10 运行时、能构建 net10.0 的 SDK、带 C++ 桌面工作负载和 CMake 的 Visual Studio。默认构建 x64 Release，关闭 WindAOT 诊断。产物在 `benchmarks/artifacts` 下。

## 微基准

```powershell
./benchmarks/Build.ps1
./benchmarks/Measure.ps1 -VerifyOnly
./benchmarks/Measure.ps1 -Rounds 5
```

`Build.ps1` 先构建一份普通 IL，随后生成 `manifest.json` 运行清单。CoreCLR、NativeAOT 的 ILC 和 WindAOT 读取相同入口 DLL。构建会检查 ILC 响应文件里的输入路径。清单记录入口和可执行文件摘要、ILC 包版本、C++ 编译器版本与优化选项。可指定 `-Runtime Jit,JitOptimized,NativeAot,WindAot` 的任意子集。Jit 设置 `DOTNET_TieredCompilation=1`，JitOptimized 设为 0，便于判断短进程能否完成分层优化。后者仍由 CoreCLR 即时编译。NativeAOT 使用 `OptimizationPreference=Speed`。

| 用例 | 一批的默认规模 | 工作内容 | 稳态报告单位 |
| --- | ---: | --- | --- |
| fixed | 4,096 | Q76.52 有符号递推，含 Int128 乘、移位、除和累积摘要 | ns/次 |
| dispatch | 65,536 | 从四个实现中选择并调用虚方法 | ns/次 |
| alloc | 4,096 | 分配短命对象，环形缓冲保留最多 64 个，每个值都进入摘要 | ns/次 |
| live | 4,096 | 保留对象数组和额外对象的字段引用，强制一次 GC，分配 128 个短命对象后再读写该字段并校验存活集 | ns/批 |

live 的结果包含构造、收集和校验，不能直接当作 GC 暂停时间。不同运行时可能保留额外隐式根。单文件 `Micro/Program.cs` 的接口为 `Micro.exe <fixed|dispatch|alloc|live> <预热批数> <采样批数> <每批规模>`。旧框架可定义 `NO_INT128` 排除 fixed，并在清单中明确支持项。独立输出一行 `WAB1 用例 预热批数 采样批数 每批规模 无符号摘要 计时频率 逐批耗时...`。耗时是 Stopwatch 的原始计数。

## 变体与外部命令

可以用同一份冻结程序集增加外部运行时。构建脚本将依赖放在各自的输出目录，正常生成的 WindAOT 程序不需要这些依赖。

| 对照 | 使用范围 | 阅读结果时需要注意 |
| --- | --- | --- |
| [dn2cpp](dn2cpp/README.md) | Windows x64 微基准 | 使用 .NET 11 CoreLib 转译 net10.0 输入 |
| [LeanCLR 与 LeanAOT](leanaot/README.md) | Windows x64 微基准 | 记录实际 AOT 和解释路径 |
| [WindAOT 与 BDWGC](bdwgc/README.md) | 同一生成程序下的 `alloc` 和 `live` | 仅限固定的 Windows x64 单线程样例。使用独立的统计验证器 |

同一个编译器可以单独比较堆的两项优化。`-Heap System` 同时禁用小对象复用和内部根范围筛选。`Pool` 和 `Range` 分别只启用一项，`PoolAndRange` 同时启用两项。`Default` 使用生成工程的默认值。实际选项记录在清单的 `cpp.options` 下。

下面用同一份 IL 比较两组 EXE，再单独构建带 GC 计数的版本。先执行上面的微基准构建，或者把 `$frozen` 指向现成的输入目录。

```powershell
$frozen = 'benchmarks/artifacts/x64/il'
$common = @{ Suite = 'Micro'; Runtime = 'WindAot'; FrozenRoot = $frozen }
foreach ($heap in 'System','PoolAndRange') {
    ./benchmarks/Build.ps1 @common -Heap $heap -WindName $heap -OutputRoot "benchmarks/artifacts/$heap"
}
./benchmarks/Measure.ps1 -Manifest 'benchmarks/artifacts/System/manifest.json','benchmarks/artifacts/PoolAndRange/manifest.json' -Case alloc,live
./benchmarks/Build.ps1 @common -Heap PoolAndRange -GcStats -OutputRoot benchmarks/artifacts/stats
./benchmarks/Measure.ps1 -Manifest benchmarks/artifacts/stats/manifest.json -GcStats -Rounds 3 -Case alloc,live
```

`-GcStats` 使用和稳态基准相同的输入、预热和校验规则。每个进程从启动到正常退出前的累计计数写入 `runs[].stats`，包括资源装载、预热、采样循环和输出。它不会产生计时排名。带计数和不带计数的程序必须分开测量。

`-FrozenRoot` 指向包含 `Micro/Micro.dll` 的现有目录。每个编译器变体使用独立的输出目录和名称。不同位宽使用单独报告。

```powershell
$base = 'benchmarks/artifacts/x64'
$next = 'benchmarks/artifacts/other-x64'
./benchmarks/Build.ps1 -Suite Micro -Runtime WindAot -WindName WindOther -Tool path/to/WindAOT.dll -FrozenRoot "$base/il" -OutputRoot $next
./benchmarks/Measure.ps1 -Manifest "$base/manifest.json","$next/manifest.json" -Case fixed,live -Only WindAOT,WindOther -Phase Steady
```

外部后端也使用相同的 JSON 结构。文件路径可相对清单目录。若不指定 cwd，工作目录为可执行文件所在目录。args 的元素按顺序传递，末尾由脚本追加基准参数。直接运行实际宿主进程，内存计数只包含该进程。metadata 进入报告，可记录版本、源码摘要、构建参数、实际 AOT 覆盖率和解释回退。没有相应用例时省略命令或用 cases 列明支持项。

```json
{
  "architecture": "x64",
  "configuration": "Release",
  "runtimes": [
    {
      "name": "dn2cpp",
      "micro": { "exe": "dn/Micro.exe", "args": [] }
    },
    {
      "name": "LeanAOT",
      "micro": {
        "exe": "lean/host.exe", "cwd": "lean", "args": ["Micro.dll", "--"],
        "cases": ["dispatch", "alloc", "live"]
      },
      "metadata": { "coverage": "Record the measured AOT and interpreter shares here." }
    }
  ]
}
```

这是格式示例，实际运行请使用对应脚本输出的清单。可为每条命令提供 `exeSha256`，直接编译同一份入口 IL 时还可填写 `inputSha256`。脚本会校验声明的可执行文件摘要和各后端声明的输入一致性。外部命令可提供仅作用于子进程的 `env` 字典。不要在清单中放密钥。

## 读报告

* 所有选中程序先在单独进程通过摘要校验，再开始计时。每轮按清单正序或逆序交替，进程之间串行执行。默认每个微基准进程预热 16 批、采样 200 批。可用 `-Warmup`、`-Samples` 和 `-Rounds` 调整。默认规模和 `-Work 1024` 有固定摘要。其他统一规模请选入 Jit 作为参考，或提供 `-Expected @{ fixed = '校验值' }`。
* `-Phase Cold` 报告启动新进程至退出的墙钟时间，包括一批微基准及输出，不清理操作系统缓存。默认 `Both` 另起进程测稳态。`-Phase Steady` 仅测稳态。
* `runs` 记录每次进程的耗时和 Windows 峰值工作集字节数，稳态还保存计时频率与每个原始样本。`summary` 按用例、运行时、阶段合并所有轮次，取排序后中位数与最近秩 P99。微基准的 ns/次是每批的均摊值，P99 也基于各批均摊值。少于 100 个样本时 P99 即最大值。
* 使用新 `-OutputPath` 保存一份 JSON。脚本不会覆盖原报告。测量时关闭 .NET 诊断，移除常见 GC 压测变量，拒绝带 WindAOT GC 统计的构建。暂停、分配量和锁等待应另做采样，避免混入性能结果。
