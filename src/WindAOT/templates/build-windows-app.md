## Windows 原生应用包

使用 Windows 上的 Python 3.11 以上版本。在工程根目录执行以下命令。示例启用测试日志，正式构建可去掉 `--diagnostics`。

```powershell
python -B windows/build.py --jobs 4 --diagnostics
```

- `windaot.json` 的 `targetProfile` 固定应用模型、CPU、SDK 与最低系统版本。UWP 需要该版本 Windows SDK、相应架构的 MSVC 和 Store CRT。可用 `--sdk-root`、`--sdk-lib-root` 和 `--vc-tools` 指定目录。若导出使用了 `--winmd`，构建时会校验同一份 SDK 元数据。
- Store 8.x 和 Phone 需要对应的历史 SDK、VC 与 CRT。`--kits` 指向包含 Windows Kits、Windows Phone Kits、Microsoft SDKs、MSBuild 和旧版 Visual Studio 的目录。x86 与 x64 可用 `--clang` 指定 clang-cl.exe，ARM32 需用 `--arm-compiler` 指定 v143 的 Hostx64/arm/cl.exe。它们只负责 C++11 代码生成，链接器、CRT 与导入库仍由历史工具链提供。可用 `--api-list` 指定相应 WACK 或 Marketplace 的 API 列表。
- 生成的 `build-<CPU>` 下包含未签名的开发包、`toolchain.json` 和 `package.json`。更换工具链请用 `--build-dir` 指向新目录。AppX 部署需要匹配的 Microsoft.VCLibs 框架包。发布前按目标平台要求准备资源、签名证书和身份。
- 通过系统包激活运行。普通 DLL 的宿主将启动参数以一个完整字符串传给 `Main`。调用 `WindowsSurface` 时加上 `--direct3d`。Phone 8.0 原生宿主总会启用 Direct3D。构建时需要所选 SDK 的 `fxc.exe`，着色器按 9_3 功能级别编译并嵌入可执行文件。
- 如果 `windowsPackage.project` 存在，入口由项目的 `CoreApplication.Run` 或 `Application.Start` 管理。程序通过 WinRT 接收激活并管理图形表面，此时不能加 `--direct3d`。保留原有的 PRI、XBF 和导出内容，不要向资源目录添加其他可执行文件。
- 启用 `--diagnostics` 时，可在应用 LocalState 中读取 `windaot-stdout.txt` 和 `windaot-stderr.txt`。只有托管入口返回或宿主报告失败时才写入 `windaot-result.txt`。系统关闭图形窗口可能直接结束进程。
- 当前应用包要求不依赖区域性数据的运行时，默认禁用独立的托管 TLS 提供程序。UWP 可在导出时选择 `--tls-provider mbedtls`，仅支持显式自定义根、关闭证书下载且明确不检查吊销的离线策略。请求系统根或吊销的程序不能改用此配置。UWP 的 DnHttp 使用系统 HTTP 和证书验证，仍受包能力限制。静态导入检查无法保证较早系统提供所有 WinRT 接口和功能。Windows 11 上的激活记录只验证该主机。

### 应用联网

单独调用 `X509Chain.Build` 可在导出时指定 `--chain-provider`。UWP 的 `system` 使用系统证书链。`mbedtls` 只使用显式信任根，8.x 还需选择便携密码库。`disabled` 拒绝独立链操作。省略该选项时跟随 `--tls-provider`。该选项不改变 `SslStream` 或 HTTP 的证书验证。

Store 8.x 和 Phone 8.1 默认通过 WinRT 提供散列、HMAC、AES 和 PBKDF2 子集。Phone 8.0 的平台后端只提供系统随机源。四种历史应用模型都可在导出时用 `--crypto-backend portable` 选择内置 Mbed TLS 的密码原语、RSA、ECDsa 和单个 DER/PEM 证书，随机数仍来自系统。需要托管链和流时再加 `--tls-provider mbedtls`，根证书与吊销策略要求同 UWP 的 Mbed TLS 配置。8.x 便携证书没有 Windows 原生句柄、持久密钥容器和系统信任库。

从 DLL 导出需要访问公网的应用时，加入 `--windows-internet-client`。该选项在生成的 UWP、Store 和 Phone 8.1 AppX 清单中声明 `internetClient`，在 Phone 8.0 XAP 中声明 `ID_CAP_NETWORKING`。默认不会添加联网权限。已有的 UWP 项目直接配置自己的清单。访问局域网需要与目标网络匹配的其他清单能力。

Store 和 Phone 8.x 上 `System.Net.Http` 的 DnHttp 传输使用 WinRT StreamSocket。支持 HTTP/1.0 和 HTTP/1.1、固定长度及分块请求体、流式响应、尾标与取消。每次请求使用独立连接，直接连接目标主机。需要代理、复用连接、HTTP/2 或自定义 TLS 策略时不能依赖此实现。传输层不跟随重定向、不自动附带系统 Cookie。请检查响应状态码。

HTTPS 由系统验证证书和主机名。8.1 及更新系统选择 TLS 1.2，包括在这些系统上运行的 8.0 包。原版 8.0 只有旧的加密模式，无法保证连接要求现代 TLS 的站点。详见 [SocketProtectionLevel](https://learn.microsoft.com/en-us/uwp/api/windows.networking.sockets.socketprotectionlevel)。握手失败时不会重试弱协议或改用明文。
