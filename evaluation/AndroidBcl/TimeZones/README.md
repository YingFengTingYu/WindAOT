# Android 时区回归

[TimeZones.csproj](TimeZones.csproj) 生成一份 `net11.0` 的 `TimeZones.dll`。控制台 APK 和 shell 使用同一个 [Main](Program.cs)。所有时间均为固定值，程序不写系统设置、时区或环境变量，也不需要网络、权限或附带数据文件。

| Main 第一个参数 | Android 导出选项 | Android 预期 | Windows x64 CoreCLR 11.0.1 实测 |
| --- | --- | --- | --- |
| `full` 或省略 | `--invariant-globalization false` | 38 | 38 |
| `invariant` | `--invariant-globalization true` | 38 | 42 |
| `utc-only` | 以上任一选项再加 `--feature System.TimeZoneInfo.Invariant true` | 21 | 两种设置均为 21 |

参数仅选择断言。第二个参数可传入预期的本地时区 ID，例如普通模式传设备当前非空的 `persist.sys.timezone`，仅 UTC 模式传 `UTC`。省略时仍检查本地 ID 非空、冬夏两个时刻的偏移和往返，但无法区分系统本来就是 UTC 与本地 ID 获取失败后回退到 UTC。成功打印 `TimeZones PASS <数量>` 并返回 0，断言失败返回 1，参数错误返回 2。

## 主机复现

在仓库根目录用 PowerShell 7 和 .NET SDK 11.0.101 执行。单独为每个进程选择 runtimeconfig，不修改机器的时区。下例使用 Windows 的 ICU 路径。

```powershell
$w = Join-Path $env:TEMP ("windaot-timezones-" + [guid]::NewGuid())
$project = "evaluation/AndroidBcl/TimeZones/TimeZones.csproj"
dotnet build $project -c Release --artifacts-path "$w/build" -o "$w/il"
if ($LASTEXITCODE) { throw "Build failed" }
$app = "$w/il/TimeZones.dll"
foreach ($inv in $false,$true) {
    foreach ($utc in $false,$true) {
        $cfg = Get-Content "$w/il/TimeZones.runtimeconfig.json" -Raw | ConvertFrom-Json -AsHashtable
        $cfg.runtimeOptions.configProperties["System.Globalization.Invariant"] = $inv
        $cfg.runtimeOptions.configProperties["System.TimeZoneInfo.Invariant"] = $utc
        $path = "$w/$inv-$utc.runtimeconfig.json"
        $cfg | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $path
        $mode = if ($utc) { "utc-only" } elseif ($inv) { "invariant" } else { "full" }
        dotnet exec --runtimeconfig $path $app $mode
        if ($LASTEXITCODE) { throw "Failed $mode" }
    }
}
```

主机本地 ID 为 `China Standard Time`。默认配置下误传 `invariant`、`utc-only` 或 `full UTC` 均实测失败。Windows 在全球化不变模式下不能将两个 IANA ID 映射到注册表，额外 4 项断言分别检查 `Find` 和 `TryFind` 拒绝这两个 ID，随后检查 Windows 原生 ID 的规则。Android 两种全球化模式始终要求按 IANA ID 查找成功。Windows 主机的历史夏令时规则也不同，上海 1991 年 7 月为 UTC+08，Android 按 IANA 要求 UTC+09。主机结果不代表目标设备执行。

## Android 复现

将 `$tool` 和 `$pack` 分别设为本地 `windaot.dll` 和 Android 运行时包的路径。以下命令沿用上面的 `$w` 和 `$app`。若在 x86 上测试完整模式，需要包含[全球化原生库](../Security/README.md)的包。

```powershell
$target = @("--platform","android","--abi","x86_64","--min-os","24","--runtime-pack",$pack)
dotnet $tool $app @target --invariant-globalization false --android-project "$w/full"
dotnet $tool $app @target --invariant-globalization true --android-project "$w/invariant" --android-argument invariant
dotnet $tool $app @target --invariant-globalization true --feature System.TimeZoneInfo.Invariant true `
    --android-project "$w/utc-only" --android-argument utc-only --android-argument UTC
```

APK 后续步骤见[Android 工程说明](../../../docs/ANDROID.md)。已有 shell 宿主时，使用对应导出选项并将表中的参数直接传给程序。不要给 shell 进程另设 `TZ`。若有独立的设备本地 ID 读数，建议向 `full` 和 `invariant` 显式传入模式及该 ID。

## Android 执行结果

Windows 宿主的官方 API 35 x86_64 模拟器报告 `persist.sys.timezone=Asia/Shanghai`。NDK r27d 按 API 24 构建并验证 ELF 后，用 AndroidLauncher 分别运行三个新进程。完整 ICU 第一版在第 14 项之后的 IANA 到 Windows 映射失败。原生成代码在两个内部转换方法中都把全球化不变模式视为真。

修复仅放开带 ICU 的 Android CoreLib 转换路径。重建后两个强导入 `GlobalizationNative_IanaIdToWindowsId` 和 `GlobalizationNative_WindowsIdToIanaId` 都由同 ABI 的锁定全球化库提供。完整模式 38 项、全球化不变模式 38 项、仅 UTC 模式 21 项全部通过，退出码均为 0。后三次校验了期望时区 ID，分别为 `Asia/Shanghai`、`Asia/Shanghai` 和 `UTC`。仅 UTC 与全球化不变模式使用各自的导出，均不携带 ICU 库。

## 依据和范围

本探针是按 .NET 11 锁定版本 `ee358105` 编写的定向断言，没有运行完整 xUnit 套件。它对照了[本地往返和 UTC 查询](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Runtime/tests/System.Runtime.Tests/System/TimeZoneInfoTests.Common.cs#L69-L103)、[纽约重复时刻](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Runtime/tests/System.Runtime.Tests/System/TimeZoneInfoTests.cs#L3379-L3394)、[仅 UTC 时区](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Runtime/tests/System.Runtime.Tests/System/TimeZoneInfoTests.Invariant.cs)和[非法 ID 的返回语义](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/TimeZoneInfo.cs#L540-L567)。历史规则依据 IANA 的[北美](https://data.iana.org/time-zones/tzdb/northamerica)与[亚洲](https://data.iana.org/time-zones/tzdb/asia)数据，覆盖美国 2006 至 2007 年规则变化、春季跳时、秋季重复时刻和中国 1991 至 1992 年夏令时变化。

* [全球化不变模式](https://learn.microsoft.com/dotnet/core/runtime-config/globalization#invariant-mode) 禁用依赖 ICU 的 [IANA 与 Windows ID 转换](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/TimeZoneInfo.FullGlobalizationData.cs#L10-L53)。独立的 [System.TimeZoneInfo.Invariant](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/TimeZoneInfo.cs#L63-L64) 决定系统时区是否仅有 UTC。WindAOT 的 `--feature` 折叠该属性，不写 AppContext。
* [Android CoreLib](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/TimeZoneInfo.Unix.Android.cs#L126-L159) 通过 [System.Native](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/System.Native/pal_datetime.c#L47-L59) 获取 `persist.sys.timezone`，[WindAOT PAL](../../../runtime/core/platform/posix/dn2cpp_system_native.cpp#L1808-L1818) 采用同一属性。读取失败时 CoreLib 回退到 UTC。[托管时区规则](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/TimeZoneInfo.Unix.Android.cs#L202-L245) 先尝试 `ANDROID_TZDATA_ROOT` 和 `ANDROID_RUNTIME_ROOT` 下的 `etc/tz/tzdata`，缺省根分别为 `/apex/com.android.tzdata` 和 `/apex/com.android.runtime`。之后尝试 `$ANDROID_DATA/misc/zoneinfo/tzdata`、`$ANDROID_ROOT/usr/share/zoneinfo/tzdata`。
* [本地 DateTime 转换](../../../runtime/core/intrinsics/dn2cpp_system_datetime.cpp#L584-L645) 使用 [Bionic 的本地时间函数](../../../runtime/core/platform/posix/dn2cpp_pal_posix.cpp#L498-L519)，32 位使用 `localtime64_r` 和 `mktime64`。在 [API 24](https://github.com/aosp-mirror/platform_bionic/blob/android-7.0.0_r1/libc/tzcode/localtime.c#L2453-L2456)、[27](https://github.com/aosp-mirror/platform_bionic/blob/android-8.1.0_r1/libc/tzcode/bionic.cpp#L201-L210)、[28](https://github.com/aosp-mirror/platform_bionic/blob/android-9.0.0_r1/libc/tzcode/bionic.cpp#L202-L211)、[29](https://github.com/aosp-mirror/platform_bionic/blob/android-10.0.0_r1/libc/tzcode/bionic.cpp#L201-L229) 所查 AOSP 版本中，Bionic 优先查找 `misc/zoneinfo/current/tzdata`，托管列表没有 `current` 子目录。只有本机存在不同规则的更新时，这一差异才可能影响本地转换。[Android 10 起引入 APEX 更新](https://source.android.com/docs/core/ota/modular-system/timezone)，[API 34 的 Bionic](https://github.com/aosp-mirror/platform_bionic/blob/android-14.0.0_r1/libc/tzcode/bionic.cpp#L221-L235) 依次使用时区 APEX 和系统副本。本探针没有安装时区更新，也不验证热更新或本地化显示名。
