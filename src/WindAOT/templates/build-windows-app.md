## Windows 原生应用包

使用 Windows 上的 Python 3.11 以上版本。在工程根目录执行以下命令。示例启用 Direct3D 11 和测试日志。仅在需要时启用这两项。如果程序调用 `WindowsSurface`，需启用 `--direct3d`。Phone 8.0 原生宿主总会启用 Direct3D。

```powershell
python -B windows/build.py --jobs 4 --direct3d --diagnostics
```

- `windaot.json` 的 `targetProfile` 固定应用模型、CPU、SDK 与最低系统版本。UWP 需要该版本 Windows SDK、相应架构的 MSVC 和 Store CRT。可用 `--sdk-root`、`--sdk-lib-root` 和 `--vc-tools` 指定目录。若导出使用了 `--winmd`，构建时会校验同一份 SDK 元数据。
- Store 8.x 和 Phone 需要对应的历史 SDK、VC 与 CRT。`--kits` 指向包含 Windows Kits、Windows Phone Kits、Microsoft SDKs 和旧版 Visual Studio 的目录。`--clang` 可指定 clang-cl.exe 来编译 C++11，链接器和导入库仍由选定的历史工具链提供。
- 生成的 `build-<CPU>` 下包含未签名的开发包、`toolchain.json` 和 `package.json`。更换工具链请用 `--build-dir` 指向新目录。AppX 部署需要匹配的 Microsoft.VCLibs 框架包。发布前按目标平台要求准备资源、签名证书和身份。
- 通过系统包激活运行。启动参数以一个完整字符串传给 `Main`。启用 `--diagnostics` 时，可在应用 LocalState 中读取 `windaot-stdout.txt`、`windaot-stderr.txt` 和 `windaot-result.txt`。Windows 11 上的桌面激活验证仅对那台主机有效。
- 当前应用包使用不依赖区域性数据的运行时并关闭 TLS。静态导入检查不能保证较早系统提供所有 WinRT 接口和功能，尤其要在低于 SDK 的最低系统上单独验证。
