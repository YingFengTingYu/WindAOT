# Windows 入口与前台线程

[同一份源码](Program.cs)默认在 MTA 运行，`-p:WindowSta=true` 给入口添加 `[STAThread]`。程序要求收到一个含空格的参数 `entry 0` 或 `entry 17`。入口同时检查托管单元类型和 `CoGetApartmentType`。原生限定符为 6 时单独报告应用 STA。单元类型不能证明窗口可见或消息循环仍在工作。

一个后台线程进入无限等待。主线程强制执行一次 `Thread.Sleep(1)`，观察到它处于 `WaitSleepJoin` 后启动默认前台线程，直接返回，不调用 `Join`。前台线程观察到入口线程转为后台或停止后再等待 200 毫秒，然后写入标记。这个延迟用于暴露过早关停，入口返回的依据是线程状态。`ProcessExit` 检查前台标记以及 `Environment.ExitCode`。

## CoreCLR 对照

在 Windows 仓库根目录运行 `py -3 -B evaluation/WindowsApps/EntryLifetime/check.py`。脚本用独立临时目录构建，按顺序核对标准输出，要求标准错误为空，单次运行限时 30 秒。结束后移除临时输出。

本机 Windows x64、SDK 11.0.101、CoreCLR 11.0.1 下，两种入口的 0 和 17 各运行三次，12 次进程码均等于请求值。每种入口另测无参数和拆开的两个参数，均返回 11。传单个非法参数 `entry 1` 返回 12。这 6 次均无输出。

## 打包应用判据

分别执行以下构建，切换 `$sta` 后使用新的输出目录。按[打包说明](../README.md)以输出 DLL 作为入口构建，开启 `--diagnostics`。本探针不需要投影、图形表面或托管视图。

```powershell
$sta = 'true'
$work = Join-Path $env:TEMP ([guid]::NewGuid())
dotnet build evaluation/WindowsApps/EntryLifetime/EntryLifetime.csproj -c Release -m:2 `
    "-p:WindowSta=$sta" --artifacts-path "$work/obj" -o "$work/il"
```

普通诊断激活传 `-Arguments 'entry 0'`，省略 `-View` 和 `-Probe`。预期 `windaot-stdout.txt` 严格按以下顺序出现五行，STA 的首行改为 `PASS STA` 或 `PASS application STA`。

```text
PASS MTA
PASS background waiting
PASS returning 0
PASS foreground after Main
PASS ProcessExit
```

另用 `-Arguments 'entry 17'` 检查第三行和 `windaot-result.txt` 都报告 17。[激活脚本](../Activate.ps1)会将非零入口判为失败，应单独核对保存的文件和回执。只看到脚本失败不能证明负例通过。返回 18 表示关停事件未观察到前台标记或退出码不符。13–16 和 19 表示线程属性或 COM 检查失败。

按实际进程码另报宿主结果，保留超时、异常和入口返回值的差异。入口返回 0 而系统进程码为 1 时，不能标作正常退出。测试后台线程不阻止退出，但未覆盖前台线程从 STA 请求 UI 回调的场景。若在窗口线程上同步等待前台线程，需要另测此时调度器仍能处理 UI 请求。

## 本机签名运行

[包和激活记录](windows.json)保留了修复前的一次 UWP x64 MTA 对照。同一个输入 DLL 在前台标记前触发了 `ProcessExit`，入口和进程均返回 18。Store 8.1 的排查还观察到两处停滞，分别发生在 STA 上的 CRT 定时等待和短休眠。现在两处均复用定时 `Join` 的系统条件变量，休眠按单调时钟重算剩余时间。此改动未替换其他同步原语的定时等待。

Windows 11 上对 UWP、Store 8.0 和 8.1 的 x86 和 x64 分别运行 STA、MTA 的两种合法参数。另将 Store 8.1 STA 的 x64 返回 0 和 x86 返回 17 各重复三次。30 次均核对签名前后的包内容、进程身份、AppContainer 令牌、逐行输出、空标准错误、入口结果和包移除。

| 请求返回值 | 入口与顺序匹配 | 进程码 0 | 进程码 1 | 进程码 17 |
| --- | ---: | ---: | ---: | ---: |
| 0 | 15/15 | 3 | 12 | 0 |
| 17 | 15/15 | 3 | 12 | 0 |

仅首行的 3 次进程码 0 符合正常退出条件。第二行的 15 次激活回执均为 `passed=false`，都按预期保存了入口码 17，系统进程码未保留该值。这里没有验证 Windows 8.x 原系统、ARM 和手机部署，也没有验证托管视图或 Direct3D 入口。
