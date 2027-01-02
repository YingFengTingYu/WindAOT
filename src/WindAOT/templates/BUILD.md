# 编译原生程序

本工程由 WindAOT 生成。WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

在工程根目录执行。工程包含生成的源文件和 WindAOT 运行库。若 `runtimePack.palMode` 为 `external`，请在构建前准备目标所需的额外原生依赖。构建端需要 CMake 3.20 以上、Ninja 和匹配目标的 C/C++ 工具链。只构建受信任的输入。工程生成时选择的系统及 CPU 约束见 `windaot.json`。

@NATIVE_BUILD@

## 可选原生库

生成的应用需要 GC。原生构建默认使用 `-DDN2CPP_GC_BACKEND=unity`，开发对照可选择 `upstream`。watchOS 和 Windows 8.x 应用包依赖 Unity 分支的平台适配。使用 `DN2CPP_RUNTIME_EXPORT` 时，GC 和显式指定的原生库必须与预编译运行库匹配。`AUTO` 沿用导入的库。若旧运行库缺少依赖，请用当前源码重建。

全球化、证书链和 TLS 在导出时选定。使用与导出相冲突的 CMake 参数会报错。改变这些设置时，请重新导出并使用新的构建目录。

从源码构建独立应用时，CMake 根据导出清单判断是否需要 curl、zlib、Brotli 和 Zstandard。
无法确定依赖、清单缺失、使用外部宿主或导入预编译运行库时，沿用原有默认值。
清单只影响编译选择，工程仍包含库的源文件和许可。

如果另加原生代码依赖某个库，在 CMake 配置时显式指定对应开关，例如
`-DDN2CPP_USE_ZLIB=ON`。其余开关为 `DN2CPP_USE_CURL`、`DN2CPP_USE_BROTLI`
和 `DN2CPP_USE_ZSTD`。显式选择的 `ON` 或 `OFF` 会保存在构建目录中。
使用 `AUTO` 恢复自动选择。显式关闭必需的库可能导致链接失败。

## 内容和检查

资源与许可来自 `runfiles`。保留其相对位置。检查导出文件可用 `sha256sum -c SHA256SUMS`。该文件记录导出时的完整性，不能证明来源。运行应用时使用自己的隔离数据目录。程序的参数、驱动要求和支持的外设由输入应用决定。
