# 普通装备与专用穿戴投影

当前范围包括普通武器、护甲、首饰、辅助装备的完整实例与已证实原生槽，以及[时装、宠物与宠物装备](SpecialAssets.md)的专用详情。数据库、角色列表、Mode0/1/3、首轮城镇与回城投影读取同一个角色快照。城镇请求19接入背包/仓库/穿戴移动与交换，详细合同见[Assets](Assets.md)。[商店和任务](../GameplayMigration.md)经共同事务授予普通物品；另接入下述标准强化、增幅、锻造、宝珠附魔与智慧产物装备改造。不默认发测试装备，耐久消耗和服务端完整装备战斗加成汇总仍未接入。

入口：[LocalEquippedWeapon](../../Server/src/Serve100.Game/LocalEquippedWeapon.cs)、[角色存储](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs)、[Host角色适配](../../Server/src/Serve100.Host/LocalEntryModule.cs)、[装备字节](../../Server/src/Serve100.Protocol/LocalEntryPackets.cs)。

## 分篇索引

> 原文按主题拆为以下各篇，每篇不超过 30KB；点击小节直接打开所在篇。

| 小节 | 所在篇 |
| --- | --- |
| [保存与读取](Equipment-01.md#保存与读取) | [01](Equipment-01.md) |
| [林纳斯武器幻化](Equipment-01.md#林纳斯武器幻化) | [01](Equipment-01.md) |
| [魔法封印解除](Equipment-01.md#魔法封印解除) | [01](Equipment-01.md) |
| [NPC装备修理](Equipment-01.md#npc装备修理) | [01](Equipment-01.md) |
| [标准装备打造](Equipment-01.md#标准装备打造) | [01](Equipment-01.md) |
| [怪物卡片合成与升级](MonsterCards.md) | [卡片](MonsterCards.md) |
| [称号簿的展示动画](TitleAnimation.md) | [称号](TitleAnimation.md) |
| [诺顿铭刻、杜罗西升级、继承、转换书、裂魂气息、普雷制作与黑暗权能](EquipmentTransfer.md) | [装备转移](EquipmentTransfer.md) |
| [后续改造规则](Equipment-01.md#后续改造规则) | [01](Equipment-01.md) |
| [字节与验证](Equipment-01.md#字节与验证) | [01](Equipment-01.md) |
| [装备品级调整箱](Equipment-01.md#装备品级调整箱) | [01](Equipment-01.md) |
| [副本装备耐久保存](Equipment-01.md#副本装备耐久保存) | [01](Equipment-01.md) |
| [流浪武士副武器槽24](Equipment-02.md#流浪武士副武器槽24) | [02](Equipment-02.md) |
| [打造与战令进度](Equipment-02.md#打造与战令进度) | [02](Equipment-02.md) |
| [BUFF强化登记](Equipment-02.md#buff强化登记) | [02](Equipment-02.md) |
