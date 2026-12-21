# 普通商店与邮件

普通NPC装备修理23复用本模块owner和资产事务，费用、范围及专用写入复验见[装备修理](Equipment-01.md#npc装备修理)。

装备售价与分解基础价值读取物品自身的 `[value]`（缺少时使用 `[price]`），不把 `[all skill item container]` 内的技能数值当作售价。同层重复价格、未闭合或不匹配的技能容器仍拒绝。已保存的摧枯拉朽胸甲100070719可按此规则正常预热，无需删除装备或修改PVF。

NPC分解允许强化等级0～31且119B核心强化值与语义一致的普通装备，不再仅因带强化拒绝；未解除魔法封印本身不要求先解除。产物沿既有PVF模板分解配方及本服兼容计算，不添加未经核实的强化额外奖励。锻造、增幅、锁定、到期、租赁和明确禁止分解的来源仍由既有资格及资源检查拒绝。原实例扣除与全部材料在同一事务保存，失败回滚，重复成功请求不再次消耗或发奖。非容量业务拒绝使用中性失败并追加具体公告，只有真实容量不足继续采用容量错误；客户端实际提示待游戏内验收。

DPL任务完成券礼盒490016727的七个奖励已纳入完整普通获取模板；原先“物品栏空间不足”来自不支持的`etc1`奖励类型，并非背包真实占满。开盒仍沿既有160原子资产事务，完成券使用及未确定用途的保留策略见[任务完成券](Quests-01.md#任务完成券)。

普通栏C20是物品栏排列（`SORT_ITEM`），不是物品使用：不执行使用效果、不扣物品或钱包。它不会留下pending use阻断魔法封印装备操作及分解；已接入的排序范围、未接入的容器与参数以及失败回复见[协议](../Protocol-03.md#物品栏排列20)。这不表示药水等普通消耗品效果已接入；客户端UI仍待游戏内验收。

本模块接入当前五层源码和已有 `GameSession` 串行 owner。入口为 [Game 业务](../../Server/src/Serve100.Game/LocalCommerceExecutor.cs)、[只读目录](../../Server/src/Serve100.Infrastructure/Resources/LocalCommerceCatalog.cs)、[普通模板](../../Server/src/Serve100.Infrastructure/Resources/LocalPvfItemTemplates.cs)、[协议](../../Server/src/Serve100.Protocol/LocalCommercePackets.cs)与 [Host 路由](../../Server/src/Serve100.Host/LocalCommerceModule.cs)。所有资产、钱包、邮件与领取状态复用 `PrepareGameplayChangeAsync` 的同一 SQLite 事务，没有另一套账号 owner 或发奖数据库。

## 分篇索引

> 原文按主题拆为以下各篇，每篇不超过 30KB；点击小节直接打开所在篇。

| 小节 | 所在篇 |
| --- | --- |
| [实际范围](Commerce-01.md#实际范围) | [01](Commerce-01.md) |
| [商城疲劳药的角色每日限购](Commerce-01.md#商城疲劳药的角色每日限购) | [01](Commerce-01.md) |
| [时装购买与固定期限](Commerce-01.md#时装购买与固定期限) | [01](Commerce-01.md) |
| [复活币、宠物蛋与金秋礼包](Commerce-01.md#复活币宠物蛋与金秋礼包) | [01](Commerce-01.md) |
| [固定开箱与变身咒书](Commerce-02.md#固定开箱与变身咒书) | [02](Commerce-02.md) |
| [物品栏扩展券](Commerce-02.md#物品栏扩展券) | [02](Commerce-02.md) |
| [启动资源预算验证](Commerce-02.md#启动资源预算验证) | [02](Commerce-02.md) |
| [字节与回复顺序](Commerce-02.md#字节与回复顺序) | [02](Commerce-02.md) |
| [邮件与重复请求](Commerce-02.md#邮件与重复请求) | [02](Commerce-02.md) |
| [PVF 固定礼盒与普通自选礼盒](Commerce-03.md#pvf-固定礼盒与普通自选礼盒) | [03](Commerce-03.md) |
| [未接入范围与验收](Commerce-03.md#未接入范围与验收) | [03](Commerce-03.md) |
| [赛丽亚圣者金币礼盒兑换](Commerce-03.md#赛丽亚圣者金币礼盒兑换) | [03](Commerce-03.md) |
| [赛丽亚DPL商品与直升100胶囊](Commerce-04.md#赛丽亚dpl商品与直升100胶囊) | [04](Commerce-04.md) |
| [金秋装扮套装自选领取](Commerce-04.md#金秋装扮套装自选领取) | [04](Commerce-04.md) |
| [被封印的古代遗物与解封咒书](Commerce-04.md#被封印的古代遗物与解封咒书) | [04](Commerce-04.md) |
| [变身咒书服务端对接](Commerce-04.md#变身咒书服务端对接) | [04](Commerce-04.md) |
| [契约购买与角色服务](Commerce-04.md#契约购买与角色服务) | [04](Commerce-04.md) |
| [容量扩展券与金库阶段礼包](Commerce-04.md#容量扩展券与金库阶段礼包) | [04](Commerce-04.md) |
| [普通及周期袖珍罐](Commerce-04.md#普通及周期袖珍罐) | [04](Commerce-04.md) |
| [角色更名卡](Commerce-04.md#角色更名卡) | [04](Commerce-04.md) |
| [宠物饲料与成长经验](Commerce-04.md#宠物饲料与成长经验) | [04](Commerce-04.md) |
| [宠物改名卡](Commerce-04.md#宠物改名卡) | [04](Commerce-04.md) |
| [积分商店购买与积分魔袋](Commerce-04.md#积分商店购买与积分魔袋) | [04](Commerce-04.md) |
| [NPC静态材料与限购购买](Commerce-04.md#npc静态材料与限购购买) | [04](Commerce-04.md) |
