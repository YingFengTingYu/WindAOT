# WindAOT.Android 窗口接口

这个 `net11.0` 类库让普通 .NET 可执行程序使用 WindAOT 的 Android 窗口宿主。项目引用 [WindAOT.Android.csproj](WindAOT.Android.csproj)，导出时指定 `--android-project` 和 `--android-window`。最低 API 为 24。编译托管代码不需要 Android 工作负载或额外的 NuGet 包。构建 Android 工程仍需要对应 ABI 的实现程序集、Android SDK 和 NDK。

`Main` 在工作线程执行。宿主用三个 `__Internal` 静态入口提供事件、命令和 RGBA 画面。调用者不接触 JNI 对象或原生窗口指针。请在一个线程消费事件，让 UI 线程继续处理生命周期回调。

## 读取事件

~~~csharp
using WindAOT.Android;

char[] buffer = new char[AndroidWindow.MaxTextLength];
WindowResult result = AndroidWindow.Poll(out WindowEvent e, buffer, 100);
if (result == WindowResult.Event)
{
    string text = new string(buffer, 0, e.TextLength);
    // 在下一次 Poll 前保存需要的内容。
}
~~~

超时参数以毫秒计。0 立即返回，-1 无限等待，正数最多为 60000。返回 `WindowResult.Success` 代表本次等待超时。返回 `BufferTooSmall` 时，事件仍排在队首，`TextLength` 提供所需容量。换足够长的缓冲区后用超时 0 重试。文本上限为 16384 个 UTF-16 码元，长度不包括终止符，内容可包含零字符或代理对。无文本缓冲区时可以传 `null`。

每个事件提供 `Kind`、当前 Activity 的 `Token`、画面代号 `Generation`、四个整数和文本长度。没有画面时代号为 0。

| Kind | A | B | C | D | 文本 |
|---|---|---|---|---|---|
| Created | 恢复状态为 1 | | | | |
| Started、Resumed、Paused、Stopped | | | | | |
| Destroyed | 配置更改为 1 | | | | |
| Focus | 获得焦点为 1 | | | | |
| SurfaceAvailable | 宽 | 高 | 平台像素格式 | | |
| SurfaceLost | | | | | |
| Touch | 按下 0、抬起 1、移动 2、取消 3 | 指针编号 | 横坐标 | 纵坐标 | |
| Key | 按下 0、抬起 1 | 键码 | Unicode 值 | 重复次数 | |
| Text | 选区起点 | 选区终点 | 组合起点 | 组合终点 | 完整输入 |
| EditorAction | 输入法动作 | 键码或 0 | | | 完整输入 |
| Permission | 请求编号 | PermissionResult | WindowCommand | | 权限名 |
| CommandResult | 请求编号 | 接受为 0，拒绝为负值 | WindowCommand | | |
| Overflow | 丢失事件数 | | | | |

触摸坐标采用 SurfaceView 的物理像素。选区和组合位置按 UTF-16 码元计，无位置时为 -1。连续的同指针移动事件可能合并。

队列最多保存 256 个事件。满时优先丢弃触摸移动，其次是其他触摸、按键、文本和编辑动作，尽量保留生命周期、画面和命令结果。同一优先级先丢弃最旧的事件。短缓冲读取保留的队首不会被淘汰。

收到 `Overflow` 后应继续读取。下次有效轮询会先交付一个真实事件，期间新丢失的数量留到后续报告。丢失事件可能包括按下或抬起，应用应取消未完成的手势，不能假定先前保存的状态仍与宿主一致。

## 发送命令

`AndroidWindow.Send(token, command, request, text)` 要求请求编号为正数。`Success` 仅表示命令已投递。根据令牌和请求编号匹配结果。收到 `Destroyed` 后结束该令牌下的所有未完成请求。重建 Activity 时用新 `Created` 事件的令牌。

- `ShowIme` 接受单行初始文本，`HideIme` 和 `Finish` 不带文本。硬件回车可能同时触发键盘和编辑动作，应用应避免重复提交。
- `CheckPermission` 和 `RequestPermission` 使用完整权限名。导出时每项声明一次 `--android-permission`。检查不会弹出授权窗口。只有相应的 `Permission` 事件报告 `Granted` 才表示获准。请分别处理 `Denied`、`NotDeclared`、`Busy`、`Canceled`、`Unsupported` 和 `PlatformFailure`。

## 提交画面

在收到 `SurfaceAvailable` 并恢复前台后，调用 `AndroidWindow.Present(token, generation, rgba, width, height, strideBytes)`。每像素四字节，顺序为 R、G、B、A，使用不透明的 A 值 255。严格采用事件的宽高，行跨度至少为宽度的四倍。调用返回后即可复用数组。

遇到 `SurfaceLost`、`Stale` 或 `SurfaceUnavailable` 时停止使用旧画面参数。等待当前画面有效再提交。后台或繁忙时可能收到 `Busy`。其他错误包括 `InvalidArgument` 和 `SystemFailure`。完整示例见 [AndroidWindow 回归](../../evaluation/AndroidWindow/README.md)。
