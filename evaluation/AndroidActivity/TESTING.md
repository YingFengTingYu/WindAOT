# Activity 导入回归

`verify-import.py` 从命令行调用 WindAOT，逐个运行 `--check --jobs 1`。
它会检查实际的分析结果、目标 ABI、入口 IL 和拒绝原因。无需 C++ 编译器、模拟器或设备。

需要 Python 3.10 及以上版本、.NET 11 SDK、WindAOT 与已安装的目标实现包。
用 [捕获说明](README.md) 生成 .NET 11 官方 `dotnet new android` 模板的
x86_64 Debug 输入。模板应保留默认的最低 API 24、单个布局和未签名的托管程序集。
APK 可使用 SDK 调试签名。

在仓库根目录运行以下示例。将工具、捕获目录和 Mono.Cecil 路径改为本机路径。
如果工具旁边已有 Mono.Cecil.dll，可以省略 `--cecil`。

~~~powershell
$test = 'evaluation/AndroidActivity/verify-import.py'
$out = Join-Path $env:TEMP ('activity-check-' + [guid]::NewGuid().ToString('N'))
python $test path/to/x64-capture $out --windaot path/to/windaot.dll --cecil path/to/Mono.Cecil.dll
~~~

`--windaot` 也接受可执行文件，默认使用 PATH 中的 windaot。`--cecil` 可使用 Android
工作负载的 `Microsoft.Android.Sdk.<系统>/<版本>/tools/Mono.Cecil.dll`。
请指定全新的输出目录。每个用例都有独立日志，成功的分析另存 summary.json 和
s0-bodies.tsv。原始程序集和资源只读。测试会临时编译一个小型托管工具，
使用本地 Mono.Cecil 生成独立的 IL 变体，不会执行应用代码。

基础组检查原始和重写后未改变行为的程序集，确认构造函数和 OnCreate 都有 IL。
反例包括架构或 API 不符、额外引用、清单和资源冲突、程序集版本不符、
JLO 和 typemap 错配、JNI 方法签名错误、缺少注册的 OnPause 回调、调用两次基类、
调用错误的基类方法，以及将 Activity 或 Bundle 保存到字段。只有退出码和预期诊断同时符合才算通过。扩展生命周期支持时，
请同步调整相应的反例，并另行验证设备上的回调次序和对象寿命。

## 可选的正例

- `--lifecycle <目录>` 使用[生命周期样例](LifecycleProbe/README.md)的捕获目录，
  核对 OnCreate 和另外六个生命周期回调均有原始 IL 方法体。

- `--anycpu <目录>` 使用同一个平台中立输入依次检查四个 Android ABI。可以在另一份
  未改动的模板上按 [捕获说明](README.md) 构建，额外传入 `-p:PlatformTarget=AnyCPU`，
  仍按实际 RID 捕获。该组要求 WindAOT 能找到每种 ABI 的实现包，包括 x86 的 Mono 包。
- `--two-layout <目录>` 传入另一份 x86_64 Debug SDK 捕获。应用在同一个 Activity 中
  使用静态 Choose 方法，并根据局部变量选择两个布局。测试要求分析报告包含 Choose
  的方法体。可在独立测试项目中复制 activity_main.xml 为 second.xml，在保留
  Activity 声明的情况下使用下列类成员，再通过 SDK 构建并捕获。

~~~csharp
static int Choose(int value) =>
    value > 0 ? Resource.Layout.second : Resource.Layout.activity_main;

protected override void OnCreate(Bundle? savedInstanceState)
{
    Bundle? saved = savedInstanceState;
    base.OnCreate(saved);
    SetContentView(Choose(1));
    int layout = Resource.Layout.activity_main;
    if (saved != null)
        layout = Resource.Layout.second;
    SetContentView(layout);
}
~~~

这两个参数可单独或同时使用。检查范围到静态编译分析为止，APK 的构建、安装、
窗口内容及输入交互需要另行验证。
