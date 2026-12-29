# 普通商店与邮件

附魔师、炼金术师和控偶师的单件提取 C408 已接入。工具保留、奖励与经验的规则见[副职业提取](ExpertExtraction.md)。

普通NPC装备修理23复用本模块owner和资产事务，费用、范围及专用写入复验见[装备修理](Equipment-01.md#npc装备修理)。

装备售价与分解基础价值读取物品自身的 `[value]`（缺少时使用 `[price]`），不把 `[all skill item container]` 内的技能数值当作售价。同层重复价格、未闭合或不匹配的技能容器仍拒绝。已保存的摧枯拉朽胸甲100070719可按此规则正常预热，无需删除装备或修改PVF。

普通装备和武器的卖店价按 100 版确认框计算。取 `equipment/pricetable.tbl` 的 `[rate]` 首项（本版 200‰），有耐久时再乘当前耐久与最大耐久之比，最高按满耐久算。先按客户端单精度顺序计算并截断，再乘 90 除 100 取整。残破的牛皮短裤 12400 满耐久 27/27，`[value] 288` 得 57，九折后实收 51。每件分别计算后汇总。堆叠物仍按原单价出售，GM 指定的售价直接作为最终单价。分解与提取沿用未扣耐久和九折的基础价值。

普通 NPC 分解（C26，工具 FFFF）与分解师自己的分解机（C235）均不因强化、锻造或增幅本身拒绝装备。附加数值随原装备一起消失，不增加配方外产物。分解师自用机器按副职业表扣耐久、发基础产物，灵魂按公共分解表计算；史诗可出史诗灵魂，神话可出神话引导之光。提取器仍限制锻造、增幅装备。背包位置、锁定、过期、禁止分解、产物配方和实际容量仍须通过校验；原实例和全部材料在同一事务保存，批次失败回滚。

副职业机器只认机器主人：C235 与 C593 的主人编号等于自己时走自己的机器，否则必须先用 C591 访问同场景的摊位。客人出装备、卡片、材料和费用，摊主得到金币并承担耐久与经验，两个账号在同一 SQLite 事务提交。分解按件收费，附魔每次收一份，单价上限 10000。摊位只存在于在线世界，不写存档。协议见[副职业摊位](../Protocol-04.md#副职业摊位)。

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
