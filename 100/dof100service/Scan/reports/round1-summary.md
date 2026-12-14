# 第一轮静态分诊汇总（2026-12-15）

协调分支：`scan/coordination-2026-12-15`；总账：`feature-ledger-2026-12-15.csv`（781 键）。  
本轮：4 个本地智能体（agent-01~04）并行处理 8 个 shard，共 776 个 `待抓` 功能；纯静态，未操作游戏/服务端/GM/数据库/抓包。

## 1. 覆盖结果

- 8 个 shard × 97 行，全部完成分诊；owner/领取状态已回填。
- 检查结果：
  - `静态核对`：382
  - `不适用`（测试/基础设施等）：197
  - `别名-待合并`：158
  - `新增-待归类`：39
  - 原有成功/已验证：5（commerce、asset、quest、automaticrepair、entry）
- 当前总账状态：`已有成功样本` 4、`已验证-无成功样本` 1、`不适用` 197、`待抓` 579。
- 文件级核对：7 套源码树按 `feature_key()` 归一化后，未发现总账完全缺失的文件级主键；新增主要是“同文件内子功能/命名差异/跨版本架构差异”。

## 2. 需要集成者处理的别名合并（建议，尚未改总账键）

以下为多名 agent 交集最高的建议，完整逐条目标见各 shard CSV `备注` 与 `agent-0X.md`：

- 邮件：`mailbox`/`systemmail` → `mail`；`outbox` → `gmmailoutbox`
- 任务：`dialogue`/`npcquest`/`questprotocolcn115`/`pvfquest`/`questhunt` → `quest`；`skilltraining`/`skillreset` → `skill`；`questitemreward` → `questrewarditem`
- 商店/装备：`shop`/`sale`/`cashpurchase`/`commercerequest` → `commerce`；`repair` → `equipmentrepair`；`seal`/`skillseal` → `magicseal`；`craft` → `equipmentcraft`；`disassemblyrecipe` → `avatardisassembly`
- 集群/副本：`antoncontract`/`antonentry` → `antonraid`（或统一主键）；`ozmaentry`/`ozmarun` → `ozmaraid`；`preyrun` → `preyraid`；`siroccoraidentry`/`siroccorun`/`siroccodungeon` → `siroccoraid`；`bladesongdungeon`/`bladesongrestriction`/`bladesongshop` → `bladesong`；`evildombossdrop`/`evildomrun` → `evildomtransition`；`settlement` → `dungeonsettlement`
- 入口/通道/角色：`channelconnection`/`channeltable`/`channelhandoff` → `channel`；`gameconnection`/`game` → `routing`（需再确认）；`mailbox`、`clonepetidentity` → `admin`/`gmoperator`（见冲突项）；`rosterbuilder` → `characterrostercn115`；`rostercontract` → `characterrosterorder`；`characterservice` → `character`（但需先拆 `character` 误并问题）
- 其它：`playerrevival` → `revival`；`playerdeath` → `death`；`petinventory` → `petbag`；`companioncontrol` → `companion`；`book` → `itemamplification`；`relay` → `partyudp`；`exile` → `exilerun`

## 3. 新功能候选与 inbox

`new-features-inbox.csv` 已登记 6 条，均由 agent 报告汇总，生产验证均为未验证（静态）：

| 功能键 | 来源 | 可能 opcode/入口 | 处理建议 |
|---|---|---|---|
| `attendance` | ref OnlineEvent 2347 | 108/1198；97/99 | 拆独立键或作为 onlineevent 子功能 |
| `joust` | ref OnlineEvent 2365 | 1232-1235/1285-1287/108 | 拆独立键或作为 onlineevent 子功能 |
| `changeability` | 精灵 equipment changeability | 1854/1855 | 从 `blackcrowremodel` 拆出/改名（旧键保别名） |
| `gmpet` | ref GmFeaturePackets | GM 宠物/生物注入，非客户端 opcode | 新子键或 `gmfeature` 拆分 |
| `characterclone` | refServer100 /local/gm/clone | 本地 HTTP 管理端 | 新增主键或归 `admin`/`gmoperator` |
| `clientbackgroundreport` | ref/S9A1 心跳族 | 1270/1928/1930；217 冲突 | 新增 `heartbeat` 类键；217 单独确认 |

此外，跨版本候选中有 39 行标为 `新增-待归类`（如 `onlineevent`、`companion`、`ozmaraid`、`siroccoraid`、`preyraid`、`cosmofiendwarrun`、`blackcrow`、`auctionhouse`、`bladesong`、`level100gear`、`petbead`、`talismanboxe`、`partyinvite`、`specialdungeon` 等），已在总账中，不需要重复插 inbox，但仍需成品服实抓确认。

## 4. 必须注意的冲突/口径问题

1. **opcode 23**：`equipmentrepair` 与 `automaticrepair` 共用；现有成功样本请求 `00FFFFFFFF000000`（8 字节，`prod-scan2-repair2`）更接近手动全修/装备修理，当前总账同时把 23 归到 `commerce` 与 `automaticrepair`，需确定唯一归属。
2. **opcode 217**：S9A1=全修（`ReadAll`），refServer100=后台无回包上报，跨版本语义冲突；需实抓确认。
3. **opcode 507**：多动作共用路由（communicator/avatarconversion/level100capsule/fatigueitem/auraskin/questticket），不能当单一功能；按 Action 区分。
4. **`character` 键误并**：ref `CharacterService`（角色管理/克隆）与 S9A1 `LocalCharacterServices`（自动修理/HPMP/七倍 buff 等服务权益）不同，建议拆分/改名。
5. **`blackcrowremodel` 命名误导**：实际是精灵装备变更能力（1854/1855），不是黑鸦副本；与 `blackcrow`/`blackcrowrun` 分开。
6. **`gmpet`/`gmfeature`**：ref 的 GM 包同时包含 GM 邮件和 GM 宠物/生物注入，S9A1 只有 GM 邮件；合并 `gmfeature→gmmailoutbox` 时保留差异。
7. **Anton 线索**：成品服运行时内存命中 `AntonRaid`，S9A1 无 Anton 模块；ref/精灵有 Anton 族，仍需实抓/入口确认。
8. **opcode 23/33/44/897/29 等**存在共享/上下文差异；后续抓包必须记录前置状态和请求体。

## 5. 下一轮建议

1. 人工归并 158 个 `别名-待合并`，先形成 `alias-map`（不直接删键；保留旧键别名）。
2. 处理 39 个 `新增-待归类` 与 6 条 inbox，决定拆键/归并/保留；更新总账后重新分片。
3. 现场抓包优先级：Anton/Auction/BlackCrow 等新增候选 → 现有 S9A1 Module 无成功样本项 → 共享 opcode 复核。
4. 第二轮分片前先确认 197 个 `不适用` 是否保留总账；如保留，从抓包任务排除，只保留“待抓”重分。
5. 现场抓包由 lead 统一协调生产服/relay/GM；外部小组使用自己的游戏/服务端环境，避免争用同一账号和端口。
