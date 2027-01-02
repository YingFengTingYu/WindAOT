# Windows 8.x 应用包的 RSA 和 ECDsa 探针

[Program.cs](Program.cs) 的标准构建仅调用 .NET API。探针生成临时密钥，断言私钥与公钥的编码往返、签名验签、篡改签名拒绝、公钥不能导出私钥以及释放后的行为。RSA 还检查公钥加密、私钥解密、空消息、最大合法长度、原位解密、短目标、超长消息和不匹配的 OAEP 哈希。密钥仅在内存中使用。无需证书库、网络、包激活或安装。

对三条 NIST 曲线，探针都会在命名曲线上额外设置显式字段 `A`，要求 `ECDsa.Create(ECCurve)`、`ECDsa.Create(ECParameters)`、`GenerateKey` 和 `ImportParameters` 抛出 `CryptographicException`。还会尝试导入不完整的公钥点，检查失败后公钥编码保持不变，并用原公钥验证后续签名。

## 独立互操作检查

在装有 .NET 11、Visual Studio x64 C++ 工具、Windows SDK 和 Python 3.11 以上的 Windows x64 上，从仓库根目录运行以下命令。

```powershell
py -B evaluation/WindowsApps/CryptoKeys/check.py --sdk 10.0.26100.0
```

[check.py](check.py) 使用 `-p:AdapterTest=true` 编译探针，直接调用 [AppKeys](../../../internal/DnSecurity/AppKeys.cs)。[原生适配器](../../../runtime/core/security/mbedtls/app_keys.cpp) 与仓库内 Mbed TLS 构建为普通测试 DLL。测试使用宿主默认的 Mbed TLS 熵源和仓库的互斥锁回调。回调安装程序位于单独的静态库成员中，核对只用密钥、不用 TLS 或证书时仍能正确链接。

测试同时调用 Windows 的 .NET 提供程序进行双向验签和 RSA 加解密，额外检查解密失败时清空输出、错误 RSA CRT 字段、EC 公私钥不匹配、失败后保留原密钥、两种 ECDsa 工厂重载和拒绝未支持的曲线。

## Store x64 应用包对照

参考[密码原语探针](../Crypto/README.md) 设置工具、运行时包、Store SDK 和 clang-cl 路径。对应用包使用标准探针，保持 `AdapterTest` 未设置。只传入自己构建的可信导出。

```powershell
dotnet build evaluation/WindowsApps/CryptoKeys -c Release -o "$out/keys"
dotnet "$out/keys/CryptoKeys.dll"
dotnet "$out/tool/windaot.dll" "$out/keys/CryptoKeys.dll" --runtime-pack $pack `
    --platform windows --windows-model store --windows-sdk 8.0 --target x64 `
    --crypto-backend portable --windows-package WindAOT.Crypto.Test.Keys -o "$out/store-keys"
py -B "$out/store-keys/windows/build.py" --diagnostics --jobs 3 --kits $storeKits --clang $clang
py -B evaluation/WindowsApps/console_host.py "$out/store-keys" --kits $storeKits
py -B evaluation/WindowsApps/console_host.py "$out/store-keys" --kits $storeKits `
    --argument proof --expected-exit-code 73
```

控制台对照要求所有断言通过。默认成功码为 0，最后一行是 `Key disposal passed`。部分旧版应用 CRT 不输出标准流，可加 `proof` 参数。仅全部断言通过后才会返回 73，由宿主核对。此流程核对未签名应用包并重链接同一次构建的对象，没有应用包身份，无法验证设备上的激活、权限和真实旧版系统行为。

切换目标时使用新的导出目录。Store 8.1 x86 改用 `--windows-sdk 8.1 --target x86`，继续用 clang-cl 构建并运行控制台对照。Store 8.0 ARM32 改用 `--target arm32`，将构建参数 `--clang $clang` 换为 `--arm-compiler $armCompiler`，其中 `$armCompiler` 是 v143 的 Hostx64/arm/cl.exe。交叉编译后只执行静态检查。

## 实现范围

8.x 仅在显式指定 `--crypto-backend portable` 时使用这些工厂。密钥参数在托管层和 Mbed TLS 间以定长大端字段传递，私钥传输缓冲区在使用后清零。ASN.1 读写和格式转换沿用 .NET 基类。

- RSA 支持 2048、3072、4096 位。签名支持 PKCS#1 v1.5 和 PSS。加解密使用 Mbed TLS 的 OAEP 或 PKCS#1 v1.5，OAEP 接受 SHA-1、SHA-256、SHA-384 和 SHA-512。解密先写入独立临时缓冲区，再拷贝成功结果。调用结束会清空临时缓冲区。
- ECDsa 支持命名曲线 NIST P-256、P-384、P-521，私钥导入需要相符的公钥点。其余曲线和显式 EC 参数不在当前适配范围内。签名测试覆盖 SHA-256、SHA-384 和 SHA-512。

无参 `ECDsa.Create()` 在 8.x 便携实现上默认使用 P-256，Windows .NET 11.0.1 系统实现默认使用 P-521。需要固定曲线时应显式指定，例如 `ECDsa.Create(ECCurve.NamedCurves.nistP256)`。适配器调用 .NET 的 `ECCurve.Validate()` 和 `ECParameters.Validate()` 后才向 Mbed TLS 传入曲线大小及密钥字段。

## 2027-01-02 本机证据

Windows 11 x64 上，.NET 11.0.1 的标准探针和 `check.py` 互操作测试通过。下表为显式启用 Mbed TLS 的未签名包。核对 `build-*/package.json` 中的 PE 导入表和 `program.map`，确认没有直接 `bcrypt.dll` 或 `ncrypt.dll` 导入，且包含 `wa_key_create`、`wa_key_rsa_crypt` 和 `wa_mbed_threading_ready`。

新增 EC 参数检查后，Windows .NET 11.0.1 的标准探针通过，原适配器在 `ECDsa.Create(ECCurve)` 错误接受混合参数。补上框架校验后，使用相同探针的 `check.py` 通过。下表记录此前的包验证，新增检查的本机结果单独统计。

| 目标 | 构建与核验 | 运行证据 |
| --- | --- | --- |
| Store 8.0 x64 | 全新导出，AppX 静态检查通过 | 控制台输出 RSA、ECDsa、释放三组成功信息，同一包带 `proof` 返回 73，无参返回 0 |
| Store 8.1 x86 | 全新导出，AppX 静态检查通过 | 控制台无托管标准输出，同一包带 `proof` 返回 73，无参返回 0 |
| Store 8.0 ARM32 | 全新导出，交叉编译与 AppX 静态检查通过 | 未运行 |

探针使用 RSA 2048 和 NIST P-256、P-384、P-521。Store 8.1 x86 早期测试曾在拒绝超长 RSA 输入后发生访问冲突。临时缓冲区改为固定长度的托管数组后，同一异常路径和其余断言均通过。上表限于桌面入口和静态检查。

新增校验后的 [10 份构建及 4 份签名激活记录](ec-validation.json)覆盖 Store 8.0、8.1 各 x86、x64、ARM32 和 Phone 8.0、8.1 各 x86、ARM32。输入程序集相同，均指定 `--crypto-backend portable`。Windows 11 10.0.26300.0 上两代 Store 的 x86、x64 包均取得匹配的包身份及 AppContainer 令牌，输出全部三组通过信息，`Main=0`，进程码为 1，已卸载。其余六个目标仅交叉构建。
