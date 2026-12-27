## Windows

安装 Visual Studio 的 C++ 桌面开发组件、CMake 和 Windows SDK。在新的 PowerShell 进程运行下列命令。

```powershell
pwsh -NoProfile -File .\Build.ps1 -Arch x64 -Jobs 2
```

复制整个 `build-x64/bin` 目录即可运行。工具链默认使用静态 CRT。x86 需要相应的 x86 工具和独立的构建目录。CMake 请求 C++11，MSVC 使用其可用的最低方言。
