# Phone 8.0 原生 ARM XAP 运行记录

## 存储与终结器的隔离诊断

[这两次 WPR 记录](phone-diagnostic-20261231.json) 只适用于临时变体。VC11 和 VC12 支持 `std::call_once`，WPR 0.2.25 会将旧 CRT 的 `_Call_onceEx` 当作默认空操作。队列初始化回调因此可能缺失，单看退出码会误判结果。为分离此限制，诊断包暂时使用了 C++11 局部静态初始化。公共 GC 已恢复原来的 `std::call_once`，正式 XAP 在[正式包记录](storage-20261231.json)中只计交叉构建。

- 临时 WindowsStorage 包执行两个独立目录游标、读写与删除。WPR 对目录句柄的信息查询返回错误 6，按路径查找可以枚举。宿主核对了最终目录和 81 个文件的内容。
- 临时 WindowsFinalizers 包执行四线程终结器测试。两次都有 Main 返回 0 的文件标记及 `CoreApplication.Exit()`，无来宾绘图。WPR 仍为 `__wgetmainargs`、`_wfreopen_s` 提供默认行为。没有据此判断微软原生 CRT 或真实手机上的运行情况。
- 两份临时包的托管输入与相应正式包相同，原生映像和包哈希不同。记录中列出 GC 源文件、原始日志和隔离差异的 SHA-256。原始日志及差异保存在本机 `artifacts/windows-apps/verification-20261231/wpr-local-static-only`，不参与生产构建。

复核仅在独立导出副本中进行。对照诊断记录中的源文件哈希，在副本的 `native` 目录应用本机保存的 `diagnostic-only.diff`（以 `runtime/core/dn2cpp_gc.cpp` 为相对路径），然后用 Phone 8.0 历史工具链构建诊断 XAP。以下检查会拒绝不匹配的 GC 源文件以及未执行初始化回调的兼容层默认行为。

```powershell
python -B evaluation/WindowsApps/phone_runner.py --wpr $wprFolder `
  --storage $storageDiagnosticExport --finalizers $finalizerDiagnosticExport `
  --out "$dest\wp80-diagnostic"
```

## 常规验证

[2026-12-31 结果](phone-runner-20261231.json) 来自 Windows 11 build 26300 上的 [Windows Phone Runtime 0.2.25](https://github.com/Bubbleshum/WPR/releases/tag/v0.2.25)。它能运行 [WP8 Modern Native ARM 程序](https://github.com/Bubbleshum/WPR/blob/1412ac8f556d544d2da7920cc43491c7b993705e/Docs/ReleaseNotes/0.2.04-full.md)。本机没有可用的微软 XDE 环境。这次只在第三方兼容层执行解包后的 ARM 映像，未验证系统安装、签名、商店、真实手机、x86 XDE、Phone 8.1 WinRT 或 Windows 10 Mobile。

| 输入 | 执行结果 | 1280 × 768 宿主画面 |
| --- | --- | --- |
| 微软 Phone 8.0 Direct3D 原版模板 | 到达 60 帧测试上限，捕获到两个异常 | 仅见清屏色，无法确认立方体渲染 |
| [WindowsProbe](Managed/Program.cs) | 1 帧，Main 返回 0 | 采样得到 15,360 种颜色，中心 RGBA 为 48、127、126、255 |
| [FrameProbe](Frames/Program.cs) 工作线程 MTA | 24 帧，Main 返回 0 | 24 种预期绿色通道值均出现 |
| FrameProbe 窗口线程 STA | 24 帧，Main 返回 0 | 24 种预期绿色通道值均出现 |

模板的 XAP 和可执行文件与[构建审计](verified-20261231.json)一致，包中有两个编译后的着色器。WPR 日志出现捕获的 `InvalidArgumentException` 和 `NullReferenceException`。从同一映像的链接映射看，首个异常的地址 `0x004047A2` 位于 `DataReader::FromBuffer`，其调用方位于异步读取着色器的回调。这项限制也适用于判断其他使用该 API 的程序。

先前[同一探针的旧包](https://github.com/YingFengTingYu/WindAOT/blob/9888b37b36c0ec2997498572cb8a989dd0e53c1b/evaluation/WindowsApps/verified-20261231.json)在 WPR 中尚未呈现首帧就以 `_exit(1)` 结束。单独测试也发现，直接更新交换链缓冲区可以完成 24 次 Present 而画面全黑。当前原生宿主用 [ProcessOneAndAllPending](https://learn.microsoft.com/en-us/uwp/api/windows.ui.core.coreprocesseventsoption?view=winrt-26100) 分发事件，到窗口关闭或 Main 返回为止。BGRA 像素先上传到独立纹理，再用所选 SDK 编译的 9_3 着色器绘制到交换链。所有使用 `WindowsSurface` 的目标共享相同路径。原项目管理的 CoreWindow 和 XAML 保留自己的图形设备。

## 判定方式

[复核脚本](phone_runner.py) 使用包构建记录复查 PE、架构、包内映像和 Manifest 中的 DefaultTask，再将原始可执行文件交给 WPR。每例单独解包并使用独立数据目录。宿主每隔 8 像素取样一次，宿主重绘次数与来宾的 Present 次数分别记录。为兼容合帧，自动检查至少 3 个符合渐变的不同帧值。实际采样集合保存在 `observedGreens`。

三个 WindAOT 包都写入了值为 0 的 `windaot-result.txt`，WPR 日志记录来宾调用了 `CoreApplication.Exit()`，没有触发帧数上限或未处理的陷阱。兼容层对 `__wgetmainargs` 和两次 `_wfreopen_s` 使用默认处理，无法据此验证标准输出重定向。测试独立检查来宾结果文件、退出原因、帧数和像素。宿主 dotnet 进程退出码不能代替这些证据。

[另两项无显示测试](phone-abi-20261231.json) 使用原始数组与结构体程序。两项都有 `PropertyValue` 工厂激活记录，Main 返回 0，无来宾绘制。数组测试还成功使用了 DataWriter 和 DataReader 的内存缓冲区路径，这与原版模板异步打开文件的路径不同。WPR 日志将 `ICoreApplication::Run` 的部分处理和 `ICoreWindow::add_Closed` 列为未实现。只验证启动及主动返回，未验证手机的系统关闭和恢复事件。

## 复现

在受信任的本地工作区按[工具链说明](README.md)准备 WindAOT、WindowsProbe、微软模板和 Phone 8.0 开发工具。另需 Windows x64 的 .NET 10 运行时和本地 WPR 0.2.25 文件夹。原始发行文件 `WPR-Setup-0.2.25.exe` 的 SHA-256 为 `c9fe6c0feb19df3f086ecced7424e7c53562ffb608064d3b756151e5f7abd913`。本次核对了发行摘要，使用解出的组件，未运行安装程序。测试驱动仅在开发机引用 WPR 的 FNA 图形组件来观察像素。WindAOT 产品及 XAP 均不包含 WPR、XNA 或托管宿主。仅使用你信任的本地程序和依赖。

```powershell
python -B evaluation/WindowsApps/stock.py --model phone80 --sdk 8.0 --arch arm32 `
    --kits $kitParent --template $vstemplate --output "$dest\stock80"
dotnet build evaluation/WindowsApps/Frames -c Release -o "$dest\mta"
dotnet build evaluation/WindowsApps/Frames -c Release -p:WindowSta=true -o "$dest\sta"
$metadata = Join-Path $kitParent 'Windows Phone Kits\8.0\Windows MetaData\Windows.winmd'
foreach ($variant in 'probe','mta','sta') {
    $name = if ($variant -eq 'probe') { 'WindowsProbe' } else { 'FrameProbe' }
    $export = "$dest\wp80-$variant"
    dotnet "$dest\tool\windaot.dll" "$dest\$variant\$name.dll" --platform windows --target arm32 `
        --windows-model phone80 --windows-sdk 8.0 --winmd $metadata --compact-console `
        --windows-package WindAOT.Test.p80.arm32.universal -o $export
    python -B "$export\windows\build.py" --kits $kitParent --arm-compiler $armCompiler --diagnostics --jobs 4
}
python -B evaluation/WindowsApps/phone_runner.py --wpr $wprFolder --stock "$dest\stock80" `
    --probe "$dest\wp80-probe" --mta "$dest\wp80-mta" --sta "$dest\wp80-sta" --out "$dest\wp80-run"
```

`$armCompiler` 指向 v143 的 Hostx64/arm/cl.exe。微软原版模板使用 VC11。WindAOT 使用现代 ARM C++ 前端配合历史 Phone 8.0 的头文件、链接器、导入库、CRT 和打包任务。输出目录包含 `phone-runner.json` 以及每例的 `runner.log` 和数据文件。

对 `Arrays` 和 `Structures` 分别生成相同参数的诊断版 WP8 ARM 包后，传入各自的导出工程根目录即可独立复核。

```powershell
python -B evaluation/WindowsApps/phone_runner.py --wpr $wprFolder `
    --abi "$dest\wp80-arrays" "$dest\wp80-structures" --out "$dest\wp80-abi"
```
