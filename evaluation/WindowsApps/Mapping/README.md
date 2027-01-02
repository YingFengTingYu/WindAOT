# Windows 文件映射回归

[测试程序](Program.cs)用包含汉字和代理对的文件名 `映射🌿.bin`。首个视图从偏移 1 开始，写入后显式刷新。测试随后逐字节核对文件，重新创建只读视图，并检查空文件以 `OpenOrCreate` 和零容量打开失败时不会留下新文件。Phone 版本要求打开时抛出 `PlatformNotSupportedException` 并保留原始数据。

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
