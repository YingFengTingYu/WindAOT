# Android BCL 和原生 PAL 验证

## 随包原生库

[单个库的检查器](../AndroidHistorical/Imports/verify.py)可显式传入本次 APK 所带的 Android PAL。在签名前按 ABI 检查构建输出，签名后重新核对 APK 中每个 SO 的 SHA-256。下面的 `$so` 是主库，`$pal` 是同一 ABI 的密码库，`$reader` 见下节。

```powershell
py -3 -B evaluation/AndroidHistorical/Imports/verify.py --unified --image $so --pal $pal `
  --ndk $ndk --llvm-readelf $reader --abi x86_64 --api 24 --out "$out/app.json"
```

在 r27d 上用原语探针的 x86_64 主库验证，省略密码库时返回 1，换成 x86 文件、改传无关全球化库或重复传同一库均返回 2。传入正确的 SO 后返回 0，182 个强导入全部匹配。密码库自身在 x86_64、x86 上分别匹配 18、19 个强导入，全球化库各匹配 21 个。四份 PAL 均无未解析弱导入。

## 原生导入

[检查器](imports.py)对每个导出库运行 [ELF 检查](../../src/WindAOT/templates/CheckElf.cmake)，再复用 [r16b 的导入解析](../AndroidHistorical/Imports/verify.py)。按目标 ABI、API 级别及 `DT_NEEDED` 选择 Bionic 桩库。对有版本要求的导入，除名字外还要匹配版本和提供库。弱符号未解析时单独列出。通过检查不能证明设备具备所有动态查询、Java 方法或应用权限。

用 [AndroidRuntime](../AndroidRuntime/README.md) 构建普通控制台工程，按下面的流程在仓库根目录复验。需要 PowerShell 7、Python 3.11 以上、.NET 11、CMake、Ninja 和 Windows NDK r27d。指定 `$tool` 为本地构建的 windaot.dll，`$pack` 为四个 ABI 的锁定源码包，`$ndk` 为 NDK 根，`$out` 为新的绝对路径。输入保留项目中的固定区域性设置。

```powershell
$PSNativeCommandUseErrorActionPreference = $true
$abis = 'armeabi-v7a','arm64-v8a','x86','x86_64'
dotnet build evaluation/AndroidRuntime -c Release --artifacts-path "$out/obj" -o "$out/il"
dotnet $tool "$out/il/AndroidRuntime.dll" --android-project "$out/project" --min-os 24 `
  --ndk-version 27.3.13750724 --runtime-pack $pack --abi ($abis -join ',') --application-id org.windaot.bclprobe
$images = @()
foreach ($abi in $abis) {
    $build = "$out/n-$abi"
    cmake -S "$out/project" -B $build -G Ninja "-DCMAKE_TOOLCHAIN_FILE=$ndk/build/cmake/android.toolchain.cmake" `
      "-DANDROID_ABI=$abi" -DANDROID_PLATFORM=android-24 -DANDROID_STL=c++_static `
      -DANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON -DCMAKE_BUILD_TYPE=Release
    cmake --build $build --parallel 3
    $images += @('--image', $abi, (Get-ChildItem $build -Filter 'libwindaot_app.so' -File -Recurse).FullName)
}
$reader = "$ndk/toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-readelf.exe"
py -3 -B evaluation/AndroidBcl/imports.py --exercise --ndk $ndk --llvm-readelf $reader `
  --api 24 @images --out "$out/imports.json"
```

[本轮导入摘要](runtime-imports.json)记录 API 24 桩库、可执行代码和工具的哈希。四个 ABI 按表中顺序均完成交叉编译和链接。16 KiB 对齐是链接属性，本次 API 35 x86_64 实际页大小为 4096。

| ABI | 匹配的强导入 | 未匹配的弱符号 | 最小 LOAD 对齐 |
| --- | ---: | --- | ---: |
| armeabi-v7a | 204 | `__end__` | 4096 |
| arm64-v8a | 202 | `__end__`、`__data_start` | 16384 |
| x86 | 206 | `__end__` | 4096 |
| x86_64 | 202 | `__end__` | 16384 |

`--exercise` 另用 r27d 的真实 x86 库检查六种情况，包括 API 23 到 24 的 `getifaddrs` 边界、可选导入、同名版本和提供库。完整 Windows 版 r16b 的[工具链回归](../AndroidHistorical/Toolchain/README.md)完成 7 ABI 编译、链接及 13 个配置拒绝测试。[历史导入回归](../AndroidHistorical/Imports/README.md)核对这七个库和十组解析条件。ARM 的 `__aeabi_memcpy` 从该包最早的 API 14 就有未版本化符号，`LIBC_N` 从 24 才可用。未将这些结果计为历史设备运行。
