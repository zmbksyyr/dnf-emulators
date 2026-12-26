# 冥灵之塔

接入亡者峡谷 `worldmap100` 的冥灵之塔入口 `100002473`（`100002473 -1`）。本模块只复用现有 gate100 选图与通用副本链路，不新增 opcode、成功包字节或奖励字段。

> 正式服务端的入场、逐层推进、限时、奖励与结算由 [ValleyTower](ValleyTower.md) 负责：一局从入口房连续打到 100 层。本文描述的“一局一层”只适用于资源目录和未安装该模块的执行器，相关待证项以 ValleyTower 为准。

## PVF 证据

- `worldmap100`：`[dungeon]` 含 `100002473 -1`，`[towers area]` 名称为 `亡者峡谷`。
- `Dungeon/KContents2/Tower_Of_Grave/Tower_Of_Grave.dgn`：名称 `冥灵之塔`，`[dungeon type]` 为 `tower of grave`，`[minimum required level]` 100，`[basis level]` 135，`[designate dungeon difficulty]` 2，`[limit party count]` 1，`[no fatigue]`、`[disable drop item]`、`[coin limit]` 0；没有 `[required item]` 邀请函字段。`[maze info]` 声明 1×12 的 `II / KK…KK / CC` 格子和 12 个 `[map specification]` 房间。
- 地图：`100003239` 是 `(0,11)` 入口；`100003240`～`100003249` 是 `(0,10)`～`(0,1)` 的十层战斗房；`100003254` 是 `(0,0)` 的 Boss/起点房。入口房没有 `[monster]`；其余 11 张地图各有一行占位怪 `1 1 0 680 300 0 1 1 \`[fixed]\` \`[normal]\``，真实怪物由参数表按层替换。
- `etc/dungeonetc/towerofgravedungeoninfo.etc`：`[dungeon index]` 100002473，`[max stage]` 100，`[stage time]` 60，`[start stage balance value]` 10，`[reward coin limit]` 1500，`[monster list]` 20 个怪（`109012919`…`109012947`，全部在 monster index 中），`[bonus monster index]` 109012948，`[monster type by stage]` 每 10 层循环 `normal, normal, named, normal, normal, named, normal, normal, named, boss`，`[floor monster upgrade rate]` 600 个整数，`[stage reward]` 100 行、`[rank reward]` 6 行、`[bonus reward]` 的 `[default]` 与 `[probability]` 表均可读。实际 PVF 测试会校验这些字段、12 房可达性、占位怪替换和逐层绑定。
- 本服按 `etc` 的 10 层循环和 100 层上限计算：第 `floor` 层（1～100）使用格子 `y = 10 - (floor-1) % 10`、怪物 `Monsters[(floor-1) % 20]`、品质 `Ranks[(floor-1) % 10]`（`normal=0`、`named=2`、`boss=3`），等级统一为 `basis level` 135。该公式与 115 `PvfGraveCatalog.StageCell` / `PvfAdventureBuilder.BuildGrave` 一致。

## 115 参考与本服适配边界

115 的 `GraveRun` / `GraveRunStore` 把一次入场做成“一局 100 阶段”：同一局内生成当前阶段场景（`ClearMap` 为当前层地图），清层后玩家向上一格移动触发下一阶段；另有 60 秒阶段计时、奖励必得层与翻倍/奖励阶段、阶段金币与排名金币奖励、每周 6 个不同角色名册、断线挂起/恢复状态机。

**本服把 115 的“一局 100 阶段”适配为“一局一层”**，因为 `LocalDungeonState` 只承载一个固定 `Definition` 和一次 `DungeonCleared`：

- 一次 `C16` 只进入当前已通关层数 + 1 的那一层；一层通关后结算被拒绝，玩家用既有 `C42` 通用回城回城，再从 gate100 用同一入口 `100002473` 进入下一层。客户端是否真的按“回城→再进”显示下一层，**需要游戏内验收**；100cn 没有成功进本/清层抓包。
- 100 个绑定定义都保留 dungeon id `100002473`，层号写入 `LocalDungeonDefinition.GraveFloor`。每层的 `Start` 与 `BossX/BossY` 都是该层战斗房（除入口外的房间均只有该层一只阶段怪，入口房 `(0,11)` 仍为空）；清掉这只唯一的阻塞阶段怪即结束本层。`normal`/`named` 品质不是 `Type3`，因此 `DungeonClearEvidence` 对 Grave 层增加“Boss 房即阶段房且房间已清空”的判定。
- **周名册**：每账号每周最多 6 个不同角色有 `grave-entry` 收据（`LocalGraveRules.CharacterLimit = 6`）。已在名册内的角色可再次进入；第 7 个新角色拒绝。周界使用 `LocalOculusEntryRules.Periods(now).Week`（UTC+8 周四 06:00 换周），与 115 的 `DazzlementStash.Week` 同口径。周名册来自 115 `GraveRunStore.CanEnter`，100cn PVF 没有名册字段，**是本服政策**。
- 115 的 `DisconnectSeconds=300`、阶段计时、奖励、翻倍、初始阶段概率、排名等参数只保留在 115 参考中，本切片没有引入其配置或计时表。

## 入场与持久化

- 只有 `worldmap100` 的 `100002473` 是选择器权限；角色需 `Gameplay.Initialized` 且等级 ≥ 100，`C16` 仅接受难度 2、无挑战阶段；加入 `PartyUnsupported`，组队不能绕过单人限制。入场零疲劳，不扣任何物品（本 PVF 没有 `[required item]`）。
- 服务端读取当前角色的 `grave-clear:` 收据，取从第 1 层起连续通关的层数 + 1 作为本次实际层；第 100 层已通关后拒绝新入场。实际层号、怪物与品质写入 `grave-entry:{run}` 收据并随入场同一次 prepared 资产事务提交；`RequestedDungeon` 与 `Dungeon` 都为 `100002473`，不伪装成别的 dungeon。
- 入场收据字段：策略版本、角色、run、请求 dungeon、层号、dungeon、周界、seed、绑定定义哈希、阶段怪代码与品质。`RequireEntry` 同时核对当前 run 是否仍与收据、冻结定义（`Start == Boss`、一只阶段怪、代码/品质/哈希）一致；Loading 重放核对同一收据，不重复写收据或重复扣东西。

## 清层、死亡与回城

- `C16` 成功后沿用既有 `S1/16`、`S0/5`、C37/C39/C123/C42 等通用副本链。阶段怪死亡走通用 C39 路径：经验被禁用（0），普通掉落、清物掉落与清场奖励均被禁用（`UsesOrdinaryRewards/UsesOrdinaryMonsterDrops = false`、`DisableClearReward = true`）。
- 层内唯一阻塞阶段怪死亡、`DungeonCleared` 为真时，除该次 `dungeon-death` 收据外，同次事务写入 `grave-clear:{run}`，引用入场收据、实际层/dungeon/哈希、周界与终局死亡收据；重放不重复写。收据或关联被改动时 `Cleared`/`NextFloor` 直接失败，不推进下一层；重复层号也会失败。
- 玩家死亡继续走通用自身死亡合同与死亡收据。115 `BuildGrave` 对每间房都设 `CanRebirth = false`，故本服对 Grave 的 `LocalCoinRevivalCommand` 返回 `Rejected` 且不扣币；超时回城与 `C42` 回城仍走通用 `LocalDungeonReturnCommand` 事务。死亡不清层、不回退已通关层数；再次进入仍是同一层。
- `C117`/`C46`/`C69`/`C70`/`C71`/`C72` 等结算回调在进入结算前统一返回 `Rejected`（`Grave tower result board and rewards are not verified for this client`），不创建 `dungeon-settlement:` 收据、不发奖励、不翻牌。

## 未实现与待证

- **局内逐层推进（115 的同一 run 内向上走一格进入下一阶段）未接入**；本服以“回城再进”映射下一层。未发送任何猜测的下层触发包、场景重建包或清层结果板包。
- 60 秒 `[stage time]` 阶段超时/失败、奖励阶段（`[bonus stage probability]`、`[bonus stage chance]`、bonus monster）、阶段奖励与排名奖励（金币/道具/邮件/翻牌）、每周最佳层数与金币上限、断线挂起/重连恢复均未实现；相关 PVF 字段已在校验后的目录解析中验证，但不参与发放。
- 100cn 成品服抓包只证实“入口图能看到冥灵之塔”，没有 `100002473` 的 `C16` 入场或清层样本。难度 2 来自 DGN `[designate dungeon difficulty]` 与 115 `EntryDifficulties`；本服按此要求，若客户端实际发送别的难度字段将拒绝。所有这些规则以 PVF + 115 参考重建，属于本服推断，不能当作 100cn 线上原样行为。

## 证据与验证

- 100cn 抓包目录 `20261219-024908_…塔类副本…`：截图可见亡者峡谷入口与灵魂之冢/悲叹之塔等格子，但没有冥灵之塔进本样本；本模块没有用其猜测任何新包字节，只复用本仓库既有 gate100 选图/`C16`/`C39`/`C42` 实现。
- 115 的 `GraveRun.cs`、`GraveRunStore.cs`、`PvfGraveCatalog.cs`、`Cn115GraveOptions.cs`、`PvfAdventureBuilder.BuildGrave` 仅用于规则与字段参考；100cn opcode、字节和结构仍以本仓库现有实现为准。
- 专项测试 `GraveTests`：基本套件 2 例（合成 100 层目录及非法参数拒绝；进入→加载→阶段怪死亡→清层收据→结算拒绝→回城→第 2 层→第 3 层 named 怪清层→第 4 层死亡/禁复活币/进度不变→周名册 6 角色拒绝与收据篡改），`full` 套件 1 例（本机实际 PVF 的 100 层地图、20 怪列表、品质循环、禁用掉落与疲劳、完整目录准备）。实际结果见交付记录；客户端 UI 为 `NOT_OBSERVED`。

实现位于 `LocalGraveRules`、`LocalDungeonCatalog.Grave`、`LocalDungeonCatalog`、`LocalDungeon`、`LocalDungeonCombat`、`LocalDungeonSettlement`、`LocalRevival`、`LocalEntryModule` 与读取历史收据的存储适配。
