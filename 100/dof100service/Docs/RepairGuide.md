# 修复前读哪些文档、从哪里下手

先读[AGENTS](../AGENTS.md)、[CONTRIBUTING](../CONTRIBUTING.md)及[Features](Features.md)，明确要修的具体行为。按[任务模板](Templates/FeatureTask.md)写出触发步骤、预期、实际、成功/拒绝及依赖。

| 要修什么 | 模块说明 | 第一处代码 | 继续追踪 |
| --- | --- | --- | --- |
| 频道/本地账号 | [Entry](Modules/Entry.md) | [LocalEntryModule](../Server/src/Serve100.Host/LocalEntryModule.cs) | ChannelEntry、LocalEntry、ChannelProtection |
| 名称/建角/列表/选角/退出 | [Entry](Modules/Entry.md) | [LocalEntryPackets](../Server/src/Serve100.Protocol/LocalEntryPackets.cs) | LocalEntryModule → LocalEntryExecutor → LocalEntry存储 |
| 进出房间/艾尔文/移动/返回点 | [Town](Modules/Town.md) | [Game LocalTownRoutes](../Server/src/Serve100.Game/LocalTownRoutes.cs) | 字段解析、资源路线、保存、通知和消费者 |
| 格兰入口/选图/副本首房间加载 | [Dungeon](Modules/Dungeon.md) | [LocalDungeon](../Server/src/Serve100.Game/LocalDungeon.cs) | LocalDungeonCatalog → LocalDungeonFlow → 原生读取与启动器兼容 |
| 已保存武器不显示/重连后丢失 | [Equipment](Modules/Equipment.md) | [LocalEquippedWeapon](../Server/src/Serve100.Game/LocalEquippedWeapon.cs) | LocalEntry存储 → Host角色适配 → Roster/Mode0/Mode1/Mode3 |
| 普通武器穿脱/包格交换/背包刷新 | [Assets](Modules/Assets.md) | [LocalAssets](../Server/src/Serve100.Game/LocalAssets.cs) | op19请求与11/9字节ACK → 单owner prepared事务 → NOTI13/14/Mode1；未知119字节保留，首次城镇投影与重复同步分开 |
| 面板或普通攻击伤害异常 | [Combat](Modules/Combat.md) | 先核对角色/武器初始化与匹配客户端计算 | 区域增益、动作倍率、目标属性、取整、压缩及同次扣血；服务端战斗计算尚未实现 |
| 半包/粘包/坏CRC/收发队列 | [Framework](Modules/Framework.md) | [PacketCodec](../Server/src/Serve100.Protocol/PacketCodec.cs) | FrameAccumulator → TcpServer → Routing |
| 保存失败/重连不一致 | [Storage](Modules/Storage.md) | [SqliteStateStore.LocalEntry](../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs) | owner/epoch/revision、COMMIT、GameSession发布 |
| 资源缺失/职业属性/区域定义 | [Resources](Modules/Resources.md) | [PvfResourceProvider](../Server/src/Serve100.Infrastructure/Resources/PvfResourceProvider.cs) | LocalCharacterTemplates / Infrastructure LocalTownRoutes |
| 技能、其他背包物品、任务等当前缺失功能 | [Development](Development.md) | 先确认客户端请求/消费者和资源 | 定义真正依赖，再沿现有五项目接入；不预猜opcode |

## 一次修复的完整流程

1. 复现并用CAPTURE保存失败时的完整帧/操作时间；没有请求时检查客户端按钮条件或缺少初始化通知。
2. 追完整路径：拆帧 → 字段解析 → 命令 → Game规则 → prepared事务 → 状态发布 → 回复/通知 → 客户端读取。确认故障发生在哪一环。
3. 改规则前确认输入、资格、消耗、结果、重复/失败、保存和恢复，未知语义登记待验。跨模块资产变化同一事务。
4. 按[Testing](Testing.md)运行实际影响验证，再联调匹配客户端；自动用例、原始兼容和UI分别记录。
5. 更新所属模块与必要协议文档，交付具体diff、被测提交和未验项。缺失依赖不能通过空接口或虚构成功回复隐藏。

客户端已有但服务端没有的能力可以依据客户端发送/读取、PVF及实际帧补齐；旧源码不是必备输入。新设计与已证实的原生行为分开，涉及新UI或客户端未知协议时明确配套客户端要求。
