# 通用资产、容器与共同事务

普通物品、装备与原有武器复用同一资产快照和 `GameSession` owner。当前支持按模板类别放入背包、堆叠与拆分、普通授予/扣除、角色金币与复活币、账号 CERA，以及背包和个人仓库/账号仓库之间的移动。普通武器、护甲、首饰和辅助装备支持已证实原生槽的穿脱交换、资格检查、完整实例保存与外观投影。typed装扮、宠物和神器详情使用同一角色profile和prepared事务保存，专用业务和协议由特殊资产模块组织。强化/增幅/附魔等创建或打造规则尚未接入，不能从保存字段或协议投影推断这些玩法已完成。

入口：[资产领域](../../Server/src/Serve100.Game/LocalAssets.cs)、[通用规则](../../Server/src/Serve100.Game/LocalItemAssets.cs)、[完整计划校验](../../Server/src/Serve100.Game/LocalAssets.Validation.cs)、[SQLite共同事务](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalAssets.cs)、[行更新](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.AssetRows.cs)、[协议](../../Server/src/Serve100.Protocol/LocalAssetsPackets.cs)、[Host](../../Server/src/Serve100.Host/LocalAssetsModule.cs)。

普通装备在副本内可通过原C19在背包list0与穿戴list3之间穿脱、交换。当前owner/run有效、角色存活且已初始化，处于Ready及已加载的声明房间、没有场景恢复或剧情层切换时开放；房间仍有怪物或副本尚未通关不阻止换装。加载中、死亡和回城过渡仍拒绝，仓库及其他城镇业务不因此开放；德利拉交易和魔法封印解除的资格规则不由此放宽。职业、等级、技能、锁、期限、槽位、实际容量和完整实例规则继续执行，原资产事务保存UID/core/detail及角色revision，不改通关、翻牌资格或奖励收据。包格式沿用ACK19、背包、穿戴和角色投影；武器同时刷新外观。`LocalDungeonSettlementTests`中副本装备移动用例覆盖有怪未通关与正式结算后的穿脱、占用槽交换、重复、SQL回滚、冷读取与旧owner拒绝；客户端实际穿戴显示待用户验收。

## 分篇索引

> 原文按主题拆为以下各篇，每篇不超过 30KB；点击小节直接打开所在篇。

| 小节 | 所在篇 |
| --- | --- |
| [神话装备变体](Assets-01.md#神话装备变体) | [01](Assets-01.md) |
| [物品快捷栏与获取落位](Assets-01.md#物品快捷栏与获取落位) | [01](Assets-01.md) |
| [普通背包丢弃](Assets-01.md#普通背包丢弃) | [01](Assets-01.md) |
| [一份资产事实](Assets-01.md#一份资产事实) | [01](Assets-01.md) |
| [规划与提交](Assets-01.md#规划与提交) | [01](Assets-01.md) |
| [携带限制与背包容量](Assets-01.md#携带限制与背包容量) | [01](Assets-01.md) |
| [请求与投影](Assets-02.md#请求与投影) | [02](Assets-02.md) |
| [验证边界](Assets-02.md#验证边界) | [02](Assets-02.md) |
| [普通背包排列](Assets-02.md#普通背包排列) | [02](Assets-02.md) |
| [账号金库金币](Assets-02.md#账号金库金币) | [02](Assets-02.md) |
