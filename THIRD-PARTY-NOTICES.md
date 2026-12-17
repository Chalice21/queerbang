# 第三方组件与许可声明

雀儿棒（QueErBang）在开发与分发中使用了下列开源组件。各组件版权归其作者所有，按各自许可协议使用。完整许可文本以各项目仓库公布为准；打包时未修改任何许可声明。

## TSLib 1.1.0（含本项目修改）

- 来源：TSLib — A free TeamSpeak 3 and 5 client library（TS3AudioBot 项目，https://github.com/Splamy/TS3AudioBot/tree/master/TSLib）
- 许可：Open Software License v. 3.0（OSL-3.0）
- 说明：本项目随附修改后的 TSLib 源码（`src/TSLib`），修改内容：目标框架调整为 `netstandard2.0`；修复 `SpanSplitter` 的 `in` 修饰符编译问题；将 `OpusEncoder`/`OpusDecoder` 由原生 libopus 改为 Concentus 纯托管实现；新增只读连接统计快照 `NetworkStats.GetSnapshot()` / `TsFullClient.GetConnectionStats()`（延迟、抖动、丢包、语音带宽），未改变协议行为。修改版同样按 OSL-3.0 提供。许可证全文见 `src/TSLib/LICENSE-OSL-3.0.txt`。

## Concentus 2.2.3

- 来源：https://github.com/lostromb/concentus
- 许可：BSD 3-Clause（OPUS 参考实现的纯 C# 移植）
- 用途：Opus 语音编码与解码（替代原生 libopus.dll）。

## NAudio 2.2.1（NAudio.Core / NAudio.Wasapi / NAudio.WinMM）

- 来源：https://github.com/naudio/NAudio
- 许可：MIT License
- 用途：WASAPI 采集/播放、音频缓冲，以及系统音频设备热插拔通知（`IMMNotificationClient`）。

## RNNoise（xiph/rnnoise）

- 来源：https://github.com/xiph/rnnoise
- 许可：BSD 3-Clause
- 用途：实时语音降噪（48 kHz 帧级 RNN 降噪器）。随安装包分发的原生库文件为 `rnnoise.dll`（win-x64），来自 NuGet 包所内置的官方构建。许可证全文见 `licenses/RNNoise-BSD-3-Clause.txt`。

## YellowDogMan.RRNoise.NET 0.1.9

- 来源：https://github.com/Yellow-Dog-Man/RNNoise.Net
- 许可：MIT License
- 用途：RNNoise 的 .NET 封装（NuGet 包 `YellowDogMan.RRNoise.NET`，内含 `RNNoise.NET.dll` 与 win-x64 原生 `rnnoise.dll`）。客户端在未启用降噪或运行库不可用时自动回退为直通音频，不强制依赖。许可证全文见 `licenses/RNNoise.NET-MIT.txt`。

## NLog 4.7.3

- 来源：https://github.com/NLog/NLog
- 许可：BSD 3-Clause
- 用途：TSLib 内部日志接口（客户端界面日志由本项目 AppLog 独立实现）。

## Newtonsoft.Json 12.0.3

- 来源：https://github.com/JamesNK/Newtonsoft.Json
- 许可：MIT License
- 用途：TSLib 内部 JSON 序列化。

## BouncyCastle（Portable.BouncyCastle 1.8.6.7）

- 来源：https://www.bouncycastle.org/csharp/
- 许可：MIT License
- 用途：TSLib 的椭圆曲线与加密运算。

## Heijden.Dns.Portable 2.0.19

- 来源：https://github.com/Shielton/Heijden.Dns.Portable
- 许可：MIT License
- 用途：TSLib 的 DNS 查询。

## Splamy.Ed25519.Toolkit 1.0.3

- 来源：TSLib 项目依赖（NuGet）
- 许可：MIT License
- 用途：TSLib 的 Ed25519 签名/验签。

## Chaos.NaCl

- 来源：https://github.com/CodesInChaos/Chaos.NaCl
- 许可：Public Domain / MIT（见项目说明）
- 用途：TSLib 的曲线 25519 相关运算。

## System.IO.Pipelines / System.Memory / System.Buffers / System.Numerics.Vectors / System.Runtime.CompilerServices.Unsafe / System.Threading.Tasks.Extensions / Microsoft.Win32.Registry / System.Security.* 等运行时辅助包

- 来源：.NET Foundation（NuGet 官方包）
- 许可：MIT License
- 用途：netstandard2.0 组件在 .NET Framework 4.8 上的兼容运行时。

## Inno Setup 6（仅安装包构建工具，不随程序运行）

- 来源：https://jrsoftware.org/isinfo.php
- 许可：Inno Setup License（允许免费分发使用其生成的安装程序）
- 中文语言文件 `installer/ChineseSimplified.isl` 来自 Inno Setup 官方源码仓库，由 Zhenghan Yang (Kira) 维护。

---

## 免责声明

雀儿棒是独立的第三方客户端，与 TeamSpeak Systems GmbH 无任何关联，也未使用其商标以外的官方支持。TeamSpeak 是 TeamSpeak Systems GmbH 的商标。使用本软件连接服务器时请遵守目标服务器的使用规则。