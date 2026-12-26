# Windows 同源基准

> 这份历史说明省略了外部样例。当前可复现的步骤见 [legacy 文档](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。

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

同一个编译器可以单独比较堆的两项优化。`-Heap System` 同时禁用小对象复用和内部根范围筛选。`Pool` 和 `Range` 分别只启用一项，`PoolAndRange` 同时启用两项。`Default` 使用生成工程的默认值。实际选项记录在清单的 `cpp.options` 下。

下面用同一份 IL 比较两组 EXE，再单独构建带 GC 计数的版本。先执行上面的双项目构建，或者把 `$frozen` 指向现成的输入目录。

```powershell
$base = 'benchmarks/artifacts/both-x64'
$next = 'benchmarks/artifacts/other-x64'
./benchmarks/Build.ps1 -Suite Both -Runtime WindAot -WindName WindOther -Tool path/to/WindAOT.dll -FrozenRoot "$base/il" -OutputRoot $next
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
