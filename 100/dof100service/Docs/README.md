# 文档导航

想理解项目，先看[仓库首页](../README.md)。想直接操作，查[BAT速查](../START_HERE.md)。准备修改代码，按下表阅读；无需先读全部资料。

| 目的 | 必读 | 根据影响继续读 |
| --- | --- | --- |
| 编译/启动服务端 | [Setup](Setup.md) | [Testing](Testing.md)、[排错](Troubleshooting.md) |
| 配套资源、完整下载与校验 | [BundledResources](BundledResources.md) | [资源模块](Modules/Resources.md) |
| 在客户端目录独立启动 | [ClientStartup](ClientStartup.md)、[ClientTools](../ClientTools/README.md) | [排错](Troubleshooting.md) |
| 抓包、分析“点击后无变化” | [Capture](Capture.md) | [Protocol](Protocol.md)、对应模块 |
| 了解架构与功能范围 | [Architecture](Architecture.md)、[Features](Features.md) | [框架](Modules/Framework.md) |
| 修复账号/创建/选择/退出 | [账号角色](Modules/Entry.md) | [协议依据](Protocol.md)、[存储](Modules/Storage.md) |
| 修复房间/艾尔文/格兰入口进出与移动 | [城镇](Modules/Town.md) | [资源](Modules/Resources.md)、[存储](Modules/Storage.md) |
| 格兰选图/副本首房间加载 | [副本](Modules/Dungeon.md) | [副本协议](Protocols/Dungeon.md)、[资源](Modules/Resources.md) |
| 已保存普通武器的装备显示与恢复 | [装备](Modules/Equipment.md) | [账号角色](Modules/Entry.md)、[存储](Modules/Storage.md)、LocalEntryPackets |
| 面板、普通攻击与伤害压缩 | [Combat](Modules/Combat.md) | [装备](Modules/Equipment.md)、[副本](Modules/Dungeon.md)、[资源](Modules/Resources.md) |
| 改拆包/CRC/队列/owner/取消 | [框架](Modules/Framework.md) | [Protocol](Protocol.md)、[Testing](Testing.md) |
| 改SQLite或共享事务 | [存储](Modules/Storage.md) | 所属业务模块、[框架](Modules/Framework.md) |
| 改PVF读取或资源规则 | [资源](Modules/Resources.md) | 所属业务模块及实际资源验证 |
| 背包/技能/任务/副本战斗等缺失功能 | [RepairGuide](RepairGuide.md)、[Development](Development.md) | 已有依赖模块，先补证据和真正前置能力 |
| 协作、AI任务、PR与交接 | [CONTRIBUTING](../CONTRIBUTING.md)、[AGENTS](../AGENTS.md) | [任务模板](Templates/FeatureTask.md)、[交接模板](Templates/Handoff.md) |
| 源码上传、文件集合与校验 | [RepositoryUpload](RepositoryUpload.md) | [配套资源](BundledResources.md)、[许可](../LICENSE_STATUS.md) |
| 程序包分发 | [Distribution](Distribution.md) | [发布范围](PublicationScope.md)、[许可](../LICENSE_STATUS.md) |

模块文档保存当前行为、责任、接口和限制；协议依据记录字节与消费者；入口文档记录实际操作。实现变化同步所属文件，不把一次小功能完成写成整个系统完成。现场原始日志、抓包和聊天记录留外部目录。
