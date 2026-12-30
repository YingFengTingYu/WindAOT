# 编译原生程序

本工程由 WindAOT 生成。WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

在工程根目录执行。工程包含生成的源文件和 WindAOT 运行库。若 `runtimePack.palMode` 为 `external`，请在构建前准备目标所需的额外原生依赖。构建端需要 CMake 3.20 以上、Ninja 和匹配目标的 C/C++ 工具链。只构建受信任的输入。工程生成时选择的系统及 CPU 约束见 `windaot.json`。

@NATIVE_BUILD@

## 内容和检查

资源与许可来自 `runfiles`。保留其相对位置。检查导出文件可用 `sha256sum -c SHA256SUMS`。该文件记录导出时的完整性，不能证明来源。运行应用时使用自己的隔离数据目录。程序的参数、驱动要求和支持的外设由输入应用决定。
