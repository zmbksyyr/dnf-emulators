# 功能与验收状态 · 资产、装备与存储

> 返回索引：[Features.md](Features.md)

| 功能ID | 用例 | 代码入口 | 公共自动验证范围 | 当前候选客户端UI |
| --- | --- | --- | --- | --- |
| EQUIPMENT-WEAPON-PROJECTION | 已保存普通武器的读取、外观与穿戴投影 | LocalEquippedWeapon/LocalEntry存储/LocalEntryPackets | 独立字节、升级/回滚/约束、城镇与副本TCP、替换owner和重启 | 生锈的武士刀、屠戮之刃的穿戴及物攻面板已观察；背包、在线穿脱及全部特殊效果未验收 |
| ASSET-WEAPON-MOVE | 已保存普通武器包格9..64↔穿戴槽12，穿脱、交换与恢复 | LocalAssets/LocalAssetsPackets/LocalAssetsModule；[合同](Modules/Assets.md) | 独立请求/成功/拒绝字节、实例和opaque守恒、SQLite回滚、真实TCP、取消/未知COMMIT/发送失败和重启；实际执行见候选收据 | NOT_OBSERVED，原有武器显示观察不能代替在线穿脱验收 |
| GAMEPLAY-ASSETS | 普通装备、完整背包、钱包与个人/账号仓库 | LocalAssets/LocalItemAssets；[合同](Modules/Assets.md) | 完整实例守恒、材料化、共同事务及恢复 | NOT_OBSERVED |
| INVENTORY-SORT | 城镇普通背包当前分类按槽位压紧（C20参数0） | LocalInventorySort；[范围](Modules/Assets-02.md#普通背包排列) | 完整实例/锁/快捷栏保护、SQLite回滚、真实TCP和重复/重连；其他排序参数未接入 | UI_PENDING |
| ITEM-PROTECTION | 普通栏非空装备的装备锁267与位置锁705设置、ACK/251推送及持久化 | LocalItemProtection/LocalAssetsModule；[范围](Modules/Assets-02.md#装备锁与位置锁设置)、[字节](Protocol-02.md#物品锁设置267与705) | 抓包体/ACK/251字节、合法/空槽/非法/重复不写、state/sort_lock重读、整理保留与移动阻断；仅设置 | NOT_OBSERVED；解锁/取消/倒计时/重登/整理/换槽无语义 |
| NPC-EQUIPMENT-REPAIR | 普通NPC单件/全部修理、基础PVF费用、金币与耐久共同保存 | LocalEquipmentRepair/LocalCommerce；[范围](Modules/Equipment-01.md#npc装备修理) | 独立23字节、单精度费用、目录资格、SQLite原子扣费/回滚/恢复和真实TCP；已知改造字段仅准入已核对全1倍率，不含契约/快捷或耐久消耗 | 单件护肩修理已由用户验收：扣87金币、恢复48/48、重新选角保留；全部修理及其他入口UI_PENDING |
| EQUIPMENT-CRAFT | NPC 与便携强化、增幅、武器锻造、固定等级券和单颗宝珠附魔 | LocalEquipmentCraft/LocalEquipmentCraftCatalog；[范围](Modules/Equipment-01.md#标准装备打造) | 原生80/430/272、实际本版费用/概率/返还、完整实例和共同资产事务；不含保护券、随机等级券、净化、卡片升级或附魔师店铺 | 标准增幅及重选保存已由用户于2026-10-16验收；便携器、固定等级券、强化、锻造和附魔仍待游戏内验收 |
| INVENTORY-DISCARD | 城镇普通自由交易装备、药剂和材料的整件/指定数量丢弃 | LocalInventoryDiscard/LocalCommerce；[范围](Modules/Assets-01.md#普通背包丢弃) | 原生C18与完整ACK、来源UID/数量/锁/冻结资源许可、共同事务和背包同步；不含任务/特殊容器或地面扔物 | 单件护肩丢弃ACCEPTED：用户确认物品删除、重选后仍消失且无断线；堆叠指定数量和批量UI_PENDING |
| ITEM-QUICK-SLOTS | 装备/消耗品快捷格3～8、双向移动、交换/拆分合并及保存；获取先堆叠、消耗品优先空快捷格，接入原生新增分类提示 | LocalItemQuickSlots/LocalAssets；[范围](Modules/Assets-01.md#物品快捷栏与获取落位) | 同UID完整实例、类别/锁/容量、SQL回滚/恢复、原op19/44/18组合及奖励合并 | UI_PENDING；原客户端移动拒绝已捕获，修复后的实际显示和快捷使用待用户验收 |
| ASSET-CARRY-CAPACITY | 普通背包重量/携带金币上限、金币4亿至12亿付费扩充、开放格位、三阶段商城扩容 | LocalAssetCarrying/LocalGoldExpansion/LocalInventoryExpansion；[资产](Modules/Assets.md)、[商城](Modules/Commerce.md) | 普通业务入口与SQL复验、旧超限可减量、schema7保留、扩容费用与容量共同提交 | NOT_OBSERVED；由用户验收金币扩充按钮/额度、扩容后格位、余额及重连 |
| MAGIC-SEAL-UNSEAL | 城镇金币解除魔法封印、PVF词条池和费用、明确临时抽取策略1 | LocalMagicSeal/LocalPvfMagicSealCatalog；[装备](Modules/Equipment-01.md#魔法封印解除) | 对应资源、字段、SQLite原子扣费/回滚/恢复及TCP393用例；卷轴与再次改造未接入 | NOT_OBSERVED；由用户验收解封窗口、词条、费用与重连 |
| STORAGE-MIGRATION | 模块结构版本、连续历史升级和统一武器资产 | SqliteSchemaMigrations；[存储](Modules/Storage.md) | 冻结历史DDL、整链事务、版本/结构拒绝、v4数据与兼容视图、失败重试 | NOT_APPLICABLE，内部结构升级没有独立UI |
| PVF-CACHE | 有界文本/块缓存、并发加载与关闭等待 | PvfResourceProvider/ResourceReadCache；[资源](Modules/Resources.md) | 合成多块PVF的预算、同键共享/异键进度、源变化拒绝、故障重试及释放；实际资源由full单独核验 | NOT_APPLICABLE，读取机制没有独立UI |
| FRAMEWORK-BOUNDARY | 队列、状态owner、取消、事务和日志 | GameSession/TcpServer/SqliteStateStore | 正常和故障边界、启停、端口与长路径 | 无客户端UI用例，NOT_APPLICABLE |
