该项目已启用 WindAOT Android 窗口宿主 v1。主线程维护 SurfaceView、输入法和权限请求，
托管 Main 在工作线程上轮询事件。窗口和绘图表面各有生命周期。切换到后台后暂停绘制，
收到新的 SurfaceAvailable 后使用其中的窗口编号、代次和尺寸。Activity 销毁后旧编号失效。
Main 返回时，宿主会显示退出状态和最近的控制台输出。

权限列表来自导出时的 `--android-permission`，见 windaot.json 中的 window.permissions。
增加权限时请重新导出，使清单与运行期允许请求的权限列表一致。权限查询不会弹出申请对话框。
