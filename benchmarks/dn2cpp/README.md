# dn2cpp 对照程序

> 这份历史说明省略了外部样例。当前可复现的步骤见 [legacy 文档](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。

Windows x64 上用 [dn2cpp 564fa476](https://github.com/takuma-komatsu/dn2cpp/tree/564fa476f8d61ed9456810187c5aa089b540f98d) 的控制台后端。脚本校验源码 ZIP 的 SHA-256，在独立输出目录构建 CLI 和原生运行库，不修改上游源码。输入与其他运行时共用同一份 net10.0 Release DLL。按[上游要求](https://github.com/takuma-komatsu/dn2cpp/blob/564fa476f8d61ed9456810187c5aa089b540f98d/README.md#quick-start)，`--auto-ref` 使用 .NET 11 的 CoreLib。结果包含运行库和代码生成差异，无法单独归因于 GC。

## 构建与核对

需要 PowerShell 7.4 以上、.NET 11 SDK、Visual Studio 的桌面 C++ 工作负载、Windows SDK、CMake 和 Ninja。在 WindAOT 根目录运行。若已有冻结输入，只运行第二条命令并用 `-FrozenRoot` 指向包含 `Micro/Micro.dll` 的目录。

```powershell
pwsh -File benchmarks/Build.ps1 -Suite Micro -Runtime Jit
pwsh -File benchmarks/dn2cpp/Build.ps1 -Suite Micro -Jobs 2
$exe = "artifacts/dn2cpp/build-micro/dn2cpp-micro.exe"
foreach ($case in "fixed","dispatch","alloc","live") { & $exe $case 0 1 1024 }
```

输出目录默认为 `artifacts/dn2cpp`，可用 `-OutputRoot` 指定另一专用目录。`manifest.json` 包含绝对路径和输入、可执行文件的 SHA-256，供基准驱动读取。使用新的输入或工具链时，另选输出目录以保留旧结果。

本机使用 SDK 11.0.101、CoreLib 11.0.1、MSVC 19.52.37032.0、CMake 4.3.1-msvc1 和 Ninja 1.13.2。Release 保留上游默认 `/O2`、`/MT`、严格浮点模式、空引用检查和算术检查。控制台默认使用 Unity 分支的 BDWGC，收集时暂停所有线程。计时前检查环境变量没有开启 `DN2CPP_GC_INCREMENTAL` 或 `DN2CPP_GC_STATS`。

四项功能核对均与 .NET 10.0.16 一致。上述命令输出 `WAB1`，依次得到摘要 `3845567086`、`1913093249`、`3830771976`、`3095219867`，本机计时频率为 10,000,000 Hz。单批结果仅供校验。
