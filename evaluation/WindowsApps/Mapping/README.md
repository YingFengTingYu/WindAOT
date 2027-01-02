# Windows 文件映射回归

[测试程序](Program.cs)用包含汉字和代理对的文件名 `映射🌿.bin`。首个视图从偏移 1 开始，写入后显式刷新。测试随后逐字节核对文件，重新创建只读视图，并检查空文件以 `OpenOrCreate` 和零容量打开失败时不会留下新文件。Phone 版本要求打开时抛出 `PlatformNotSupportedException` 并保留原始数据。

## 创建模式

桌面和应用入口还会在同一目录运行以下检查。应用入口使用 `ApplicationData.LocalFolder`，Phone 保留原有的拒绝路径。这里测试的是 `MemoryMappedFile.CreateFromFile` 的 `FileMode` 参数，不涉及 `MemoryMappedFile.CreateNew` 工厂或命名映射。

| 失败码 | 检查 |
| --- | --- |
| 10–13 | `CreateNew`、`Create` 与只读访问组合抛出 `ArgumentException`，参数名为 `access`。新建零容量映射失败时不留下文件 |
| 14–19 | 新建 4096 字节的文件，重复 `CreateNew` 抛出 `IOException`。`Truncate` 在零容量和正容量下均被拒绝，`Append` 也被拒绝，异常参数均为 `mode`。只读 `Create` 同样受检。原文件的长度和首尾字节必须保持不变 |
| 20–23 | `Create` 覆盖已有文件并将其重设为 1024 字节。`OpenOrCreate` 保留之后写入的内容。对已有文件请求零容量 `Create` 时文件被截断但保留。对不存在的文件请求 512 字节 `Create` 时成功新建 |

上述断言参考[仓库内的创建模式对照](../../BclTests/MemoryMappedFileModes/Program.cs)、锁定版本的 [.NET 实现](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.IO.MemoryMappedFiles/src/System/IO/MemoryMappedFiles/MemoryMappedFile.cs#L95-L146)和[上游参数测试](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.IO.MemoryMappedFiles/tests/MemoryMappedFile.CreateFromFile.Tests.cs#L58-L80)。此处运行自有探针。Store 8.x 的[映射实现](../../../runtime/core/platform/windows/dn2cpp_mmap_windows.cpp)用 [CreateFile2](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfile2) 的 `CREATE_NEW` 或 `CREATE_ALWAYS` 打开，允许其他读取者共享。`CREATE_ALWAYS` 通过打开时的错误码区分新建和覆盖，使失败清理只针对本次创建的文件。

本轮 Windows x64 的 .NET SDK 11.0.101 编译了三个入口。CoreCLR 11.0.1 运行桌面入口三次，均退出 0 且没有残留文件。预置同名文件时返回 2 并保留内容。Store 8.0、8.1 的 x86、x64、ARM32 均已核对新增路径的 CRT 导出并通过独立语法检查。[创建模式的签名实测](creation.json)中，UWP 和两代 Store 的 x86、x64 在 Windows 11 10.0.26300.0 AppContainer 上都返回 `Main=0`，以下两行输出逐条匹配。UWP x64 的进程码为 1，另外五包为 0。核实了包身份和卸载。两代 Phone 及全部 ARM 包只做交叉编译和 PE 检查。

```text
PASS WindowsMapping Unicode
PASS WindowsMapping creation modes
```

复核新记录时，向 `check.py` 传入所有导出目录，并为每个[签名回执](../Signed.md)追加一次 `--activation <目录>`。再用 `--out` 指定保存路径。Store 签名包额外要求对应的文件创建和扩容入口。

## 早期构建和桌面对照

下表和 `mapping.json` 对应加入创建模式用例之前的探针。

| 构建 | 检查内容 | 本次结果 |
| --- | --- | --- |
| UWP 10.0.26100.0 x64 | 框架映射和 `CreateFileMappingW`、`MapViewOfFile` | 通过静态打包 |
| Store 8.0 ARM32、8.1 x64 | PAL 和 `CreateFileMappingFromApp`、`MapViewOfFileFromApp`，含宽字符 CRT 导入 | 通过静态打包 |
| Phone 8.0 ARM32、8.1 x86 | PAL 入口，无映射或刷新 API 导入 | 通过静态打包 |
| Store 8.0 x86、8.1 x64，另用 Desktop 入口 | 相同的 Store 编译分区，换用桌面宿主和独立空目录 | 两者退出码均为 0 |
| Windows 桌面 x64 | CoreCLR 基线与 WindAOT 的默认框架路径 | 两者退出码均为 0 |

[静态结果与 Store 对照记录](mapping.json)由 [check.py](check.py) 生成。脚本通过 [image_record](../evidence.py) 核对包哈希、包内清单、主程序与 PE 导入，再检查映射分派。控制组使用 [console_host.py](../console_host.py) 重新链接可信导出的目标文件，沿用生成代码和 Store 运行时，传入空目录并检查退出码和残留文件。全部记录均未安装或激活应用。桌面执行无法验证沙箱、LocalFolder 授权或旧系统的行为。

## 复现

在仓库根目录运行 PowerShell 7。按[Windows 应用构建说明](../README.md)准备 `$tool` 指向当前 `windaot.dll`，`$pack` 指向含所需 RID 的锁定运行时包根目录，`$storeKits`、`$phoneKits` 指向相应历史工具链根目录。`$clangCl` 指向 clang-cl 18，`$armCompiler` 指向 v143 的 Hostx64/arm/cl.exe。先生成三个 IL 入口。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))).FullName
foreach ($variant in 'Desktop','App','Phone') {
    dotnet build evaluation/WindowsApps/Mapping/WindowsMapping.csproj -c Release `
        --artifacts-path "$work/obj-$variant" -o "$work/il-$variant" "-p:MappingTarget=$variant"
}
$root = (New-Item -ItemType Directory -Path "$work/input").FullName
dotnet "$work/il-Desktop/WindowsMapping.dll" $root
dotnet $tool "$work/il-Desktop/WindowsMapping.dll" --platform windows --target x64 `
    --min-os 10.0 --runtime-pack $pack --compact-console -o "$work/desktop"
pwsh -NoProfile -File "$work/desktop/Build.ps1" -Jobs 2
& "$work/desktop/build-x64/bin/WindowsMapping.exe" $root
```

应用入口通过 WinMD 绑定读取 `ApplicationData.LocalFolder`。PC 控制组用 `Desktop` 入口接受目录参数。下列步骤只为当前 PowerShell 进程设置 VC11 工具搜索路径。

```powershell
$env:PATH = "$storeKits/Win/System;$storeKits/Microsoft Visual Studio 11.0/Common7/IDE;$env:PATH"
function Build-WindowsMappingProbe($model, $sdk, $arch, $variant, $tag) {
    $extra = @()
    if ($model -eq 'uwp') {
        $md = "${env:ProgramFiles(x86)}/Windows Kits/10/UnionMetadata/$sdk/Windows.winmd"
    } else {
        if ($model -eq 'store') {
            $md = "$storeKits/Windows Kits/$sdk/References/CommonConfiguration/Neutral/Windows.winmd"
            $extra += @('--kits', $storeKits)
        } else {
            $extra += @('--kits', $phoneKits)
            if ($model -eq 'phone80') {
                $md = "$phoneKits/Windows Phone Kits/8.0/Windows MetaData/Windows.winmd"
            } else {
                $md = "$phoneKits/Windows Phone Kits/8.1/References/CommonConfiguration/Neutral/Windows.winmd"
                $extra += @('--vc-tools', "$storeKits/Microsoft Visual Studio 12.0/VC")
            }
        }
        if ($arch -eq 'arm32') { $extra += @('--arm-compiler', $armCompiler) }
        else { $extra += @('--clang', $clangCl) }
    }
    dotnet $tool "$work/il-$variant/WindowsMapping.dll" --platform windows --windows-model $model `
        --windows-sdk $sdk --target $arch --runtime-pack $pack --winmd $md --compact-console `
        --windows-package "WindAOT.Mapping.$tag" -o "$work/$tag"
    py -3 -B "$work/$tag/windows/build.py" --diagnostics --jobs 2 @extra
}
Build-WindowsMappingProbe uwp     '10.0.26100.0' x64   App     uwp
Build-WindowsMappingProbe store   '8.0'          arm32 App     map80
Build-WindowsMappingProbe store   '8.1'          x64   App     map81
Build-WindowsMappingProbe phone80 '8.0'          arm32 Phone   wp80
Build-WindowsMappingProbe phone81 '8.1'          x86   Phone   wp81
Build-WindowsMappingProbe store   '8.0'          x86   Desktop control80
Build-WindowsMappingProbe store   '8.1'          x64   Desktop control81
py -3 -B evaluation/WindowsApps/Mapping/check.py `
    "$work/uwp" "$work/map80" "$work/map81" "$work/wp80" "$work/wp81" `
    --control "$work/control80" --control "$work/control81" `
    --kits $storeKits --out "$work/mapping.json"
```

仅做静态核对时，可省略最后两个构建和 `--control`、`--kits` 参数。

## 模拟刷新错误

[原生探针](flush.cpp)直接包含 Windows 映射实现，替换系统刷新、等待和最终的异常构造调用。七个用例检查传给系统的基址和长度、成功、拒绝访问、其他写入错误、锁冲突后恢复、中途改报其他错误及重试耗尽。重试策略参考 [.NET 的 Windows 视图实现](https://github.com/dotnet/runtime/blob/main/src/libraries/System.IO.MemoryMappedFiles/src/System/IO/MemoryMappedFiles/MemoryMappedView.Windows.cs)。本机 MSVC x64 上七项均通过。该探针没有制造真实 NTFS 锁冲突。

在 x64 Developer PowerShell 的仓库根目录中执行。

```powershell
cl.exe /nologo /utf-8 /O2 /Gy /EHsc /DNOMINMAX /DWIN32_LEAN_AND_MEAN `
    /Iruntime/core evaluation/WindowsApps/Mapping/flush.cpp `
    "/Fo$work/flush.obj" "/Fe$work/flush.exe" /link /OPT:REF
& "$work/flush.exe"
```
