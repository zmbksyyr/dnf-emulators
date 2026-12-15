# agent-01 新发现功能（总账外 / 需归类）

- 任务：`task-1`，shard-01、shard-02 第一轮静态分诊
- 发现人：`agent-01`；日期：2026-12-15
- 边界：仅静态阅读源码，未访问成品服/玩家库/网络；以下“可能 opcode”均来自 ref 源码（x64 档案注释）或源码路由，未实抓；**生产验证均为“未观察/待验证”**。

## 0. 总账覆盖核对结论

用 `devtools-x/work/build_feature_ledger.py` 的 `feature_key()` 归一化规则，对 4 套源码树逐文件与总账 781 键比对：

| 源码树 | 文件归一化后不在总账的键数 |
|---|---:|
| S9A1/Server/src | 0 |
| devtools-x/ref/Server100/Server/Serve100 | 0 |
| 参考源码/115CN服务端源码/src | 0 |
| 参考源码/精灵之诗-poemtry-of-elves/src/FreshRoot | 0 |

- 因此**没有“文件级、总账完全未登记”的新功能**；所有源码文件都已被总账的某个键覆盖。
- 但存在**被现有键覆盖、却拥有独立客户端协议/玩法的子功能**（总账无独立键），下面列出本轮确认的 2 项。
- 另有若干 `跨版本新增候选=是` 的行，经静态核对确认**不是别名、S9A1 无实现**，属于真实新增候选（但总账已有候选键，故未作为“总账外”重复登记，见 §2 供集成者参考）。

## 1. 总账无独立键的新功能（建议进 new-features-inbox）

| 发现人 | 日期 | 功能键（建议） | 来源/依据 | 代表文件/类 | 可能 opcode | 生产验证 | 建议归并到 | 备注 |
|---|---|---|---|---|---|---|---|---|
| agent-01 | 2026-12-15 | `attendance`（在线时长奖励） | ref 在线事件 2347：按在线秒数累计 4 阶段奖励，06:00 日切；PVF `event/chn_event/chn_attendanceevent.evt`（process time / reward item）；事件由 `OnlineEventService.AttendanceKind=10013` 配置，GM 开关 | ref `Game/Events/OnlineEventService.cs`、`Network/Handlers/GameHandler.Events.cs`、`Network/Builders/OnlineEventPackets.cs`（`Catalog`/`Attendance`） | 目录/进度 S2C：**108**（活动目录，压缩）、**1198**（进度）；奖励入邮件走 **97/99**；日志 `EVENT_OBSERVE` | 未观察（S9A1 无实现；仅 ref 源码） | `onlineevent`（或拆独立 `attendance`） | 总账只有 `onlineevent` 服务键与 `event`/`clientevent` 处理器键，无“在线时长奖励”独立键；该玩法与骑士赛共享 108 目录/97/99 邮件告警，但进度包 1198 独立。ref x64 编号，成品服需实抓确认。 |
| agent-01 | 2026-12-15 | `joust`（骑士大赛/赛事） | ref 在线事件 2365：8 骑手、7 场对阵、投注/结算，PVF `event/chn_event/chn_joust.evt`（min level/max betting/reward/material/knight）；事件由 `OnlineEventService.JoustHistoryKind=10015` 配置，GM 开关；结算奖励入邮件 | ref `Game/Events/OnlineEventService.cs`、`GameServer.Events.cs` 的 `DispatchEvent`、`OnlineEventPackets.cs`（`JoustState`/`Roster`/`Pool`/`Matches`/`History`） | S2C：**1232** 状态、**1233** 名册、**1234** 奖池/个人投注、**1235** 对阵、**108** 目录；C2S：**1285**、**1286**（投注 22B）、**1287**（历史）；ACK `[01]+U32 result`（0 成功/4 失败）；**97/99** 邮件告警 | 未观察（S9A1 无实现；仅 ref 源码） | `onlineevent`（或拆独立 `joust`） | 总账无“骑士赛/赛事”独立键；`onlineevent` 行即 `OnlineEventService` 服务键，实际包含在线时长 + 骑士赛两套独立协议。S9A1 全文无 `chn_joust`/`Joust` 引用。ref x64 编号，成品服需实抓确认。 |

> 备注：若集成者希望保持总账粒度与 `onlineevent` 一致（一个服务键覆盖其服务内玩法），则上述两项可仅作为 `onlineevent` 行的子功能记录，不新增键；若按客户端 opcode/玩法拆分，则建议拆 `attendance`、`joust` 两个键。本报告仅提出候选，不直接改总账/inbox。

## 2. 总账已有候选键、本次确认的真实新增候选（非别名；供集成参考，不计“总账外”）

这些行已在总账中（`跨版本新增候选=是`），CSV 标 `新增-待归类`、`当前状态=待抓`，此处只做归纳，无需重复插入 inbox：

| 功能键 | shard | 来源 | 代表文件 | 可能 opcode / 入口 | S9A1 现状 |
|---|---|---|---|---|---|
| `onlineevent` | 01 | ref | OnlineEventService.cs / GameHandler.Events.cs | 108/1198/1232-1235/1285-1287；97/99 | 无实现（子功能 attendance/joust，见 §1） |
| `cosmofiendwarrun` | 01 | 精灵之诗 | CosmoFiendWarRun.cs | 精灵团本协议（op667 等；kind12） | 无对应团本 |
| `preyraid` | 01 | 精灵之诗 | GameServer.PreyRaid.cs | 团本共用 op667/668/669/670/662/663 等（kind9） | 无对应团本 |
| `petbead` | 01 | 精灵之诗 | PetBeads.cs | 无独立 opcode 确认 | 无（S9A1 仅装备附魔珠） |
| `companion` | 02 | ref | GameHandler.Companion.cs / CompanionPackets.cs | 私有投影 op **0x7F41**（PRJ1 信封，配 x64 helper）；GM 配置无客户端 opcode | 无支援佣兵 |
| `level100gear` | 02 | 精灵之诗 | CharStore.Level100Gear.cs | 无独立 opcode 确认 | 无（与 `level100capsule` 升级胶囊不同） |
| `ozmaraid` | 02 | 精灵之诗 | GameServer.OzmaRaid.cs | 团本共用 op667 等（kind8） | 无对应团本 |
| `siroccoraid` | 02 | 精灵之诗 | GameServer.SiroccoRaid.cs | 团本共用 op667 等（kind10） | 无对应团本 |
| `talismanboxe` | 02 | 精灵之诗 | CharStore.TalismanBoxes.cs | 无独立 opcode 确认 | 无 |

## 3. 与新增项相关的别名/子文件归并建议（已在 shard CSV 标注）

- `ozmaentry` → `ozmaraid`；`preyrun` → `preyraid`；`siroccodungeon` → `siroccoraid`：精灵团本的状态/数据/入场消耗子文件，与对应团本主键同功能。
- `companioncontrol` → `companion`：支援佣兵配置/冻结快照，属 companion 子部件；`nativecompanionevidence`（shard-01）为 companion 原生证据基础设施，标 `不适用`。
- `bladesongdungeon`、`bladesongrestriction` → `bladesong`：精灵刀影之歌活动的专属地下城数据与角色限制/任务目录，属同一活动功能。
- `seal`、`skillseal` → `magicseal`：精灵装备解封/封印记录；`skillseal` 内 `AvailableTp` 部分归 `skill`。
- `playerrevival` → `revival`；`settlement` → `dungeonsettlement`；`skilltraining` → `skill`；`mailbox`/`systemmail` → `mail`；`channelconnection`/`channeltable`/`channelhandoff` → `channel`；`npcshop` → `npcpurchase`；`cashpurchase` → `commerce`；`craft` → `equipmentcraft`；`book` → `itemamplification`；`outbox` → `gmmailoutbox`；`rosterbuilder` → `characterrostercn115`；`rostercontract` → `characterrosterorder`；`petinventory` → `petbag`；`questhunt` → `quest`；`skillreset` → `skill`；`disassemblyrecipe` → `avatardisassembly`；`commercerequest` → `commerce`。

## 4. 未确认为新增的跨版本候选（静态核对，候选归并待确认）

以下也在总账候选键中，但更可能是既有功能的跨版本协议形态/数据（非独立新玩法），本轮未标 `新增-待归类`：

- `experiencestatecn115`（115CN NOTI37 经验/等级 96B 包）→ 候选归 `progression`/`experience`。
- `townslayerstatscn115`（115CN S2C 2 进城 mode1 角色状态包）→ 候选归 `entry`/`actorprojection`。
- `creatureworldcn115`（115CN 进城实体尾部宠物外观块）→ 候选归 `entry`/`actorprojection` 或 `pet`。
- `activitycontrol`（精灵活动开关配置，含 2347/2365 等）→ 候选归 `onlineevent`/`event`，但为 GM 配置、无客户端 opcode。
- `awakeningprofile`、`auratravel`、`awakeningretiredskill`、`extendedroom`、`equipmenteligibility`、`questexperiencetable` → 候选归各自域（skill/awakening、teleport、dungeon/quest、装备/任务），需成品服确认是否为新功能。

以上如需进一步判定，需成品服运行时/抓包证据，本轮静态分诊无法定论。
