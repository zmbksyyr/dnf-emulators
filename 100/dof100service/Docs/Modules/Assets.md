# 通用资产、容器与共同事务

普通物品、装备与原有武器复用同一资产快照和 `GameSession` owner。当前支持按模板类别放入背包、堆叠与拆分、普通授予/扣除、角色金币与复活币、账号 CERA，以及背包和个人仓库/账号仓库之间的移动。普通武器、护甲、首饰和辅助装备支持已证实原生槽的穿脱交换、资格检查、完整实例保存与外观投影。typed装扮、宠物和神器详情使用同一角色profile和prepared事务保存，专用业务和协议由特殊资产模块组织。强化/增幅/附魔等创建或打造规则尚未接入，不能从保存字段或协议投影推断这些玩法已完成。

入口：[资产领域](../../Server/src/Serve100.Game/LocalAssets.cs)、[通用规则](../../Server/src/Serve100.Game/LocalItemAssets.cs)、[完整计划校验](../../Server/src/Serve100.Game/LocalAssets.Validation.cs)、[SQLite共同事务](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalAssets.cs)、[行更新](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.AssetRows.cs)、[协议](../../Server/src/Serve100.Protocol/LocalAssetsPackets.cs)、[Host](../../Server/src/Serve100.Host/LocalAssetsModule.cs)。

副本房间加载完成（Ready）后，存活且已初始化的当前角色可通过 C19 在普通背包内移动、互换物品（list0 ↔ list0），也可穿脱、交换装备（list0 ↔ list3）。神殿外围实抓：将第 42 格的装备拖到空格 44，客户端把空格 44 放在前端、装备 42 放在后端，数量为 0；由原容器规则按实际占用交换，不调换请求顺序。无需清怪或通关。

仍校验角色归属、副本和房间、容量、物品类别、实例及穿戴资格。加载中、死亡、回城恢复和剧情层切换仍拒绝；不开放仓库或其他城镇业务。移动沿用原资产事务，保留 UID 和物品详情，不改通关和奖励记录。副本内成功后发 ACK19、N13 和 N14，不发送重建角色的 N2。定向回归见 `LocalDungeonSettlementTests`。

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
