# Agent-02 新功能发现（shard-03 / shard-04）

## 结论

**无。** 本轮在 shard-03、shard-04 及可读参考源码中**未发现总账（`feature-ledger-2026-12-15.csv`，781 键）之外的新功能**，因此不向 `new-features-inbox.csv` 追加新键。

## 核对依据

1. **S9A1 源码全覆盖**：`S9A1/Server/src` 的 `Serve100.Host` / `Serve100.Protocol` / `Serve100.Game` 文件名逐一与总账 `代表文件/类` + `其他同名文件` 比对，未发现未被总账引用的 `.cs` 文件（`Program.cs`/`Routing.cs`/`ServerOptions.cs`/`TcpServer.cs`/`Contracts.cs`/`ChannelEntry.cs` 为入口/基础设施）。
2. **精灵之诗未引用 partial 均为已登记功能**：`FreshRoot` 下 12 个未直接出现在总账文件名中的文件为 `CharStore.Adjustments.cs`、`CharStore.BattlePass.cs`、`CharStore.EquipmentCraft.cs`、`CharStore.Revival.cs`、`DungeonRewards.Wisdom.cs`、`GameServer.Adjustments.cs`、`GameServer.BattlePass.cs`、`GameServer.EquipmentCraft.cs`、`GameServer.InventorySort.cs`、`GameServer.OculusFlow.cs`、`GameServer.Tutorials.cs`、`GameServer.Wisdom.cs`，分别对应总账已存在的 `adjustment`/`battlepass`/`equipmentcraft`/`revival`/`wisdom`/`inventorysort`/`oculus*`/`tutorial` 等键，不构成新功能。
3. **shard-03/04 行全部来自总账**，本轮新增判断只做“归并/归类”，不新增功能键。

## 需集成者关注的“新增候选”（均已在总账，非总账外）

以下为两分片 `检查结果=新增-待归类` 的行，建议集成者确认后决定保留独立键还是并入既有键（当前状态维持 `待抓`；S9A1 与成品服运行时均未证实）：

| 分片 | 功能键 | 来源 | 依据 / 代表文件 | 建议归并 |
|---|---|---|---|---|
| shard-03 | `awakeningtrial` | 精灵 | 觉醒试炼副本 `100000194` 死亡/结算特判（`GameServer.AwakeningTrial.cs`）；S9A1 无同名（`firstawakening` 为 7123 副本，不同） | 待确认是否与 `firstawakening` 相关；否则保留独立键并验证成品服 |
| shard-03 | `chester` | 精灵 | Chester 副本 `100000176-181` 房间数据校验（`Packets.Chester.cs`）；非独立协议，随 dungeon 流程 | 可考虑并入 `dungeon` 内容项；否则保留 |
| shard-03 | `cutscene` | 精灵 | 剧情观看记录 `watched_cutscenes`（`CharStore.Cutscenes.cs`）；S9A1 无该状态 | 可能并入 `questcinematic`/`noirecinematic` |
| shard-03 | `enlightenmentscene` | 精灵 | 启示场景副本 `100000175/100000443` 死亡结算特判（`GameServer.EnlightenmentScene.cs`） | 保留独立键；`enlightenmentscroll` 已建议并入本键 |
| shard-03 | `factionchoice` | 精灵 | 任务阵营分支 `3870-3874`（`CharStore.FactionChoices.cs`）；S9A1 quest 无该分支 | 可并入 `quest` 子项 |
| shard-03 | `level100mail` | 精灵 | 满级 100 最高天奖励邮件 6 格（`AuctionHouse.cs` / `CharStore.Level100Mail.cs`）；S9A1 无对应（`level100capsule` 为升级胶囊，不是同一功能） | 保留独立键；需成品服验证 |
| shard-03 | `sewing` | 精灵 | 缝纫系统（`CharStore.Sewing.cs`，材料 `490710946`/`490710947`）；S9A1 无；C2S 未确认 | 保留独立键；需成品服验证 |
| shard-04 | `famestatecn115` | 115CN | 名望字段固定偏移（`FameStateCn115.cs`，角色列表 68 / 进城实体 146 / 属性块 21）；S9A1 无名望投影 | 属 115 协议布局细节，可并入 `characterrostercn115`/`rosterbuilder` 族；保留亦可 |
| shard-04 | `petskin` | 精灵 | 宠物皮肤解锁 C507/C857 等（`GameServer.PetSkin.cs`）；S9A1 无 PetSkin 路由，仅 `specialasset` 有皮肤槽 | 保留独立键或并入 `specialasset`/`pet*` 族 |

## 家族级新增候选（已在总账，建议先家族内合并，再判断是否成品服新增）

这些不是新键，但都是 ref/精灵独有、S9A1 无实现的成组功能，建议集成者按“一个功能一个键”收口（本分片已把子文件行标为 `别名-待合并` 指向主键）：

- **Anton 团本**：`anton`（主）、`antonraid`、`antoncontract`、`antonentry` —— 成品服运行时据称出现 `AntonRaid`，建议优先确认。
- **Companion 伙伴**：`companion`（主）、`companioncontrol`、`companionplan`、`companionprogression`、`companionprojection`、`nativecompanionevidence`。
- **Ozma 团本**：`ozmaraid`（主）、`ozmaentry`、`ozmarun`。
- **Sirocco 团本**：`siroccoraid`（主）、`siroccorun`、`siroccoraidentry`、`siroccodungeon`、`siroccochallenge*` 等。
- **Evildom**：`evildomtransition`（主）、`evildomrun`、`evildombossdrop`。
- **BladeSong**：`bladesong`（主）、`bladesongshop`、`bladesongdungeon`、`bladesongrestriction`。
- **OnlineEvent**：`onlineevent`（主）、`event`（ref Handler）。

## 总账合并口径问题（供集成者参考，本轮未改总账）

1. `character` 行把 ref `CharacterService.cs`（角色管理服务）与 S9A1 `LocalCharacterServices`（角色服务权益：自动修理/HPMP/七倍 buff）按名称合并，语义不同，建议拆分或改名。
2. `char`（精灵 CharStore）与 `charrow`、`characterservice`、`characterrepository` 等存档层键重叠，本轮 `char` 建议并入 `sqlitestate`，`characterservice` 建议并入 `character`。
3. `faterewardboxe` vs `faterewardbox`、`fateboxe` vs `fatebox`、`dungeoncardluck` vs `dungeonluck` 属归一化拆分；本轮 `faterewardboxe` 已建议并入 `faterewardbox`，其余建议集成者核对是否同文件拆分。
4. `starterequipment`（`_bteam`）与 `characterequipment`（ref）均指向初始装备，本轮都建议并入 `entry`，请确认 `entry` 是否合适的目标键。
