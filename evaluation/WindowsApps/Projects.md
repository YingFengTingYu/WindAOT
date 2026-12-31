# 现代 UWP 原项目验证

[2026-12-31 记录](projects-20261231.json) 包含 17 个项目包、8 个专项 DLL 包。Windows 11 10.0.26300.0 上共激活 20 个 x86/x64 包，均核对了进程包身份并撤销本次注册。ARM 的 5 个包只通过了交叉构建和静态检查。包未签名，使用 MakeAppx 解包并在本机开发注册。

| 输入 | 目标 | 结果 |
| --- | --- | --- |
| Visual Studio 18 的 CoreWindow、XAML 空项目 | .NET 10 和 11，各自 x86、x64 | 8 个窗口均出现。XAML 的每个包均含两个 XBF 及 PRI |
| 同一对模板 | .NET 10 ARM64 | 2 个 AppX，SDK 26100 |
| CoreWindow | .NET 10 和 11 ARM32 | 3 个 AppX，SDK 22621，见下文 |
| [Contracts](Contracts/Contracts.csproj) | .NET 11 x86、x64 | 两个包均记录 AppContext、反射注解与描述文件、视图和分发循环的 4 条成功输出 |
| 现有 WindEngine 示例和游戏 | .NET 10 x64 | 2 个包均完成启动、渲染、输入及关闭测试 |
| ComTrackerCalls、ComTrackerRcw、ComWeakRcw、UwpFiles | .NET 11 DLL，各自 x86、x64 | 8 个包的 Main 均返回 0，覆盖 COM 身份、引用和清理、LocalFolder、读写和递归枚举 |

[复核程序](evidence.py) 对照原生 PE、导入、包和激活时的哈希，逐个检查项目载荷、清单中的入口及 CPU、资源和窗口截图。项目包中只有一个原生可执行文件。原项目自己负责窗口循环。这 12 个窗口收到系统关闭请求后进程退出码均为 1，退出时间早于移除注册。此项不推断 Main 的返回值，参见[与微软原版的对照](WindowClose.md)。

## 托管阶段和反射

`modern.py` 只展开本机 VS 模板参数。.NET 10 使用模板原始 TFM，.NET 11 通过 `--framework net11.0` 显式调整。26100 的目标使用 v145，最低系统为 10.0.19041.0。保留应用的 Windows 引用、CsWinRT 生成器、`PublishAot` 与 ILLink。临时 MSBuild 目标在 `NativeCompile` 接管输出，WindAOT 用锁定的 .NET 11.0.1 实现完成原生编译。没有运行 ILC，也不将 SDK 的托管运行时装入 AppX。

[CsWinRT 的 AOT 约定](https://github.com/microsoft/CsWinRT/blob/ff5227a4ffca06dfa6de8ca0a5c127c04f294291/docs/aot-trimming.md) 依赖生成的 RCW 工厂、CCW 虚表、类型查找和注解。ILLink 之后 WindAOT 仍会独立做可达性分析。原先的分析按程序集名称前缀筛掉了部分第三方元数据，且在读取已知特性、未知提供者时可能遗漏构造方法和参数的保留要求。现在通过锁定包成员判断框架边界，保留依赖特性，让两轮分析均能处理注解。`RdXmlFile` 在中间阶段保留指定的程序集，最终按相应成员应用指令。详见[通用反射测试](../ProjectionContracts/README.md)和[跟踪引用的限制](../../docs/WIND.md)。没有按投影类型生成额外根列表。静态分析仍报告未识别的反射位置，验证限于实际执行的路径。

## ARM32

本机 .NET SDK 11.0.101 没有 `win-arm` 的自包含发布资产。只传 RID 或跳过运行时包下载不够，后一种方式可能使 ILLink 没有 CoreLib 输入。WindAOT 对这个目标先解析内置或显式外部 BCL，将核验过的程序集和 `RuntimeList.xml` 放入临时目录。通过 SDK 的 [KnownRuntimePack 选择](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/sdk/src/Tasks/Microsoft.NET.Build.Tasks/ProcessFrameworkReferences.cs#L695-L770) 与[包搜索路径](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/sdk/src/Tasks/Microsoft.NET.Build.Tasks/ProcessFrameworkReferences.cs#L1115-L1159) 将它提供给 MSBuild 子进程。发布后检查传给 ILLink 的 CoreLib 路径和哈希，原生阶段复用同一选择。无需写入已安装 SDK。入口由 WindAOT 提供。

[专项脚本](Test-ArmProject.ps1) 检查模板的所有源文件哈希、项目配置和包内容。使用 v143 的 ARM Store CRT、Microsoft.Windows.SDK.CPP 与其 arm 库 10.0.22621.3233，以及匹配的 VCLibs。参数路径指向本机有权使用的组件。

```powershell
$params = @{
    Tool = $tool
    Template = $coreTemplate  # BlankCoreApplication.vstemplate
    VcTools = $vcTools       # VC\Tools\MSVC\14.44.35207
    SdkRoot = $sdkRoot       # Microsoft.Windows.SDK.CPP 包的 c 目录
    SdkLibRoot = $armLib     # Microsoft.Windows.SDK.CPP.arm 包的 c 目录
    Vclibs = $vclibsArm      # Microsoft.VCLibs.arm.14.00.appx
}
./evaluation/WindowsApps/Test-ArmProject.ps1 @params -Out "$dest\arm10"
./evaluation/WindowsApps/Test-ArmProject.ps1 @params -Out "$dest\arm11" -Framework net11.0 `
    -ExternalRuntimePack $lockedExternalArm
```

前两次验证使用 `PublishAot=true`，分别选择内置和显式外部 BCL。第三次在单独的 .NET 10 模板副本只将 `PublishAot` 改为 `false`，同样成功打包。这三个包使用的 CoreLib 哈希相同。模板只附带 x86、x64、ARM64 发布配置，所以 SDK 报告缺少 `win-arm.pubxml` 的 NETSDK1198 警告。命令行指定了 Release 和 win-arm。本机 VS 18 的现代 XAML 构建任务明确拒绝 22621，要求至少 26100。本机 26100 SDK 缺少 ARM32 导入库。未验证现代 XAML ARM32。

## 现有应用

测试使用隔离源副本、独立包身份和独立应用数据。两个项目均为 `net10.0-windows10.0.26100.0`，最低 10.0.19041.0，使用自己的 MSBuild 清单和图标生成目标。下列选项只读取项目已有的生成结果。实际导出和原生构建步骤见[通用说明](README.md#从现代-net-uwp-项目到-appx)。

```powershell
$custom = @('--uwp-msbuild','dotnet','--uwp-manifest','@_WindGeneratedUwpManifest',
            '--uwp-assets','@_WindUwpGeneratedIcons')
dotnet $tool $helloProject --windows-model uwp --target x64 @custom `
    --windows-package WindAOT.Test.Uwp.Hello.1231 -o "$dest\hello"
dotnet $tool $gameProject --windows-model uwp --target x64 @custom `
    --uwp-resources '@_WindUwpTitleList' --windows-package WindAOT.Test.Uwp.LocalGame.1231 -o "$dest\game"
```

- WindEngine `Hello.Uwp` 使用 `f36ebb604ea124667800d56c6fc3676657feec75` 的源副本。36,126,806 字节的 AppX 显示 2048 × 1536 多语言画面。在确认前台窗口后发送右方向键按下和释放，静态画面前后哈希相同。另一次仅在临时生成的 C++ 加入观察点，记录到按键 39 的按下和释放均入队。该观察点不在最终包中。最终项目静态复查报告了 91 个未识别的反射位置。默认值警告仅涉及[省略的 JSON 热重载登记](../../docs/BCL.md) `JsonSerializerOptions.TrackOptionsInstance`。
- `PvZLastStand.Uwp` 的副本以 `761319f883e191511ca141416d37300854ab295f` 加上 `2fe148a8cea46fdee5afeb6ed0f22558d1b68f06` 唯一变动的 `platforms/Directory.Build.targets` 复现该版本。项目实际仍使用 `PublishAot=true`。251,198,006 字节的 AppX 包含 237 个资源包、2 个目录文件和 7 个图标，另有 4 个 .resw 编入 PRI。窗口位于前台时用 F2 切换中英文、Enter 进入开场和关卡，再按右方向键和空格，观察到转向与射击。记录包含 7 帧的哈希。没有提交源码副本、游戏资源、截图或存档。

复核时可通过 `Activate.ps1 -View -Capture -ViewAction` 给窗口对象传入操作，`PressKey` 的第二个参数为按下毫秒数，`CaptureFrame` 记录指定阶段的帧。激活和输入检查使用已验证的目标进程与前台窗口。
