# dn2cpp 对照程序

> 这份历史说明省略了外部样例。当前可复现的步骤见 [legacy 文档](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。

在 Windows x64 上使用 [dn2cpp 564fa476](https://github.com/takuma-komatsu/dn2cpp/tree/564fa476f8d61ed9456810187c5aa089b540f98d) 的控制台后端。脚本校验上游源码 ZIP 的 SHA-256，在专用输出目录构建 CLI 和运行库，不修改上游或基准源码。输入与其他运行时共用同一份 net10.0 Release DLL。按[上游要求](https://github.com/takuma-komatsu/dn2cpp/blob/564fa476f8d61ed9456810187c5aa089b540f98d/README.md#quick-start)，`--auto-ref` 使用 .NET 11 的 CoreLib。结果包含运行库和代码生成差异，无法单独归因于 GC。

## 构建与核对

需要 PowerShell 7.4 以上、.NET 11 SDK、.NET 10 运行时、Visual Studio 的桌面 C++ 工作负载、Windows SDK、CMake 和 Ninja。以下命令从 WindAOT 根目录执行。已有冻结输入时可跳过第一条命令，给第二条命令加 `-FrozenRoot`，指向包含 `Micro/Micro.dll` 的目录。

```powershell
pwsh -File benchmarks/Build.ps1 -Suite Micro -Runtime Jit
pwsh -File benchmarks/dn2cpp/Build.ps1 -Suite Micro -Jobs 2
./benchmarks/Measure.ps1 -Manifest artifacts/dn2cpp/manifest.json -VerifyOnly
```

## 配置与限制

本机使用 SDK 11.0.101、CoreLib 11.0.1、MSVC 19.52.37032.0、CMake 4.3.1-msvc1 和 Ninja 1.13.2。Release 保留上游默认 `/O2`、`/MT`、`/fp:strict`、空引用检查和算术检查。控制台默认使用 Unity 分支的 BDWGC，收集时暂停所有线程。计时前检查环境变量没有开启 `DN2CPP_GC_INCREMENTAL` 或 `DN2CPP_GC_STATS`。

微基准保留 `Int128` 和默认 ILDiet。四项 `0 1 1024` 核对得到与 .NET 10.0.16 相同的摘要，按 fixed、dispatch、alloc、live 顺序为 `3845567086`、`1913093249`、`3830771976`、`3095219867`。默认规模也通过了 `-VerifyOnly`。
