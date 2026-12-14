# agent-03 新发现功能（总账外 / 需归类）

- 任务：`task-3`；shard-05、shard-06 第一轮静态分诊。
- 发现人：`agent-03`；日期：2026-12-15。
- 边界：仅静态阅读源码与既有扫描产物，**未访问成品服/玩家库/网络，未实抓，未运行 git**；以下“可能 opcode”均来自源码路由/常量或 ref/精灵实现，未在生产服验证；生产命中均为“未观察/待验证”。
- 说明：本文件记录**总账缺少主键或归属不完整/命名误导**的功能，供集成者汇总到 `Scan/new-features-inbox.csv`；不直接改总账/inbox。shard CSV 中 `新增-待归类` 的 11 行（`blackcrow`、`playermenu`、`siroccochallenge`、`sirocoquestchain`、`avataroptionrule`、`blackcrowremodel`、`characterstat`、`epicquest`、`guidequestreward`、`partyinvite`、`specialdungeon`）**已在总账中**，属跨版本新增候选，不重复列为本节“缺失主键”。

## 0. 总账覆盖核对（文件级）

按 `devtools-x/work/build_feature_ledger.py` 的 `feature_key()` 归一化规则，对 7 套源码树逐文件与总账 781 键比对：

| 源码树 | .cs 文件数 | 归一化后不在总账的键数 |
|---|---:|---:|
| S9A1/Server/src | 693 | 0 |
| 参考源码/S9A1-上游-hongye/Server/src | 672 | 0 |
| _bteam/dof100service/Server/src | 695 | 0 |
| DNF100扫描移植包/03-源码/Server/src | 692 | 0 |
| devtools-x/ref/Server100/Server/Serve100 | 137 | 0 |
| 参考源码/精灵之诗-poemtry-of-elves/src/FreshRoot | 173 | 0 |
| 参考源码/115CN服务端源码/src | 118 | 0 |

- 结论：**不存在“文件级、总账完全未登记”的新功能**；所有代表文件都被总账归一化到某个键。
- 但自动归一化按文件名合并/截断，会把“同文件内的不同子功能”或“命名不准确的键”掩盖；下面列出本轮发现的需要人工处理项。

## 1. 总账缺失主键 / 归属不完整（建议新增或拆分）

| # | 建议功能键 | 来源/依据 | 代表文件/类 | 可能 opcode | 生产验证 | 建议归并/处理 | 备注 |
|---|---|---|---|---|---|---|---|
| 1 | `changeability`（装备变更能力） | 精灵实现装备变更/改造能力：`changeability.etc [change epic]` 权重表、随机/属性/最大值变更、`change_ability` 持久化、变更能力转移；**现仅落在 `blackcrowremodel` 行（Other），键名与“黑鸦副本”混淆，且与 S9A1 `remodel`（升级改造，`upgrade_remodel.etc`）不是同一功能** | `参考源码/精灵之诗-poemtry-of-elves/src/FreshRoot/CharStore.BlackCrowRemodel.cs`（`HandleRandomChangeAbilityAsync`/op1854、`SetChangeAbility`/op1855、`RollBlackCrowOptionId`） | C2S 1/**1854** `RANDOM_CHANGE_ABILITY`（11 字节：`U8 list(0/3)+U16 slot+U32 itemId+I32 mode`）；1/**1855** `SET_CHANGE_ABILITY`（6 字节：`U16 slot+U32 itemId`）；S2C 1/1854、1/1855；`opcode-scan` 1854/1855 未抓成功 | 未观察（S9A1 无对应；精灵源码存在） | 新增 `changeability` 键（或把 `blackcrowremodel` 改名为 `changeability` 并保留旧键别名）；`blackcrow`（黑鸦副本）另行保留 | `blackcrowremodel` 已列 shard-06 `新增-待归类`；合并 `blackcrow`/`blackcrowrun` 时**不要**把本项并入黑鸦副本。S9A1 无 1854/1855 路由，需确认成品服是否支持。 |
| 2 | `gmpet`（GM 宠物/生物列表注入与校验） | ref `GmFeaturePackets` 除 GM 邮箱外，还构造/校验原生宠物（creature）列表：`Pets`/`EquippedPet`/`Creatures`/`ValidateCreatures`，持久化 `GMPets`/`GMPetState`（`GMMails` 为邮件）；**总账只有 `gmfeature`（Packet）与 `gmmail*`/`gmoperator`，无独立 GM 宠物键**；S9A1 有 GM 邮件（`LocalGmMail`/`LocalGmMailOutbox`）但未见 GM 宠物/生物注入 | `devtools-x/ref/Server100/Server/Serve100/Network/Builders/GmFeaturePackets.cs:15-19,71,87`；`GameHandler.Mailbox.cs`/`GameHandler.Admin.cs` 调用方 | 非新增客户端 opcode；随 GM 邮箱/生物包（ref 由 `GameHandler` 在 0/97、0/99 等邮箱/告警路径及 GM 注入后投影）；`Creatures` 构造生物列表响应 | 未观察（S9A1 无对应；生产运行时命中 `gmfeature` 未观察） | 新增 `gmpet` 子键；或在 `gmfeature` 下拆分“GM 邮箱/背包注入”与“GM 宠物/生物注入”，`gmfeature` 邮件部分归并 `gmmailoutbox` | 若成品服 GM 仅发邮件、不支持直接注入宠物，则可在合并 `gmfeature`→`gmmailoutbox` 时仅保留差异说明，不必新增键。 |
| 3 | `characterclone`（GM 角色克隆） | ref 本地 GM 管理端点 `/local/gm/clone`（`GameHandler.Admin.cs:101` 调用 `CloneGM`，`:203-219` 克隆角色并清理 `GMMails`/`GMPetClearTokens` 等扩展数据，配合 `CharacterService.ClonePetIdentity` 重建宠物 `CreatureKey`）；**与 agent-04 的发现重叠，本次独立静态复核确认**；总账无 clone 主键（仅 `avatarclone`/`clonepetidentity`），S9A1 未检索到 `CloneGM`/`/local/gm/clone`/`CloneCharacter`/`RekeyClone` | `devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.Admin.cs:101,203-219`；`Game/Characters/CharacterService.ClonePetIdentity.cs` | 非游戏 opcode：本地 HTTP 管理端 `/local/gm/clone`（需 `runtime/gm-admin.json` token） | 未观察（静态） | 新增 `characterclone`（Handler/Service）；或作为 `admin`/`gmoperator` 的正式子功能登记（与 `clonepetidentity` 一致归到 `admin`/GM 管理族） | 本项由 agent-04 先报；本报告仅补充确认（不重复要求入 inbox，由集成者合并）。克隆会重写宠物背包/装备/状态，属破坏性 GM 操作，需备份。 |

## 2. 总账已有键但建议补充/拆分/修正（不新增主键）

| 现有键 | 建议 | 依据 |
|---|---|---|
| `blackcrowremodel` | 名称与内容不符：实际为装备变更能力（op1854/1855，`changeability.etc`），不是黑鸦副本，也不是 S9A1 `remodel`（升级改造）；建议改名/拆分出 `changeability`（见 §1） | 精灵 `CharStore.BlackCrowRemodel.cs:121,213`；S9A1 `LocalEquipmentCraftCatalog.Remodel.cs` 为 `upgrade_remodel.etc` |
| `gmfeature` | 拆分为“GM 邮箱/物品包（→ `gmmailoutbox`/`gmmail`）”与“GM 宠物/生物注入（→ `gmpet`）”；合并时保留宠物差异 | ref `GmFeaturePackets.cs:15-19,71,87`；S9A1 `LocalGmMail.cs`/`LocalGmMailOutbox.cs` 仅邮件 |
| `admin` / `gmadmin` | `admin`（ref `GameHandler.Admin.cs`）与 `gmadmin`（ref `LocalGmAdmin.cs` 本地 HTTP 管理桥，生产运行时命中）建议与 S9A1 `gmoperator` 统一归并；同时补充子路由清单：`/local/gm/state`、`/replace`、`/settings`、`/clone`、`/local/events`、`/local/companion`、`/local/quest-resync`、`/local/fatigue-refresh` 及疲劳/BOSS 控制 | `GameHandler.Admin.cs:20-121,203-260`；`LocalGmAdmin.cs:20-20`（127.0.0.1:18081、`runtime/gm-admin.json`）；`server-module-names-clean-20261215.txt` 含 `LocalGmAdmin.cs`、`LocalGmOperatorService.cs` |
| `equipmentrepair` / `automaticrepair` / `commerce` | opcode **23** 共用：S9A1 `LocalCommerceModule` 用 `LocalEquipmentRepairPackets.Read`（8 字节单修/全修，`LocalCommerceModule.cs:73,90`），`LocalAutomaticRepairModule` 拦截 7 字节自动修理（`LocalAutomaticRepairModule.cs:10-18`）；成功样本 23 请求 8 字节 `00FFFFFFFF000000`（evidence `prod-scan2-repair2`），而 `successful-protocols`/`build_feature_ledger.py` 把 23 归 `commerce`+`automaticrepair`。建议集成者确认 23 样本归属（手动全修 vs 自动修理），并在 `equipmentrepair` 行备注；本报告未把 `equipmentrepair` 标成已有成功样本 | `LocalCommerceModule.cs:73,90,142`；`LocalAutomaticRepairModule.cs:10-18`；`devtools-x/work/opcode-scan-progress-20261215.csv`（23=成功样本/装备修理）；`build_feature_ledger.py` `feature_ops` |
| `equipmentrepair` / `commerce` | opcode **217** 跨版本语义冲突：S9A1 217=全修（`LocalCommerceModule.cs:73,101` → `LocalEquipmentRepairPackets.ReadAll`，body 3 或 8 字节），refServer100 把 217 列为后台上报/无业务响应（`GameHandler.cs:779-783`）。建议在 `equipmentrepair`/`commerce` 备注跨版本差异 | `LocalCommerceModule.cs:73,101`；ref `GameHandler.cs:779-783`；agent-04 报告亦已记录 |
| `itemuse` | ref `ItemUseService.ConsumeRecovery` 对应 S9A1 `potion`（1/44）、`hpmp`（1/897）、`experienceitem`（1/44/30）；`LocalItemUsePackets` 仅槽位校验辅助（被 `LocalLotteryPackets` 复用）。`SwapSkillSlots` 仅见 ref 测试链 `ChainFlows.cs:61-66` 引用，未见任何路由/Hander 调用，**不建议单列 `skillswap`** | ref `ItemUseService.cs`；S9A1 `LocalItemUsePackets.cs`、`LocalPotionModule.cs`、`LocalHpMpModule.cs`、`LocalExperienceItemModule.cs`；`ref/.../ChainFlows.cs:61-66` |
| `guidequestreward` | 精灵对任务 6404 补发 `490014161 x2`（`quest_reward_receipts` 防重）；S9A1 源码/数据未检索到 `6404`/`490014161` 特殊处理。建议确认成品服任务 6404 是否正常发放；若 S9A1 确实漏发，属“缺失奖励修复”而非纯别名 | 精灵 `GuideQuestRewards.cs:4-13`；S9A1 全源码检索 6404/490014161 无命中 |
| `avataroptionrule` | 精灵用 `avatar-option-rules.json` 校验时装穿戴职业/选项；S9A1 未检索到对应 `AvatarOption`/`CanWear` 规则。建议确认 S9A1 是否缺失穿戴校验；若需要，归入 `avatar` 族 | 精灵 `AvatarOptionRules.cs`；S9A1 无同名/规则资源 |
| `partyinvite` | 精灵实现 1/11 接受邀请、1/12 创建、1/13 离队、0/9 队伍信息；S9A1 有组队创建（1/12）/离开（1/13，`LocalEntryModule.cs:173,203`）但未见邀请/接受 1/11。建议确认成品服是否支持邀请；若支持则单列或并入 `party` 族 | 精灵 `GameServer.PartyInvites.cs:54,72-88`；S9A1 `LocalEntryModule.cs:173,203`、`LocalOrdinaryParty.cs` |
| `playermenu` | 精灵 `PlayerMenu`（S2C 0/7）还承载 kind 0 组队邀请、kind 10 团队邀请（`HandlePartyInviteAsync`/`HandleRaidInviteAsync`）；与 `partyinvite`/`raidinvite` 有交集，归并时注意拆分 | 精灵 `GameServer.PlayerMenu.cs:25-44` |
| `blackcrow` / `blackcrowrun` | 精灵 `GameServer.BlackCrow.cs` 的 1/1851、1852、1853、1856、1857 与 S9A1 战令 S2C 1851/1852 冲突；`BlackCrowRun` 为 run 状态。建议 `blackcrow` 与 `blackcrowrun`（shard-07）合并并注明 opcode 冲突；`blackcrowremodel` 不并入 | 精灵 `GameServer.BlackCrow.cs:9-16,38-100`；S9A1 `LocalBattlePassModule.cs:69,82,185`；`BattlePassMissionProtocolTests.cs:103,130` |
| `siroccochallenge` / `siroccochallengecount` / `sirocoquestchain` / `sirocostory` | 四键同属精灵 Sirocco（希洛克）族：challenge=1/16 入场、1/46 结算、0/589/537；counts=每日/周入场计数（100000531）；questchain=1/33/34/45/0/561/29（任务 12301 等）；story=12301 `story_map_ready`/完成。建议 counts→`siroccochallenge`、story→`sirocoquestchain`（均在本次两 shard 内） | 精灵 `GameServer.SiroccoChallenge.cs`、`CharStore.SiroccoChallengeCounts.cs`、`GameServer.SirocoQuestChain.cs`、`CharStore.SirocoStory.cs` |
| `relay` / `partyudp` | 同属精灵组队点对点中继：`PartyUdp` 负责 op11/26 端点交换与 UDP 上报；`Relay` 负责 TCP 20181 中继（13 字节帧，按队伍/副本转发）。建议 `relay` 并入 `partyudp`，并在备注保留“独立 relay 端口”事实 | 精灵 `GameServer.Relay.cs:1-70`、`PartyUdp.cs`、`GameServer.cs:235-268,1955-1963` |
| `exile` / `exilerun` | 精灵 `GameServer.Exile.cs`（1/1816 START_MT_RANGE_OF_EXILE、0/1947 次数、0/1948 进度、疲劳/次数扣减）与 `ExileRun.cs` 同属流放者山脉；建议 `exile` 并入 `exilerun` | 精灵 `GameServer.Exile.cs:9-35,53-126` |
| `anton` / `antonraid` / `antoncontract` / `antonentry` | 同属安东团本：Handler（650–662 及复用的副本流程）+ Service（`AntonRaidService`/`AntonRaid`）+ `AntonContract` 命令判定 + `AntonEntry` 次数；建议统一归并到 `antonraid`（或由集成者定唯一主键） | ref `GameHandler.Anton.cs:97-204`、`AntonRaid.cs`；精灵 `GameServer.Anton.cs:152-295`、`AntonPackets.cs` |

## 3. 与并行小组发现的关系

- `characterclone`：agent-04 已在 `agent-04-new-features.md` 报告（ref `/local/gm/clone`）；本轮独立复核确认（`GameHandler.Admin.cs:101,203-219`、S9A1 无 clone 端点），不另立冲突结论。
- `clientbackgroundreport`（1270/1928/1930 后台无回包上报族）：由 agent-04 报告；本轮 shard-05/06 未包含该组键，未复核。
- 其余 `新增-待归类` 行（`blackcrow`、`playermenu`、`siroccochallenge`、`sirocoquestchain`、`avataroptionrule`、`characterstat`、`epicquest`、`guidequestreward`、`partyinvite`、`specialdungeon`）键已在总账；建议集成者按 §2 合并关系处理，无需重复插入 inbox。

## 4. 结论

- **严格总账外主键：无**（7 套源码树文件级归一化后 0 缺失）。
- **建议新增/拆分候选 3 项**：`changeability`（装备变更能力，op1854/1855）、`gmpet`（GM 宠物/生物注入）、`characterclone`（GM 角色克隆，与 agent-04 重叠）。
- 其余为现有键的归并、改名或补充说明（见 §2）；其中 `blackcrowremodel` 命名误导、`gmfeature` 含 GM 宠物差异、opcode 23/217/1851/1852 冲突最需集成者注意。
