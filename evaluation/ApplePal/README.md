# Apple PAL 回归

这个普通 `net11.0` 程序先调用 CoreLib 规范化 API，再检查 RID、libc、线程优先级、GC 栈根、异常栈、反射、UTF-8 路径、文件与句柄的创建时间、德语与瑞典语排序、中日文日期往返以及 [IANA 时区的夏令时边界](TimeZones.cs)。还会检查文件编码与异常、内存映射、密码运算，以及从 `HttpClient` 到 `SslStream` 的 HTTPS 回环请求。默认系统模式先确认不信任新生成的自签名身份，再仅在本次请求的 `X509ChainPolicy` 中指定锚点。选用 Mbed TLS 时使用独立的签发 CA。测试不会更改系统信任库。

[反射检查](Reflection.cs)要求直接读取、反射调用、委托及属性读取一致。原生应用的[日志检查](../Apple/run_app.py)还要求动态代码支持和编译标志均为 false，并单独核对文件复制、重名、覆盖和截断的成功标记。

## 扩展平台

Mac Catalyst、tvOS、visionOS 和 watchOS 使用同一个 `ApplePal.dll`。使用完整的原生 PAL，按[对应 RID 的配方](../../tools/Bcl/Apple/README.md)在构建前准备好包。精简的历史 PAL 缺少本例所需的全球化和 TLS 接口。以下以 watchOS 模拟器为例。其他平台调整 RID 和包路径，Mac Catalyst 与 tvOS 可直接使用 `--runtime-pack`。

```sh
export CMAKE_BUILD_PARALLEL_LEVEL=1 DOTNET_PROCESSOR_COUNT=2
dotnet build evaluation/ApplePal -c Release -m:1 -o artifacts/pal-input
"$WINDAOT" artifacts/pal-input/ApplePal.dll --platform watchos --abi watchossimulator-arm64 \
  --apple-output app --apple-entry console --external-runtime-pack "$WATCH_PACK" -o artifacts/pal-app
cmake -G Ninja -S artifacts/pal-app -B artifacts/pal-build -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/pal-build --target app --parallel 1
python3 -B evaluation/Apple/run_app.py watchossimulator-arm64 \
  artifacts/pal-build/bin/ApplePal.app --work artifacts/pal-logs --pal
```

该运行器在没有其他活动模拟器时创建一台临时设备，运行两种 GC 后关闭并删除。也可以将上面的程序集交给 [check_probe.py](../Apple/check_probe.py)，在临时目录内自动导出、编译并检查每个产物。下面复用同一份 IL，分别验证模拟器执行和设备 ILP32 链接。设备命令仅检查未配置签名身份的 IPA。

```sh
python3 -B evaluation/Apple/check_probe.py --tool "$WINDAOT" --external "$WATCH_PACK" \
  --pal --assembly artifacts/pal-input/ApplePal.dll --rid watchossimulator-arm64 \
  --run --report artifacts/pal-results/watch-simulator.json
python3 -B evaluation/Apple/check_probe.py --tool "$WINDAOT" --external "$WATCH_PACK" \
  --pal --assembly artifacts/pal-input/ApplePal.dll --rid watchos-arm64_32 \
  --xcode --report artifacts/pal-results/watch-device.json
```

每份报告包含输入、目标 CoreLib、原生归档和 Mach-O 的 SHA-256。CLI 和 MSBuild 都要求导出清单中只有一条对应的入口程序集记录，并将其摘要与本次实际编译或传入的 DLL 核对。需要逐字节相同的跨目标输入时，先编译一次并复用 `--assembly`。还可省略 `--assembly` 临时编译程序集，或改用 `--msbuild` 验证项目集成。详见[扩展平台结果](../Apple/EXPANDED.md#输入和执行)。

### 在应用内验证 Mbed TLS

`check_probe.py --pal` 默认验证系统 TLS 和平台密钥。显式选择 Mbed TLS 后，运行器同时检查导出清单和进程输出。测试在进程内生成 RSA CA 和带 DNS SAN、服务器用途及数字签名用法的叶证书。它要求系统信任请求被明确拒绝，自定义根的链包含正确的两张证书。使用 `SocketsHttpHandler` 分别协商 TLS 1.2 和 1.3，通过 HTTP/1.1 验证回包。TCP 连接到回环地址，Host 指定证书中的 DNS 名，服务端核对 SNI。两端禁用会话恢复和重新协商，不安装证书，不设置验证回调。

```sh
python3 -B evaluation/Apple/check_probe.py --tool "$WINDAOT" --pack "$PACK" \
  --rid osx-arm64 --pal --tls-provider mbedtls --msbuild --run \
  --report artifacts/pal-results/mac-mbed.json
python3 -B evaluation/Apple/check_probe.py --tool "$WINDAOT" --pack "$PACK" \
  --rid iossimulator-arm64 --pal --tls-provider mbedtls --run \
  --report artifacts/pal-results/ios-mbed.json
```

手动导出时使用 `--tls-provider mbedtls`，启动应用时传入测试参数 `--mbedtls`。使用 `run_app.py` 时选 `--pal-mbedtls`。程序参数只选择断言，无法更改编译时的提供程序。

### 签名设备验证

`check_probe.py` 的设备检查只生成和验证无签名 IPA。要重现[iPhone 实测](../../docs/APPLE-BCL.md#iphone-真机)，请另用[已配置的开发签名](../../docs/APPLE.md)和未占用的探针标识导出应用，不把设备 ID、证书或描述文件写入报告。下面以 Mbed TLS 为例。切换到系统后端时使用新目录，移除导出时的 `--tls-provider mbedtls` 和启动参数 `--mbedtls`。

```sh
"$WINDAOT" artifacts/pal-input/ApplePal.dll --runtime-pack "$PACK" \
  --platform ios --abi ios-arm64 --apple-output app --apple-entry console \
  --application-id "$PROBE_ID" --apple-sign automatic --apple-team "$TEAM" \
  --tls-provider mbedtls --xcode-project artifacts/iphone-pal
cmake --build artifacts/iphone-pal/xcode --config Release --target app --parallel 2
```

部署前使用 `codesign --verify --strict --deep` 检查带描述文件的应用。分别设置进程环境 `DN2CPP_GC_STATS=1` 及 `DN2CPP_GC_INCREMENTAL=0`、`1`，核对实际 GC、[分项输出](../Apple/run_app.py)和应用返回值。设备的开发者信任设置与被测的 HTTPS 证书链相互独立，测试不安装根证书。

## 构建与执行

在仓库根目录使用 Bash，设定 `WINDAOT` 为 CLI 程序路径、`PACK` 为含对应 RID 的锁定包目录。设置 `UDID` 为一台已启动的 ARM64 iOS 模拟器。以下命令不启动模拟器，不安装应用。iOS 使用 `--apple-entry managed` 验证控制台进程，UIKit 安装与启动另见 [Apple 工程测试](../Apple/)。

```bash
work=$(mktemp -d)
export DOTNET_PROCESSOR_COUNT=2

build_apple_probe() {
    local project="$1" name="${1##*/}" rid="$2"
    shift 2
    local root="$work/$rid/$name"
    dotnet build "$project" -c Release -m:2 -o "$root/managed" \
        -p:ArtifactsPath="$work/dotnet" &&
    "$WINDAOT" "$root/managed/$name.dll" --runtime-pack "$PACK" \
        --target arm64 --jobs 2 "$@" -o "$root/source" &&
    cmake -S "$root/source" -B "$root/build" -G Ninja -DCMAKE_BUILD_TYPE=Release \
        -DCMAKE_EXE_LINKER_FLAGS=-Wl,-fatal_warnings &&
    cmake --build "$root/build" --target app --parallel 2
}

build_apple_probe evaluation/ApplePal osx-arm64 --platform macos
build_apple_probe evaluation/ApplePal iossimulator-arm64 --platform ios --abi simulator --apple-entry managed
mac="$work/osx-arm64/ApplePal/build/bin/ApplePal"
sim="$work/iossimulator-arm64/ApplePal/build/bin/ApplePal.app/ApplePal"
"$mac"
"$mac" --watch
xcrun simctl spawn "$UDID" "$sim"
```

成功时最后一行是 `PASS Apple PAL`。模拟器测试依赖 `simctl spawn` 能访问的宿主路径。真机需要对应的 SDK、签名与设备，跨编译不能验证实际运行。

## 文件与监听

完整程序会验证 [文件编码和异常](FileContents.cs)、[内存映射](Mappings.cs) 和创建时间。iOS、tvOS、watchOS 和 visionOS 还应拒绝创建文件监听器。要在 macOS 或 Mac Catalyst 测试 FSEvents，在导出时指定 `--apple-output app`，将 `APP` 设为构建出的 ApplePal.app 目录。分别选择两个平台的 RID，按每种 GC 三次运行。

```sh
python3 -B evaluation/Apple/run_app.py "$RID" "$APP" --work "$work/watch-$RID" --pal-watch --repeat 3
```

脚本检查目标 RID、实际 GC、超时恢复和四种文件事件。先只等待尚未创建的文件，防止 FSEvents 重放准备文件的创建通知。再切换到通配符并按操作记录通知，追加到另一文件时必须收到独立的修改通知，重命名还须匹配原文件名。Mac Catalyst 会在托管入口返回后保留事件循环，脚本等到宿主打印返回码再结束自己的测试进程。未开启监听时，完整程序不会等待文件事件。

## 进程与终端

`check_process.py` 逐个启动进程检查默认、有效及无效的 `DOTNET_PROCESSOR_COUNT`，并在托管代码首次读取前修改变量以检查启动快照。可选的 `--console` 参数使用 [UnixConsole](../UnixConsole/) 核对重定向输出、SIGINT 取消与移除、窗口尺寸变化以及退出后的终端恢复。脚本会创建独立的伪终端，仅向子进程发送信号。

```bash
build_apple_probe evaluation/UnixConsole osx-arm64 --platform macos
python3 -B evaluation/ApplePal/check_process.py "$mac" \
    --console "$work/osx-arm64/UnixConsole/managed/UnixConsole.dll" \
    --console "$work/osx-arm64/UnixConsole/build/bin/UnixConsole"
python3 -B evaluation/ApplePal/check_process.py "$sim" --simulator "$UDID"
c++ -std=c++11 evaluation/ApplePal/variations.cpp -o "$work/variations"
"$work/variations"
c++ -std=c++11 -pthread evaluation/ApplePal/network_callbacks.cpp -o "$work/network-callbacks"
"$work/network-callbacks"
```

## 证书和 TLS

`check_transport.py` 复用 [PortableTLS](../PortableTLS/Managed/) 的原始测试程序和临时证书生成器。测试使用匿名管道传递 TLS 数据，运行结束后自动删除测试私钥。需要 Node.js，已用 Node 24.24.0 验证。

```bash
suite=evaluation/PortableTLS/Managed
dotnet build "$suite/Fixtures" -c Release -m:2 -o "$work/fixtures" -p:ArtifactsPath="$work/dotnet"
build_apple_probe "$suite/Probe" osx-arm64 --platform macos
build_apple_probe "$suite/Probe" iossimulator-arm64 --platform ios --abi simulator --apple-entry managed
check=(python3 -B evaluation/ApplePal/check_transport.py "$work/fixtures/Fixtures.dll" \
    "$work/osx-arm64/Probe/managed/Probe.dll")
"${check[@]}" "$work/osx-arm64/Probe/build/bin/Probe" --tls13-rounds 12
"${check[@]}" "$work/iossimulator-arm64/Probe/build/bin/Probe.app/Probe" --simulator "$UDID" --tls13-rounds 12
```

每个平台应通过 18 项证书链检查和 4 项 RSA/ECDSA 私钥往返检查。

- TLS 1.2 使用默认系统实现，运行 `check_wire.py --native-mode stock` 的 48 组互操作测试，包括同步与异步、原生和托管客户端及服务端、错误名称、未知锚点、过期证书和错误 EKU。
- TLS 1.3 的 16 组测试只在客户端进程中设置 `DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK=1`。Node 的独立服务端检查 SNI、35,119 字节回传及连接关闭，并确认拒绝证书时未收到应用数据。客户端通过不表示默认提供程序或 Apple 服务端的 TLS 1.3 已通过。

测试完可删除本次创建的临时目录 `$work`。

### 可选 Mbed TLS 与禁用模式

沿用上文的 `build_apple_probe` 和 `check`，每种后端使用独立工作目录。下列命令以 macOS 为例。模拟器程序另传 `--simulator "$UDID"`。加上 `--no-ildiet` 可复核另一条转译路径。

```bash
build_apple_probe "$suite/Probe" mac-mbed --platform macos --tls-provider mbedtls
"${check[@]}" "$work/mac-mbed/Probe/build/bin/Probe" --provider mbedtls
build_apple_probe "$suite/Probe" mac-off --platform macos --tls-provider disabled
"${check[@]}" "$work/mac-off/Probe/build/bin/Probe" --provider disabled

xcrun clang -std=c11 -Ithird_party/mbedtls/include -Iruntime/core/security/mbedtls \
  -c evaluation/ApplePal/entropy.c -o "$work/entropy.o"
xcrun clang++ "$work/entropy.o" "$work/mac-mbed/Probe/build/native/runtime/libdn2cpp_mbedtls.a" \
  -framework Security -o "$work/test-entropy"
"$work/test-entropy"
```

Mbed TLS 路径检查 27 项证书链、27 项策略与取消、4 项平台密钥往返。TLS 1.2 运行三种对端组合共 56 项。TLS 1.3 分别运行 WindAOT 双端 20 项、Network.framework 的 .NET 客户端到 WindAOT 服务端 16 项、WindAOT 客户端到独立 Node 服务端 16 项。最后一组同时检查 SNI、分片后的有效负载、关闭通知及拒绝时的证书错误位和零应用数据。禁用模式验证构建链、客户端认证、无传输写入和服务端认证。详见[测试结果与例外](../../docs/APPLE-BCL.md)。

### 验证可选 curl 传输

沿用 `suite`、`work`、`build_apple_probe` 和已编译的 Fixtures.dll。测试在 Mac 上启动回环服务端。每个请求用单独的客户端进程，临时 CA、证书和私钥自动清理。使用 Node.js 24.24.0 验证。

```bash
build_apple_probe "$suite/Http" curl-only --platform macos --portable-http
xcrun clang -std=c11 -DWIND_CURL_ONLY -Ithird_party/mbedtls/include \
    evaluation/ApplePal/entropy.c "$work/curl-only/Http/build/native/runtime/libdn2cpp_mbedtls.a" \
    -framework Security -o "$work/curl-entropy"
"$work/curl-entropy"
build_apple_probe "$suite/Http" curl-on --platform macos --portable-http --tls-provider mbedtls
for target in curl-only curl-on; do
    for gc in 0 1; do
        DN2CPP_GC_INCREMENTAL="$gc" DN2CPP_GC_STATS=1 node evaluation/ApplePal/check_curl.cjs \
            "$work/fixtures/Fixtures.dll" "$work/$target/Http/build/bin/Http"
        DN2CPP_GC_INCREMENTAL="$gc" DN2CPP_GC_STATS=1 node evaluation/ApplePal/check_curl.cjs \
            "$work/fixtures/Fixtures.dll" "$work/$target/Http/build/bin/Http" --http2
    done
done
build_apple_probe "$suite/Http" curl-off --platform macos --portable-http --tls-provider disabled
python3 -B "$suite/check_http.py" "$work/curl-off/Http/build/bin/Http"
```

[check_curl.cjs](check_curl.cjs) 给证书生成器传入 `--localhost`，仅将测试叶证书的 DNS SAN 设为 localhost。对 HTTP/1.1 和 HTTP/2 分别运行 TLS 1.2 和 1.3。每组都应有两个成功请求和五个证书错误。HTTP/2 客户端要求精确版本，服务端核对 ALPN 和 98,317 字节的二进制 POST 后将正文倒序返回，客户端逐字节检查。失败用例必须建立到测试端口的 TCP 连接并报告证书错误，服务端不得收到 HTTP 请求。禁用模式由另一个独立服务端核实没有发起 TLS 连接。

`curl-only` 保留托管 `system`，其 Mbed TLS 归档不含托管 PAL 的线程配置。直接链接此归档测试时需要 `-DWIND_CURL_ONLY`，以保证熵上下文的布局一致。旧系统计时器回退启用时，另加 `-DMBEDTLS_PLATFORM_MS_TIME_ALT`。

### 静态库宿主

在 macOS arm64 上使用默认 macOS 14.0 PAL，导出 [HttpLibrary](../Apple/HttpLibrary) 并只把生成的静态库和链接响应文件交给原生宿主。[检查脚本](../Apple/HttpLibrary/check.py)验证两种模式下的框架依赖和链接结果，再对 `system` 宿主运行两种 GC 的 HTTP/2 测试。依赖 Security 取熵的旧 PAL 即使禁用 TLS 也需要这个框架，不能用此处的计数断言。

```bash
for mode in system disabled; do
    build_apple_probe evaluation/Apple/HttpLibrary "lib-$mode" --platform macos \
        --apple-output static --portable-http --tls-provider "$mode"
done
python3 -B evaluation/Apple/HttpLibrary/check.py "$work/lib-system/HttpLibrary/build/bin" \
    "$work/lib-disabled/HttpLibrary/build/bin" "$work/fixtures/Fixtures.dll"
```

### 验证框架 HTTP/2

使用独立的 [FrameworkHttp](../Apple/FrameworkHttp) 客户端，和 curl 使用同一个回环服务、一次性签发的证书及二进制报文校验。客户端限定 TCP 目的地为 127.0.0.1，通过 Host 指定待验证的 DNS 名，只在本次请求的策略中加入测试根。省略根、错误根、名称、日期、证书用途分别检查认证错误原因。以下命令沿用上文的构建函数和 Fixtures.dll。

```bash
build_apple_probe evaluation/Apple/FrameworkHttp framework-system --platform macos
build_apple_probe evaluation/Apple/FrameworkHttp framework-mbedtls --platform macos --tls-provider mbedtls
for target in framework-system framework-mbedtls; do
    for gc in 0 1; do
        DN2CPP_GC_INCREMENTAL="$gc" DN2CPP_GC_STATS=1 node evaluation/ApplePal/check_curl.cjs \
            "$work/fixtures/Fixtures.dll" "$work/$target/FrameworkHttp/build/bin/FrameworkHttp" "--$target"
    done
done
```

两组都应通过明文 HTTP/2。系统组的 TLS 1.2 使用默认设置，仅对 TLS 1.3 客户端子进程设置 `DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK=1`。Mbed TLS 组要求客户端明确拒绝 ALPN，服务端不能完成握手或收到请求。没有切换 HTTP 版本、重试明文或设置证书验证回调。传入上述 GC 环境变量时，脚本也会检查每个进程的真实收集器。

### 从已安装的模拟器应用验证 HTTP

[应用检查](check_http_app.py) 复用 Node 回环服务和原有断言。每个请求用一个新的应用进程，每次只启动一个临时模拟器。先退出已有模拟器。脚本检查平台和单一 CPU 切片，要求能转发参数的控制台入口。旧版 WatchKit 扩展不适用。主机和模拟器共享回环地址，真机不能照搬。

在上方 `work` 目录准备好 `fixtures/Fixtures.dll` 后，使用 `build_apple_probe` 和含 iOS 模拟器的完整包。两种框架配置分别验证系统 TLS 和托管 Mbed TLS。下例的 curl 客户端也能用完整包构建。要复现[精简包验证](../Apple/HttpResults.json)，按 [Apple PAL 指南](../../tools/Bcl/Apple/) 构建部署版本 15.0、含 I/O 和密码接口的精简外部包，只在构建 Http.dll 对应原生程序时将函数中的 `--runtime-pack "$PACK"` 换为 `--external-runtime-pack "$IOS_IO"`。

```bash
(
    set -e
    for profile in system mbedtls portable; do
        app=FrameworkHttp
        project="evaluation/Apple/$app"
        flags=(--tls-provider "$profile")
        if [ "$profile" = portable ]; then
            app=Http
            project="evaluation/PortableTLS/Managed/$app"
            flags=(--portable-http --invariant-globalization true)
        fi
        build_apple_probe "$project" "ios-$profile" --platform ios --abi simulator \
            --apple-output app --apple-entry console --application-id "org.windaot.tests.https.$profile" \
            "${flags[@]}"
        python3 -B evaluation/ApplePal/check_http_app.py "$work/fixtures/Fixtures.dll" \
            "$work/ios-$profile/$app/build/bin/$app.app" --rid iossimulator-arm64 --profile "$profile"
    done
)
```

每种 GC 各有 28 项 curl、15 项系统框架和 3 项托管 Mbed TLS 断言。脚本在应用临时目录放入当前请求需要的公开测试根，进程退出后删除。私钥留在主机，未修改系统信任库。系统 TLS 1.3 的开关仅传给对应的框架客户端。控制台必须报告实际 GC 模式及返回值，客户端输出和服务端请求均须符合预期。证书出错或拒绝 ALPN 时不能收到 HTTP 请求。

### 验证时间和协议计时器

原生独立测试使用同一组 Mbed TLS 编译定义。以下命令在支持两种路径的 macOS 上比较正常路径和强制回退。交叉编译时去掉两项强制开关，按[旧系统构建说明](../Apple/LEGACY.md)指定 CMake 系统名、架构、部署版本、sysroot、C++ 头和链接器。为 C 和 C++ 启用 `-Werror=unguarded-availability`。检查库和测试程序的 `lipo -archs`、`otool -l`，以及库的 `nm -gjU` 和 `nm -uj`。不在不兼容的宿主上执行交叉编译产物。

```bash
for use in ON OFF; do
    cmake -G Ninja -S evaluation/PortableTLS/Managed -B "$work/clock-$use" \
        -DCMAKE_BUILD_TYPE=Release -DDN2CPP_HAS_APPLE_THREAD_LOCAL="$use" \
        -DDN2CPP_APPLE_HAS_MONOTONIC_CLOCK="$use"
    cmake --build "$work/clock-$use" --target verification_time portable_crypto
    "$work/clock-$use/verification_time"
    "$work/clock-$use/portable_crypto"
done
```

### 可移植密码原生对照

另在使用当前 macOS SDK、默认计时配置的应用中，用上文 `mac-mbed` 的静态归档复核相同的密码自测、已知答案和失败清零。对照程序不改动 Apple 的密钥或密码入口。覆盖范围见[能力矩阵](../../docs/APPLE-BCL.md#可移植密码方案评估)。

```sh
xcrun clang -std=c99 -Ithird_party/mbedtls/include -Iruntime/core/security/mbedtls \
  -DMBEDTLS_USER_CONFIG_FILE='"windaot_mbed_config.h"' -DMBEDTLS_NO_PLATFORM_ENTROPY \
  -DMBEDTLS_ENTROPY_HARDWARE_ALT -c evaluation/ApplePal/portable_crypto.c -o "$work/portable_crypto.o"
xcrun clang++ "$work/portable_crypto.o" "$work/mac-mbed/Probe/build/native/runtime/libdn2cpp_mbedtls.a" \
  -framework Security -o "$work/portable_crypto"
"$work/portable_crypto"
```

## 早期 macOS 和 iOS 专项验证

以下保留原始测试范围。扩展平台主探针的复测结果单独列在[验证矩阵](../Apple/EXPANDED.md)。在 Apple Silicon 上使用 .NET 11.0.1 的目标包、Apple SDK 27.3 和 C++11。矩阵使用 Ninja、Release 配置和 `-O0 -DNDEBUG`。macOS 最低版本为 14.0，iOS 为 15.0。部署目标只说明链接产物携带的最低版本。

| RID | 原生编译 | 链接 | 运行 |
| --- | --- | --- | --- |
| osx-arm64 | 通过 | 含严格链接通过 | macOS 27.2 主探针通过 |
| osx-x64 | 通过 | 原包常规通过，重建包严格通过 | 当时未执行 x86_64 镜像 |
| iossimulator-arm64 | 通过 | 含严格链接通过 | iOS 27.2 模拟器进程通过 |
| iossimulator-x64 | 通过 | 原包常规通过，重建包严格通过 | 未在 Intel 模拟器运行 |
| ios-arm64 | 通过 | 含严格链接通过 | 未签名，未在真机运行 |

严格链接使用 `-Wl,-fatal_warnings`。两个 x64 目标的微软 11.0.1 `libSystem.Net.Security.Native.a` 中，GSS 的静态 `gss_krb5_nt_principal_name_desc` 存在非对齐指针。当前 ld 在常规模式下警告并停用 chained fixups。使用原包复验这两个目标的常规链接时去掉上述额外参数，严格链接会失败。

[源码重建脚本](../../tools/Bcl/Apple/) 对 x64 改用系统 GSS 提供的同一个 Kerberos 主体名称 OID。用 `--external-runtime-pack` 分别指定重建的 macOS 12.0 和 iOS 模拟器 15.0 包，两个 ApplePal 镜像均通过严格链接。用 `xcrun nm -uj` 核对了两份最终镜像对系统描述符的引用。两份 x64 产物都未执行。

两个 ARM64 运行目标分别通过 13 组处理器配置、18 项证书链、4 项私钥、48 项 TLS 1.2 和连续 12 轮 TLS 1.3 客户端检查，每端共 192 项 TLS 1.3 检查。此前发现的关闭竞态发生在收到 `close_notify` 后，Network.framework 仍在异步投递取消完成通知。原生回归覆盖启动失败、空闲连接、同步重入、重复取消和并发关闭。两端 [ThreadCallbacks](../ThreadCallbacks/) 的 `--promises` 正常完成，`--empty` 均报告预期的 9 次无法完成的等待。该模式只适用于 WindAOT。

两端都运行了 AsyncFiles、UnixLinks、ThreadIds、ThreadLocalValues、ExceptionEvents、ExceptionSource、MappedFilePortable、CultureOrdering 和 CultureCalendars。跨线程设置活跃线程池工作线程优先级的附加检查在这两个 ARM64 运行目标上验证。macOS 另通过 ProcessTimes、UnixProcess 和 UnixConsole。用 `--invariant-globalization true` 生成 [AndroidGlobalization](../AndroidGlobalization/) 并传入 `invariant`，两端均通过，生成清单没有依赖全球化归档。

以下差异保留为独立结果。

- 原版 [FileWatch](../FileWatch/) 在监听前先写文件，macOS 宿主 `dotnet` 和原生程序都在首次超时断言失败。`ApplePal --watch` 从空目录开始，连续 5 次通过超时恢复、创建、修改、重命名和删除。
- iOS 使用 Foundation 混合全球化。系统语言目录和部分旧文化名称的显示结果与 macOS ICU 存在差异。测试会检查符号过滤，并验证当前 iOS CoreLib 对 `NumericOrdering` 抛出平台不支持异常。
- 系统默认提供程序对显式 TLS 1.3 请求抛出平台不支持异常。在启用 Network.framework 的原版 `dotnet` 双端探针中，TLS 1.3 协商成功，但服务端的 `TargetHostName` 未通过 SNI 断言。上表所用 HTTPS 回环请求限定 TLS 1.2，独立 Node 服务端验证启用 Network.framework 的客户端。

## 官方用例对照

[check_official.py](check_official.py) 使用 [官方运行器试点](../BclTests/official_runner.py) 的原版 SingleFileTestRunner、两个集合测试类及原始描述符。在独立临时目录中按 [清单](official.json) 校验并加入 25 个完整的桌面测试源文件，或移动目标适用的 24 个文件。无需改动上游测试、测试断言或云端试点。生成的保留描述符只列出测试类和 Theory 发现器。xUnit v2 2.9.3 是试点选取的兼容版本，尚未还原 Arcade 的完整依赖图。没有依赖 Microsoft.DotNet.XUnitExtensions 的测试，原描述符对这个未加载程序集的告警会保留在导出输出中。

准备解压的 dotnet/runtime 源码目录 `SOURCE`，版本为 `ee358105ac01d75539f3b08a5afd8230664af4ff`。按 [official-runner.json](../BclTests/official-runner.json) 的 packages 和 [pilot.json](../BclTests/pilot.json) 的第一个断言包下载到 `PACKAGES`。脚本校验源文件和包的 SHA-256，用空 NuGet 源编译。结果目录须为新目录。

```sh
python3 -B evaluation/ApplePal/check_official.py --source "$SOURCE" --packages "$PACKAGES" \
  --tool "$WINDAOT" --pack "$PACK" --rid osx-arm64 --both-gcs --results artifacts/apple-official-mac
```

分别在 macOS CoreCLR 和指定目标上运行同一份 IL 的测试。检查每份 XML 的测试总数、每项结果、名称、重复项、错误数和跳过数，按名称排序后以 LF 结尾计算摘要。任何一项不符都会失败。保留 `reference.xml`、`native.xml` 和 `report.json`，临时项目和原生构建树自动删除。指定 `--both-gcs` 时先测全停顿 GC，再测增量 GC，检查每次进程实际报告的 GC 模式，并将第二份原生结果写入 `native-incremental.xml`。省略时按原有环境运行一次。模拟器模式通过 `simctl spawn` 启动进程，两种 GC 共用同一台临时设备，不安装应用。

上游的 `System.IO.FileSystem.Watcher.Tests.csproj` 在 Apple 目标中仅选择 macOS 和 Mac Catalyst。两端使用 252 项清单。其余目标默认在编译前排除依赖该程序集的 `Args.ErrorEventArgs.cs`，使用独立的 250 项清单和摘要，报告列出排除的类。额外指定 `--include-watcher` 可复现移动目标运行桌面集合时的两项失败。此时原始 XML 会保留，脚本按失败退出。

### 精简包的官方用例

`--invariant` 同时给 CoreCLR 和 WindAOT 指定不变区域性。它在编译前从[普通清单](official.json)去掉桌面限定的 `ErrorEventArgsTests` 和三个依赖具名文化的日本纪年类，保留两类试点用例。这样所有精简目标使用相同的 [23 类、230 项清单](official-invariant.json)。常规的 252 项和 250 项仍使用原有配置和摘要。

在 macOS arm64 上用带 I/O 和基础密码接口的精简包比较两种 GC，或准备一份供独立设备工具链使用的输入。每次选择新的输出目录。

```sh
python3 -B evaluation/ApplePal/check_official.py --source "$SOURCE" --packages "$PACKAGES" \
  --invariant --tool "$WINDAOT" --external "$MINIMAL" --rid osx-arm64 --min-os 14.0 \
  --both-gcs --results artifacts/apple-invariant-mac
python3 -B evaluation/ApplePal/check_official.py --source "$SOURCE" --packages "$PACKAGES" \
  --invariant --prepare-only --results artifacts/apple-invariant-input
```

`--prepare-only` 仍会校验源码与依赖并运行 CoreCLR 基准。输出目录下保留 `reference.xml`、`input/managed`、`input/test-types.xml` 和 `input/upstream`。它没有编译或执行原生程序。原生对照可用 `--min-os` 显式指定部署版本，省略时沿用目标默认值。

与 `--invariant` 合用时，脚本还会构建[旧 iOS 图标入口](../Apple/LegacyOfficial/Program.cs)，在 CoreCLR 上不带参数启动并核对 `LegacyOfficial.xml`。生成的 `launcher.json` 记录设备构建所用的 DLL 和裁剪描述文件摘要。见[三种设备切片的构建方法](../Apple/LEGACY.md#从图标运行官方用例)。

对照实验将完整移动清单置于不变区域性下。CoreCLR 的 250 项中有 20 项失败，均为这三个日本纪年类的初始化错误，内部异常为 `CultureNotFoundException`。只对固定的精简清单检查 230 项全部通过，不能由此推断日本纪年可用。完整全球化配置另测 250 项。

### 协议标识的官方用例

另用 `--protocols` 选择 [SslApplicationProtocol 独立清单](official-protocols.json)。它复用原版运行器的 5 个试点用例，再加入 26 个协议标识用例。测试覆盖常量、构造和长度校验、相等性、哈希及显示文本。实际的 ALPN 协商与拒绝由上文的 HTTP/2 对端验证。

```sh
python3 -B evaluation/ApplePal/check_official.py --source "$SOURCE" --packages "$PACKAGES" \
  --tool "$WINDAOT" --pack "$PACK" --rid osx-arm64 --protocols --both-gcs \
  --results artifacts/apple-official-protocols
python3 -B evaluation/ApplePal/test_official.py
```

这份清单额外固定了 `AssertExtensions`、`PlatformDetection` 等 23 个上游辅助源文件的摘要。保留同名文件的相对目录和原始声明，仅编译此组时为互操作声明启用 unsafe。相等性用例中，四组 `null` 和 `default` 输入具有相同的 xUnit 显示名。清单要求这个名称恰好出现四次，逐个检查结果并将每次出现计入名称摘要。其他名称和原有两份清单仍要求唯一。
