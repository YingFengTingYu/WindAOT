# 应用目录和递归枚举

[UwpFiles](Program.cs) 从 WinRT 读取 LocalFolder，在两层 Unicode 目录中写入文件并执行两轮递归筛选。预期每轮恰好 82 个文本文件。此探针还检查 Windows 10 的 `AnalyticsInfo`，在更早的系统上请将版本测试与目录测试分开。

UWP 首选 [GetFinalPathNameByHandleW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlew)。当打开子目录返回拒绝访问时，仅尝试由同一 CoreLib 句柄登记的路径。重开父目录时核对卷号和 128 位 [文件 ID](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_info)，并在打开子目录期间保留不共享删除的句柄。无法证明身份时拒绝使用该路径。请求的访问掩码、目录检查和应用沙箱不变。8.x 仍沿用原先的路径和游标处理，所有打包应用共用登记和关闭路径。

## 验证

- 在有 x86 和 x64 C++ 工具链、Windows SDK 26100 和 NTFS 临时目录的 Windows 上运行 `py -3 -B evaluation/WindowsApps/Files/check.py`。[本机测试](Directory.cpp)使用实际内核句柄，在文件名查询处分别注入访问拒绝和无效句柄。验证两层 Unicode 枚举、非法子项、普通文件、关闭后登记清除。将打开的目录改名并在原路径放置不同目录，拒绝沿旧路径进入替代目录。两种架构均通过。该测试不具有包身份。
- 按[导出步骤](../README.md)指定匹配目标的 Windows.winmd，应用程序使用 `UwpFiles.dll`。将 `--exports <目录1> <目录2> … --out report.json` 附加到上面的命令，先检查导出分派及 PE，再运行本机测试。[14 个静态结果](directories.json)覆盖 UWP 的四个架构、两代 Store 的三个架构及两代 Phone 的两个架构。只有 UWP 导入了句柄路径查询。每个目标都需要真实的 `CreateFile2` 和 `CloseHandle`。
- [ARM32 来宾首轮结果](../ArmLab/README.md)记录了触发本次修改的拒绝访问。主机注入的失败可复现相同错误类型，不能据此断定旧系统中哪个内部调用返回了错误。
