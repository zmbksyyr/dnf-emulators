# 第三方来源与通知

顶层许可待定，见[LICENSE_STATUS](LICENSE_STATUS.md)。本说明记录来源，不授予整个工程或外部资源的新许可。

| 内容 | 来源/署名 | 已有许可与处理 |
| --- | --- | --- |
| 服务端和框架源码来源 | 整理自本项目私有开发快照6e8ab067e3bf7788d656c84ef28ee835fe5ca7f0；可核实旧来源贡献包括enoughnow与hongye | 不改署为整理者原创；整仓授权与贡献范围待维护者落实 |
| NativePvf100 | 原来源记录为DNF-100CN-PVF / DNF-100CNGM；原署名Copyright (c) 2026 rewio | 保留[原LICENSE](Server/Next/src/Serve100.Infrastructure/Resources/NativePvf100/LICENSE)、SOURCE-SHA256与实际代码；子许可不覆盖外部profile和游戏资产 |
| .NET、NuGet依赖 | 以实际csproj和还原依赖为准 | 各组件继续适用各自条款，二进制分发另核对通知 |

初始公开整理保留当时运行实现并调整配置示例、文档和测试样本组织；随后新增格兰入口/普通首房间加载与已保存单武器投影。初始来源对照及后续代码基线在[SourceOrigin](Docs/SourceOrigin.json)中登记，当前文件摘要见交付清单。新仓库不携带原Git对象或完整私有历史，但仍保留必要来源与署名。

增加第三方代码时记录实际来源、版本、改动和许可范围，不由邻近MIT推导所有文件的许可。

二进制发布保留.NET运行时通知与各NuGet依赖metadata；SQLitePCLRaw包的Apache许可文本见[Apache-2.0](Licenses/Apache-2.0.txt)。此依赖许可不覆盖本仓库顶层。

## 本次配套运行资源

按维护者明确要求交付Server/Next/Data/resource-manifest.json列出的频道脚本、Script.pvf、sk.dat和资源解码配置。PVF及sk.dat原样取自此次匹配客户端；另两项取自已验证可运行的服务端配套资料。保留其现有来源，不将它们署名为整理者原创，也不声称子目录源码许可覆盖这些资源。精确来源与范围见[BundledResources](Docs/BundledResources.md)。本次未推送、部署或代维护者作出第三方资源授权判断。
