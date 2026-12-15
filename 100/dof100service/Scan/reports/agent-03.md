# agent-03 静态分诊报告（shard-05 / shard-06）

- 任务：`task-3`（静态分诊 shard-05、shard-06）
- 负责人：`agent-03`
- 日期：2026-12-15
- 工作区：`E:\BaiduNetdiskDownload\客户端\DNF100A\源码`
- 协调仓库：`_bteam/dof100service`（分支 `scan/coordination-2026-12-15`）
- 范围与约束：本轮只做静态分诊；**未启动/操作游戏、成品服、GM、数据库，未做网络抓包，未运行任何 git 命令**。只写了 `Scan/shards/shard-05.csv`、`shard-06.csv`、本报告与 `agent-03-new-features.md`；未改总账、assignments、README、其他 shard。
- 参考输入：`Scan/README.md`、`Scan/tasks/shard-05.md`、`shard-06.md`、`Scan/feature-ledger-2026-12-15.csv`、`devtools-x/work/successful-protocols-20261215.json`、`devtools-x/work/opcode-scan-progress-20261215.csv`、`devtools-x/work/server-module-names-clean-20261215.txt`。
- 源码范围：`S9A1/Server/src`、`参考源码/S9A1-上游-hongye/Server/src`、`_bteam/dof100service/Server/src`、`DNF100扫描移植包/03-源码/Server/src`、`devtools-x/ref/Server100/Server/Serve100`（refServer100）、`参考源码/精灵之诗-poemtry-of-elves/src/FreshRoot`、`参考源码/115CN服务端源码/src`。

## 1. 结论统计

| shard | 行数 | 静态核对 | 不适用 | 别名-待合并 | 新增-待归类 | 当前状态 |
|---|---:|---:|---:|---:|---:|---|
| shard-05 | 97 | 51 | 23 | 19 | 4 | 待抓 74，不适用 23 |
| shard-06 | 97 | 51 | 23 | 16 | 7 | 待抓 74，不适用 23 |

- 两个 shard 全部 194 行：`owner=agent-03`、`领取状态=已完成`、`检查结果` 与 `备注` 均已填写；`当前状态` 仅对明确 `不适用` 的 46 行改为 `不适用`，其余 148 行保持 `待抓`。
- **没有实际抓包**：未写 `通过`/`部分通过`/`缺-待补`，未填 `已抓成功opcode`/`证据`，未把任何行标成 `已有成功样本`。
- `新增-待归类` 口径说明：与并行小组（agent-01/04 等）保持一致，用于**相对 S9A1 功能集确属新增、S9A1 无对应实现且无可归并主键的跨版本候选行**；这些键本身已存在于总账（多数 `跨版本新增候选=是`）。真正总账缺失主键/子项的候选另见 `agent-03-new-features.md`。
- 现有成功样本（`successful-protocols-20261215.json`）：opcode `18,19,22,23,26,31,32,34,95`。与本轮直接相关的只有：`22`（NPC 出售，映射 `commerce`/`sale` 别名）、`19`（背包/装备移动，映射 `asset`/`containermove`/`itemmovecn115` 别名）、`23`（装备修理，`equipmentrepair` 与 `automaticrepair` 共用 opcode）、`95`（邮件领取，`mailboxpresentation` 行相关）。top 10 与 Module/Handler/Service 行本身均无独立成功样本。
- 统计口径：`Module`/`Handler`/`Service` 行共 11（shard-05）+ 11（shard-06）；另 shard-06 有 Store 行 `sqlitestate`（按不适用处理）。top 10 与全部 Module/Handler/Service 行在 §2/§3 逐项列出。

## 2. 深查项：shard-05（top 10 + Module/Handler/Service）

> 每项给出：功能键、来源/代表文件、源码请求/opcode（注明依据位置）、建议前置状态、建议抓包方式、是否已有成功样本、风险/阻塞。opcode 均取自 S9A1 路由注册（`Serve100.Host/*Module.cs` 中 `TransportKind.Game` 的 `Opcode:` / `Local*Packets` 常量），不凭猜；未确认处注明。`opcode-scan` 指 `devtools-x/work/opcode-scan-progress-20261215.csv`。

### 2.1 `auraskin`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalAuraSkinModule.cs`、`Serve100.Protocol/LocalAuraSkinPackets.cs`、`Serve100.Game/LocalAuraSkin.cs`、`Serve100.Infrastructure/Resources/LocalAuraSkinCatalog.cs`；上游/_bteam/移植包同源。
- 请求/opcode：C2S class1 **857**（`LocalAuraSkinModule.cs:10` 注册；`LocalAuraSkinPackets.cs` 常量为 857），4 字节 `[Source U16][Target U16]`；`Source` 限 3–8/65–344 或 `FFFF`（无票券哨兵），`Target` 限 11/33。宠物皮肤另走 **1/507** Action=230（`PetUseRoutes`）。S2C：成功 1/857 `[01][target U16]`＋0/2 角色投影＋0/13 背包＋特殊资产投影；失败 1/857 `[00][U16][target U16]`。
- 建议前置状态：角色在城镇/可写场景；背包持有可解锁的时装皮肤源物品/票券（Type 11）或宠物皮肤票券（Type 33）；GM 发放对应源物品并备份存档。
- 建议抓包方式：**UI 被动抓包**优先（时装/宠物皮肤界面点击解锁）；也可 relay 构造 1/857（4 字节，先置备源物品），宠物皮肤用 1/507 Action230。
- 已有成功样本：无（`opcode-scan` 857 未抓成功；507 未抓成功）。
- 风险/阻塞：857 请求只有 4 字节、源码注释明确 `FFFF` 是“无票券”业务拒绝而非畸形包；依赖源物品状态；507 与 questticket/fatigueitem/level100capsule 共用，需按 Action 区分。

### 2.2 `characterrename`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalCharacterRenameModule.cs`、`Serve100.Protocol/LocalCharacterRenamePackets.cs`、`Serve100.Game/LocalCharacterRename.cs`、`SqliteStateStore.CharacterRename.cs`。
- 请求/opcode：C2S class1 **135**（改名）与 **501**（激活改名资格），`LocalCharacterRenameModule.cs:10,13`。135 body：`U8 index`、`U32 长度+旧名(≤30)`、`U32 长度+新名(≤12)`、`U8 reason(1/2)`；501 body：`U16 sourceSlot`。S2C：成功 `[01]`；失败 `[00][U16 error]`（501 用 19，135 用 2，重名 20）。
- 建议前置状态：城镇内；背包有改名券 `2660698` 或点券购买 `2682290`（商品 100902）；当前无待处理改名、未在 90 天冷却内；新名符合 `LocalEntryRules.ValidName` 且 GB18030 ≤12 字节；建议 GM 发券并备份改名状态。
- 建议抓包方式：**UI 被动抓包**（使用改名券/改名界面）为主；relay 可构造 1/501（2 字节槽位）与 1/135（按格式拼名）。
- 已有成功样本：无（`opcode-scan` 135/501 未抓成功）。
- 风险/阻塞：90 天冷却/180 天保留期（`LocalCharacterRenameRules.CooldownSeconds/ReservationSeconds`）与改名券消耗，测试会改角色名，必须备份/可回滚；名字编码为 GB18030（54936）；135 请求含变长字符串，长度必须按真实样本核验。

### 2.3 `dungeonspecialreward`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalDungeonSpecialRewardsModule.cs`、`Serve100.Game/LocalDungeonSpecialRewards.cs`、`Serve100.Protocol/LocalDungeonSpecialRewardPackets.cs`；相关 `LocalDungeonSettlementModule.cs`、`LocalOculusModule.cs`。
- 请求/opcode：**无独立 C2S opcode**。模块包装既有路由 1/4、15、16、37、42、71、72、120、143（`LocalDungeonSpecialRewardsModule.cs:13-14`），在副本进入/结算/回城等状态变化后投影；S2C 0/**1734**（剩余次数行）、0/**12**（剩余次数提示，`LocalDungeonSpecialRewardPackets.CountNotification/MessageNotification`）；另向 Oculus 投 0/1769。支持副本：根特 `100000002`、无底坑道 `100000176`、记忆之地 `100000177`、苦痛地下室 `100000178`、黑暗神殿 `100000179-181`、`100000007` 等。
- 建议前置状态：角色已接/可进入对应特殊副本，持有当日奖励次数；GM 可先清零/设置副本次数；完成一次通关或翻牌（触发 71/72）以观察 1734/12 投影与次数扣减。
- 建议抓包方式：**被动抓包**（真实客户端进入上述副本→通关→翻牌/结算）；relay 只能构造既有 15/16/71 等请求，且需副本状态与次数前置。
- 已有成功样本：无（`opcode-scan` 1734 未抓成功；15/16/71/72 未抓成功）。
- 风险/阻塞：奖励按日/周限额，涉及存档次数与奖励；无独立请求 opcode，成功判定应看 1734/12 行内容与次数变化，不能只看既有请求回包；Oculus 部分与 `oculu` 交叉。

### 2.4 `fateexchange`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalFateExchangeModule.cs`、`Serve100.Protocol/LocalFateExchangePackets.cs`、`Serve100.Game/LocalFateExchange*.cs`、`LocalFateExchangeCatalog.cs`。
- 请求/opcode：C2S class1 **707**（`LocalFateExchangeModule.cs:10`），查询活动/NPC 购买次数；body 支持 4 字节（原生 `U32 Npc`）或 8 字节（参考兼容形状）；S2C 1/707 成功为分组计数（`NpcCounts707`，`U8=1`+四组 `I32 count`+每项 `I32 product/I32 purchased`），失败为 `Failure707()`。
- 建议前置状态：已选角；账号/角色存在活动购买次数（或 GM 设置对应活动计数）；无需消耗物品。
- 建议抓包方式：**relay 主动探针**最省事（4 字节 NPC 查询）；或 **UI 被动抓包**（活动兑换/购买次数界面）；可先发 `U32=0` 或已知 NPC。
- 已有成功样本：无（`opcode-scan` 707 未抓成功）。
- 风险/阻塞：4 字节 vs 8 字节两种请求形状（源码注释说明 8 字节是参考兼容、非原生 padding），成功包结构长且含多组计数；需要正确 NPC 前置；707 同时被 ref 的失败分支和 `ProtocolContracts` 列为关键 opcode，跨版本语义需实抓确认。

### 2.5 `oculu`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalOculusModule.cs`、`Serve100.Protocol/LocalOculusPackets.cs`、`Serve100.Game/LocalOculus.cs`、`LocalOculusCatalog.cs`、`LocalOculusResources.cs`、`LocalCommerceCatalog.Oculus.cs`。
- 请求/opcode：C2S class1 **12**（创建/开始 Oculus 队伍，`SemiRaidType==6` 走 Oculus，否则普通队伍）、**1735**（放弃/失败）、**1736**（开始，`ReadStart`）；`LocalOculusModule.cs:15`。S2C：1/12、1/1735、1/1736 结果；0/1769（入口计数）、0/1770/1771（房间/状态）、0/1734（奖励次数）、0/9（队伍信息）、0/488 公告等（`LocalOculusPackets.cs:38-39`）。
- 建议前置状态：角色在 Oculus 特殊频道（`LocalChannelKind.Oculus`，`LocalOculus.cs:27`），队伍已创建并满足人数模式（mode 2/6 单人、mode 0 为 2–4 人等，见 `LocalOculusModule.cs:39-42`）；有入场次数；GM/存档设置次数与队伍。
- 建议抓包方式：**UI 被动抓包**（进入 Oculus 频道→创建队伍→开始/放弃）；relay 构造 1/12（body 含 U8/U8/U32 长度/title 等，见 `LocalOculusPackets.ReadCreate`）需先有频道与队伍前置，12/1735/1736 可在一个会话连续尝试。
- 已有成功样本：无（`opcode-scan` 1769 未抓成功；12/1735/1736 未被 scan 收录或未成功）。
- 风险/阻塞：依赖 Oculus 频道与组队状态；1/12 与普通组队创建共用 opcode；1735/1736 语义为放弃/开始；Oculus 相关文件多（entry credit/ritual/lobby/scene），需一次完整流程；`oculuslobby`、`oculusentrycredit`、`oculusritual` 等子项随本模块。

### 2.6 `questquestion`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalQuestQuestionModule.cs`、`Serve100.Protocol/LocalQuestQuestionPackets.cs`、`Serve100.Game/LocalQuestQuestion*.cs`、`LocalQuestQuestions.cs`。
- 请求/opcode：C2S class1 **33**（`LocalQuestQuestionModule.cs:13`），仅当 `quests.Get(id)?.Kind==Question` 时由本模块处理；否则交回普通 `LocalQuestsModule`。body 固定 6 字节：`[33 00][QuestId U16][00][Answer U8]`（`LocalQuestQuestionPackets.ReadAnswer`）；S2C 1/33：成功/失败按 `LocalQuestsPackets.Triggered/Rejected`（`U8=1` 或 `U8=0+error`）。
- 建议前置状态：角色已接取“问答型”任务（`LocalQuestKind.Question`）；处于任务可交互场景/城镇；建议 GM 设置任务状态或从对应 NPC 接任务。
- 建议抓包方式：**UI 被动抓包**（问答任务弹窗选择答案）优先；relay 构造 1/33 6 字节（需已知 Question 型任务 ID 与可接受答案）。
- 已有成功样本：无（`opcode-scan` 33 未抓成功；现有成功 31/32/34 属普通任务，不等于问答 33）。
- 风险/阻塞：33 与普通任务触发/进度共用 opcode，必须按任务 Kind 与包体区分；Question 任务 ID 与答案→分支需查 PVF/资源；回包结构短，不能仅凭 33 回包判成功。

### 2.7 `tournament`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalTournamentModule.cs`、`Serve100.Protocol/LocalTournamentPackets.cs`、`Serve100.Game/LocalTournament*.cs`、`LocalDungeonCatalog.Tournament.cs`。
- 请求/opcode：C2S class1 **449**（要牌，body 空，`ReadCards` 要求 empty）与 **450**（领牌，2 字节 `[Group U8][Card U8]`）；`LocalTournamentModule.cs:12-14`。S2C：1/449 `CardsAccepted`（`[1,0,...]`）/拒绝 `[0,4,...]`；1/450 `ClaimAccepted(card)`/拒绝 `[0,4,0]`；成功领牌追加 0/13 背包投影。`Info` 要求副本 123/124、难度 2（`LocalTournamentPackets.cs:25`）。
- 建议前置状态：进入锦标赛副本 123/124（难度 2），完成战斗到达翻牌/结算阶段；单机策略每轮 1 个对手；建议 GM/副本入口直达并备份。
- 建议抓包方式：**UI 被动抓包**（锦标赛翻牌结算界面）为主；relay 需先有锦标赛 run 状态，可在结算阶段试探 449/450。
- 已有成功样本：无（`opcode-scan` 449/450 未抓成功）。
- 风险/阻塞：锦标赛副本 123/124 入口与前置未确认；449 空包体 vs 450 2 字节，奖励/卡组受 run 状态约束；成功判定看 Accepted 与 0/13 背包变化；输入/卡牌上限严格（`Info` 校验）。

### 2.8 `admin`（Handler，top）→ 别名-待合并 → `gmoperator`
- 来源/代表文件：refServer100 `devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.Admin.cs`、`Network/Handlers/GameHandler.cs` 部分类、`Infrastructure/LocalGmAdmin.cs`；生产运行时命中 `LocalGmAdmin.cs`（`server-module-names-clean-20261215.txt`）。
- 请求/opcode：**非游戏协议 opcode**。`LocalGmAdmin.cs` 起本地 HTTP 管理桥（默认 `http://127.0.0.1:18081`，token 写 `runtime/gm-admin.json`），`GameHandler.Admin` 处理 `/local/gm/state`、`/local/gm/replace`、`/local/gm/settings`、`/local/gm/clone`、`/local/events`、`/local/companion`、`/local/quest-resync`、`/local/fatigue-refresh` 等；需本地 token。
- 建议前置状态：成品服本地管理端口与 token 文件；离线/城镇状态（替换在线角色要求城镇）；GM 备份 `BackupGM`。
- 建议抓包方式：**GM 管理通道**（HTTP 管理请求/响应与 `runtime/gm-admin.json`），不是游戏抓包；relay 不适用。
- 已有成功样本：无（`opcode-scan` 无对应 opcode；生产命中 `LocalGmAdmin.cs` 仅为运行时模块名，不等于行为已验证）。
- 风险/阻塞：是 ref 架构的本地 GM 管理接口，S9A1 对应 `LocalGmOperatorService` 命名管道；生产运行时同时命中 `LocalGmAdmin.cs` 与 `LocalGmOperatorService.cs`，需确认成品服实际启用哪套。`GameHandler.Admin` 还含角色克隆 `/local/gm/clone`（`GameHandler.Admin.cs:101,203-219`，配合 `CharacterService.ClonePetIdentity`），与 agent-04 的 `characterclone` 发现重叠，见 `agent-03-new-features.md`。

### 2.9 `game`（Handler，top）→ 别名-待合并 → `routing`
- 来源/代表文件：refServer100 `devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.cs`（88KB 总处理器）、`Network/Core/ProtocolContracts.cs`、`Network/Parsers/ClientRequests.cs`。
- 请求/opcode：**无单一 opcode**；`GameHandler` 按 `packet.Opcode` 分发全部玩法（`GameHandler.cs:63-230+`），并含 `ProtocolContracts.IsHandledRequest`/`IsTelemetry` 等分类、审计、失败码映射。
- 建议前置状态：不适用（基础设施/分发层）。
- 建议抓包方式：不单独抓包；通过具体功能 opcode 观察其分发行为。
- 已有成功样本：无（不适用）。
- 风险/阻塞：与 S9A1 `Serve100.Host/Routing.cs`（`RouteRegistry`/`RouteKey`/`BodyProbes`）+ `TcpServer` + 各 `Local*Module` 是同一职责的架构差异，不是独立玩法；归并到 `routing`。若集成者希望保留为架构说明，可另记，不建议作为待抓功能。

### 2.10 `gmoperator`（Service，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalGmOperatorService.cs`、`LocalGmOperatorService.Mail.cs`、`LocalGmOperatorService.Outbox.cs`、`LocalGmOperatorService.Wisdom.cs`、`Serve100.Infrastructure/Storage/LocalGmMailOutbox.cs`、`LocalGm.cs`/`LocalGmCera.cs`/`LocalGmWallet.cs`/`LocalGmWisdomSupply.cs`。
- 请求/opcode：**非游戏协议 opcode**。同 OS 用户命名管道（`PipeName`=`Serve100.CeraOps.<hash>`）运行操作端 IPC，帧上限 4096，操作类型含点券/金币/疲劳/邮件/智慧发放与回读（`LocalGmOperatorReply`）；经既有串行 owner 提交，不直接改玩家库。
- 建议前置状态：GM 操作端/控制台在运行；角色在 `TownReady` 且已初始化（邮件/钱包投递要求）；GM 策略授权（`LocalGmPolicy`）；备份存档。
- 建议抓包方式：**GM 控制台/操作端**（命名管道 IPC 请求/响应、回读结果与审计日志）；不是游戏抓包；relay 不适用。
- 已有成功样本：无（无游戏 opcode；生产运行时命中 `LocalGmOperatorService`）。
- 风险/阻塞：依赖同用户/管道名与 GM 授权；会改角色资产/邮件，需审计与回滚；与 `admin`/`gmadmin`/`gmfeature`/`gmmailoutbox` 的归并关系见 §4。

### 2.11 `dialogue`（Service）→ 别名-待合并 → `quest`
- 来源/代表文件：115CN `参考源码/115CN服务端源码/src/115CN.Game/Services/DialogueService.cs`、`src/115CN.Game/Protocol/GameOpCode.cs`（`DialogueChoose=31`、`Dialogue=202`）。
- 请求/opcode：115CN C2S **31**（`DialogueChoose`）/S2C **202**（`Dialogue`）；`DialogueService.Open/Choose/Close` 管理 NPC 对话节点、ActiveShopId/ActiveDungeonId。S9A1 对应 1/**31** 任务交互（`LocalQuestsModule`）与 1/**33** 问答（`LocalQuestQuestionModule`）；S9A1 无独立 `DialogueService`（NPC 对话由客户端本地委托，`LocalQuests.cs:202` 注释）。
- 建议前置状态：角色在城镇且靠近可对话 NPC；115CN 版需 115CN 客户端与 NPC 对话数据。
- 建议抓包方式：若验证 115CN 行为用其客户端**被动抓包**（31/202）；S9A1 侧通过 31/33 的任务被动抓包覆盖。
- 已有成功样本：无（opcode-scan 31/32/34 为 S9A1 普通任务样本，非 115CN 对话 202；31 回包语义不同）。
- 风险/阻塞：115CN 31/202 与 S9A1 31/33 编号/语义不同；S9A1 不是独立服务；归并到 `quest`，并在备注注明 115CN 对话与 `questquestion` 33 的关系。

## 3. 深查项：shard-06（top 10 + Module/Handler/Service；Store 附注）

### 3.1 `avatarabilitychange`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalAvatarAbilityChangeModule.cs`、`Serve100.Protocol/LocalAvatarAbilityChangePackets.cs`、`Serve100.Game/LocalAvatarAbilityChange.cs`、`LocalPvfAvatarAbilityChangeCatalog.cs`。
- 请求/opcode：C2S class1 **451**（`LocalAvatarAbilityChangeModule.cs:11,13`），body 固定 13 字节：`[Source U16][SourceTemplate U32][Avatar U16][AvatarTemplate U32][Ability U8]`（`LocalAvatarAbilityChangePackets.Read`）；约束 `avatar<=479`、模板非 0/非 `FFFFFFFF`、`ability!=255`。S2C：成功 0/13 时装背包＋1/451 `[01][avatar U16][ability U8]`＋0/13 普通背包；失败 1/451 `[00]`。
- 建议前置状态：角色在可写场景；普通背包（Location 0）有源物品且模板匹配，时装（Location 1）槽位/模板匹配；`Ability` 为合法值；建议 GM 发对应源物品与时装并备份。
- 建议抓包方式：**UI 被动抓包**（时装变更能力/属性选择界面）优先；relay 构造 1/451（13 字节），需先备好源物品与时装实例。
- 已有成功样本：无（`opcode-scan` 451 未抓成功）。
- 风险/阻塞：源物品与时装实例双重匹配，模板 ID 不能由请求任意填充（模块先校验再 prepare）；会消耗源物品并改时装，需备份；成功判定看 1/451 Accepted 与 0/13 两次投影。

### 3.2 `classchange`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalClassChangeModule.cs`、`Serve100.Protocol/LocalClassChangePackets.cs`、`Serve100.Game/LocalClassChange.cs`、`LocalClassReplacement.cs`、`LocalClassReplacementSkills.cs`、`LocalClassTicket.cs`。
- 请求/opcode：C2S class1 **1880**（首次转职，14 字节，`Read`：前 13 字节不解释、`body[13]=Grow`）、**777**（职业替换，15 字节，`ReadReplacement`：`body[13]=Grow`、`body[14]=Mode`）、**494**（转职券，4 字节 `[Slot U16][Grow U8][Mode U8]`）；`LocalClassChangeModule.cs:27-30`、`LocalClassChangePackets.cs:9-30`。S2C：1/1880 `[01]`/失败；1/777 `[01][I32 result][U8 count]`；1/494；状态投影 0/**1141**（`ReplacementState`，在 120/143 入场时发送）；成功追加 0/2、0/19、任务与背包投影。
- 建议前置状态：城镇内；角色等级/任务与费用满足（`LocalClassChangeRules` 校验等级/费用/任务/职业分支；替换要求 `GrowType<=5` 等）；转职券在背包；建议 GM 设等级/发券并备份。
- 建议抓包方式：**UI 被动抓包**（转职/职业替换/使用转职券）为主；relay 构造 1880（14B）/777（15B）/494（4B）需前置达标，且会永久改职业/技能/任务，务必先备份。
- 已有成功样本：无（`opcode-scan` 1880/777/494 未抓成功）。
- 风险/阻塞：三种请求共用 Grow 语义、body 长度严格（14/15/4）；会重算技能/任务/SP 并写档；0/1141 状态投影只在 120/143 入场变化时出现；职业替换数量 `count<=127`；跨版本 opcode 777/494 也出现在 `classreplacement` 行，注意不要重复。

### 3.3 `emblem`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalEmblemModule.cs`、`Serve100.Protocol/LocalEmblemPackets.cs`、`Serve100.Game/LocalEmblem*.cs`、`LocalEmblems.cs`、`LocalEmblemSocketCatalog.cs`。
- 请求/opcode：C2S class1 **201**（时装徽章：`Space U8(1/3)`、`Target U16<=479`、`Reference U32`、`Count U8(1..5)`、每行 `Slot U16+Ref U32+Socket U8`，尾部 padding≤16）、**907**（装备徽章：`Target U16`、`Reference U32`、`Count U8(1..2)`、行同上）、**908**（开槽：`Target U16`、`Reference U32`、`Material U16<=360`，8 字节）；`LocalEmblemModule.cs:10-12`、`LocalEmblemPackets.cs`。S2C：1/201/907/908 Accepted（`[01][count][每行 slot U16+remaining U32]`）或 Rejected；成功追加 0/13/14 时装/装备投影。
- 建议前置状态：城镇内；目标时装/装备实例存在且 Reference 匹配；拥有徽章材料/开槽材料；建议 GM 发徽章与目标装备/时装并备份。
- 建议抓包方式：**UI 被动抓包**（时装/装备徽章镶嵌、开槽界面）优先；relay 构造 201/907/908 需先有实例 Reference（U32 为客户端不透明实例引用，非模板 ID）。
- 已有成功样本：无（`opcode-scan` 201/907/908 未抓成功）。
- 风险/阻塞：请求含实例 Reference 与不透明 slot，无法仅凭模板猜；会消耗徽章/材料并改装备/时装；201 与 907 的 body 布局相近但首字段不同（Space U8 vs Target U16）；失败回包短，需按 body 判定。

### 3.4 `fatigueitem`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalFatigueItemModule.cs`、`Serve100.Game/LocalFatigueItem*.cs`、`LocalFatigueItemResources.cs`、`LocalFatigueItems.cs`、`Serve100.Protocol/LocalQuestTicketPackets.cs`。
- 请求/opcode：C2S class1 **507**，仅 `Action==58`（疲劳药）由本模块处理（`LocalFatigueItemModule.cs:11,18`）；body 为 19 字节信封 `[Slot U16][List U8][Reserved U32][Action U32][Arg0 U32][Arg1 U32]`（`LocalQuestTicketPackets.Read`），要求 `List==0`（普通背包）。S2C：1/507 ACK（`Accepted/Rejected`）；成功追加 0/**36**（疲劳值）与 0/**13**（背包）。
- 建议前置状态：城镇/可写场景；普通背包（List 0）有疲劳药；当前疲劳未满或允许使用；建议 GM 发疲劳药/调整疲劳并备份。
- 建议抓包方式：**relay 主动探针**（1/507 + Action=58，19 字节，slot 指向背包疲劳药）较直接；或 UI 使用疲劳药**被动抓包**。
- 已有成功样本：无（`opcode-scan` 507 未抓成功）。
- 风险/阻塞：507 为多模块共享（questticket、fatigueitem、auraskin Action230、level100capsule Action193），必须按 Action 与模板区分；成功判定看 1/507 Accepted 后是否出现 0/36 疲劳变化与 0/13 背包；会消耗道具。

### 3.5 `petcare`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalPetCareModule.cs`、`Serve100.Game/LocalPetCare*.cs`、`LocalPetCareCatalog.cs`、`LocalSpecialAssetsPackets.cs`。
- 请求/opcode：**无独立 C2S opcode**。模块包装所有 C2S class1 路由（`LocalPetCareModule.cs:12`），对任意入站包（重点 1/3、7、8、44）做宠物饱食度时钟同步；若适用且有变化，S2C 0/**103** `LocalSpecialAssetsPackets.Satiety(NativeSerial, Satiety)`（`op3/7/8` 为暂停时钟，`C44` 在 ACK 后发布最终值）；成功提交 `LocalPetClockCommand`。
- 建议前置状态：角色拥有/装备可识别宠物（`SpecialAssets.Items` 中存在 `Pet` 且 catalog 有定义）；在城镇/普通场景活动使时间推进；建议 GM 给宠物并备份。
- 建议抓包方式：**被动抓包**（带宠物在城镇/副本活动，观察 0/103 饱食度推送）；relay 可发任意 3/7/8/44 触发时钟检查，但需宠物前置。
- 已有成功样本：无（无独立请求 opcode；`opcode-scan` 未针对 103 验证）。
- 风险/阻塞：被动挂钩在所有 class1 包上，常被误认为“无回包”；成功判定应看 0/103 与饱食度状态变化，而非请求 opcode；与 3/7/8/44 其他模块叠加，需注意投影顺序；可能改存档时钟。

### 3.6 `questticket`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalQuestTicketModule.cs`、`Serve100.Protocol/LocalQuestTicketPackets.cs`、`Serve100.Game/LocalQuestTickets.cs`、`LocalQuestTicketDefinitions.cs`、`LocalPastQuestsPackets.cs`。
- 请求/opcode：C2S class1 **507**（使用任务完成券/觉醒券，body 19 字节；`Action==239` 交回内层普通处理）与 **1422**（预览，4 字节 `U32 target`，`ReadPreview`→`LocalPastQuestsPackets.ReadPreview`）；`LocalQuestTicketModule.cs:11,18-26`。S2C：1/507 成功 `[01][slot U16][list U8][action U32]`/失败 `[00][0 U16][slot U16][list U8][action U32]`；1/1422 `[1]`/`[0,0,0]`；成功追加 0/2、0/19、任务投影与背包投影。
- 建议前置状态：城镇/可写场景；背包有对应任务完成券/觉醒券道具（有冷却/回执记录）；待完成任务链满足；建议 GM 发券并备份。
- 建议抓包方式：**UI 被动抓包**（使用任务完成券/预览界面）为主；relay 构造 1/1422（4 字节目标）可先做预览；1/507 需 Action/slot 与券模板匹配。
- 已有成功样本：无（`opcode-scan` 507/1422 未抓成功）。
- 风险/阻塞：507 多模块共享（见 3.4/2.1）；11 个 Action 各有条件尾与回执；预览 1422 与 `past`/`pastquest` 行共用；会补完任务链并发奖励，需备份。

### 3.7 `tutorial`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalTutorialModule.cs`、`Serve100.Game/LocalTutorial*.cs`、`LocalTutorialCatalog.cs`、`LocalDungeonFlow.cs`、`LocalEntryPackets.cs`。
- 请求/opcode：**无专用 C2S opcode**。模块包装 1/**39**、**42**、**46**、**120**、**143**（`LocalTutorialModule.cs:10`）。原生客户端：1/15、1/16 自行进教程副本；1/42 离场时完成教程；1/46 为副本结算（`ReadPlayResult`，不结算不回包）；完成时投影 0/2、0/23、0/24。非原生模式在 Boss 房清完时自动完成并自动入场。
- 建议前置状态：新角色且 `Gameplay.Tutorial.Completed=false`，教程 Gate 副本待开始；使用原生客户端流程；建议新建角色/清空教程进度并备份。
- 建议抓包方式：**被动抓包**（新角色首次进入教程→通关→离开）为主；relay 构造 42/46 需处于教程 Gate run。
- 已有成功样本：无（`opcode-scan` 39/42/46 未抓成功；120/143 为场景加载/初始化）。
- 风险/阻塞：与通用副本 15/16/39/42/46/120/143 共用；成功判定依赖教程进度/完成事件而非某个 ACK；原生与非原生分支不同（`NativeGameCodec.Enabled`）；容易因提前推副本包打乱客户端加载顺序。

### 3.8 `anton`（Handler，top）→ 别名-待合并 → `antonraid`
- 来源/代表文件：refServer100 `Network/Handlers/GameHandler.Anton.cs`、`Network/Builders/AntonPackets.cs`、`Game/Raid/AntonRaidService.cs` 等；精灵 `参考源码/精灵之诗-poemtry-of-elves/src/FreshRoot/GameServer.Anton.cs`、`AntonPackets.cs`、`AntonRaid.cs`、`AntonRaidCatalog.cs`。S9A1 **无 Anton 模块/路由**。
- 请求/opcode：ref/精灵 安东团本命令 C2S **650–662**（`GameHandler.Anton.cs:105-151`；精灵 `GameServer.Anton.cs:152-295`：650 入场费用信息、651 跳过动画、652 选奖励卡、653 行为、654 设符号、655 消息、656 创建、657 离开、658 开始、659 等待、660 重入、661 管理、662 改信息），并复用既有 1/15、16、42、46、69、70、71、72、132 在团本上下文中的流程；S2C 569/575 等通知。`AntonContract.Command` 判定命令 opcode。
- 建议前置状态：成品服需确认启用 Anton 团本通道/入口（Anton 频道、队伍、入场券/疲劳/阶段）；若成品服无 Anton 模块（S9A1 无，生产运行时命中未观察），则本项可能不可达。
- 建议抓包方式：先查成品服运行时模块/入口是否含 Anton；若支持，**UI 被动抓包**（Anton 频道/团本入场→阶段流程）为主，relay 构造 650–662 需团本上下文。
- 已有成功样本：无（`opcode-scan` 未收录 650–662；生产命中未观察）。
- 风险/阻塞：**最大不确定性**：S9A1 无实现、生产命中未观察；需先确认成品服是否支持 Anton；复用 15/16/42/46/69/70/71/72/132 与普通副本流程重叠，成功判定要结合团本状态；与 `antonraid`（Service）、`antoncontract`、`antonentry` 同属一功能，建议统一归并到 `antonraid`。opcode 1851/1852 在 S9A1 是战令推送，与精灵 BlackCrow 的 1851/1852 冲突，勿混。

### 3.9 `gameconnection`（Handler，top）→ 别名-待合并 → `routing`
- 来源/代表文件：115CN `参考源码/115CN服务端源码/src/115CN.Server/Hosting/GameConnectionHandler.cs`；对照 `ChannelConnectionHandler.cs`（shard-01 `channelconnection`）、`ChannelDirectory.cs`、`GameOpCode.cs`。
- 请求/opcode：115CN 游戏端口会话状态机：先下发 `ChannelInfoCn115`（含 334 字节会话材料，客户端据此推 14 层密钥）；客户端握手 (1,**2496**)/(1,**1554**)；登录 (1,**1**)；选角 (1,**4**)；之后处理副本/战斗/结算/翻牌等全流程（注释见文件头）。`GameConnectionHandler.cs` 内含 `QueueDungeonEntry` 等 GM/调试入口。
- 建议前置状态：115CN 客户端与匹配服务端；握手后登录/选角；有可用账号角色与频道。
- 建议抓包方式：**被动抓包**（115CN 客户端登录/选角/进副本）；relay 需完整 115CN 加密握手与会话材料，成本高。
- 已有成功样本：无（生产命中未观察；`opcode-scan` 为 S9A1 视角，不含 2496/1554）。
- 风险/阻塞：是 115CN 的游戏端口总处理器，不是单一功能，且与 S9A1 架构差异极大；归并到 `routing`（并注明与 `channelconnection` 通道端口不同：`gameconnection` 是游戏端口，`channelconnection` 是通道端口）。登录/选角部分对应 `entry`，副本/战斗部分对应 `dungeoncombat`/`dungeonsettlement` 等，不要重复单列。

### 3.10 `itemuse`（Service，top）→ 别名-待合并 → `potion`
- 来源/代表文件：refServer100 `devtools-x/ref/Server100/Server/Serve100/Game/Characters/ItemUseService.cs`；S9A1 `Serve100.Protocol/LocalItemUsePackets.cs`、`Serve100.Host/LocalPotionModule.cs`、`LocalHpMpModule.cs`、`LocalExperienceItemModule.cs`。
- 请求/opcode：ref `CharacterService.ConsumeRecovery` 处理消耗品 HP/MP 恢复（读 PVF `hp recovery`/`mp recovery`、最低等级、冷却组 `cooltime group`），并校验模板/槽位/冷却；对应 S9A1 消耗品恢复 1/**44**（`LocalPotionModule`）、HP/MP 报告 1/**897**（`LocalHpMpModule`）、经验道具 1/**44/30**（`LocalExperienceItemModule`）。S9A1 `LocalItemUsePackets` 只是槽位校验辅助（`ConsumableSlot`，被 `LocalLotteryPackets` 复用），不是独立路由。
- 建议前置状态：背包有可恢复消耗品（模板含 HP/MP 恢复、等级达标、冷却已过）；S9A1 侧为 1/44 或 1/897 对应前置。
- 建议抓包方式：**UI 被动抓包**（使用血/蓝药）或 relay 构造 1/44、1/897（需选对模板与 body 形状）；ref 的 `SwapSkillSlots` 仅见 `ChainFlows.cs` 测试链引用，未见路由，不单列。
- 已有成功样本：无（`opcode-scan` 44/897 未抓成功；生产运行时命中 `LocalItemUsePackets` 仅说明辅助文件在成品服，不等于 ref `ItemUseService` 已启用）。
- 风险/阻塞：`itemuse` 键来自 ref 服务，S9A1 已拆到 potion/hpmp/experienceitem 等多模块；归并到 `potion`，备注同步指向 `hpmp`/`experienceitem`；1/44 与 disguise/experienceitem 共用；1/897 与 sevenbuff 共用，需按 body 区分。

### 3.11 `fatigue`（Service，top）→ 别名-待合并 → `dailyfatigue`
- 来源/代表文件：refServer100 `Game/Characters/FatigueService.cs`；精灵 `参考源码/精灵之诗-poemtry-of-elves/src/FreshRoot/CharStore.DailyFatigue.cs`；S9A1 疲劳逻辑分布 `LocalEntryPackets.Fatigue`（0/36）、`LocalDungeon*`、`LocalFatigueItemModule`（1/507 Action58）。
- 请求/opcode：**无独立 C2S**。ref `FatigueService`：`DayKey`=UTC+8 减 6 小时（每日 06:00 重置），`Refresh` 按 `fatigue_limit`(默认 156) 钳制并重置，`Charge` 进新副本房间扣 1（`entry` 且 0 时拒绝）；对应 S9A1 0/**36** 疲劳通知与副本/入场扣减；115CN 为 0/36（`FatigueCn115`）。
- 建议前置状态：角色在城镇/副本流程；疲劳值/上限可读写；GM 可调疲劳（`GmGameplayControls.FatigueKind` 属 ref）或跨天观察重置；备份存档。
- 建议抓包方式：**被动抓包**（进入新副本房间观察 0/36 与疲劳扣减；或跨 06:00 重置）＋ GM/存档调疲劳；无独立请求可 relay 构造。
- 已有成功样本：无（`opcode-scan` 36 仅验证城镇切换，不是疲劳样本）。
- 风险/阻塞：不是独立协议功能，而是策略/状态；`fatigue`/`dailyfatigue`/`fatiguecn115` 三行同义，建议统一归并到 `dailyfatigue`；与 `fatigueitem`（1/507 Action58）区分（一个是恢复道具，一个是扣减/重置策略）；06:00 时区边界需在成品服确认。

### 3.12 附：`sqlitestate`（Store）
- 来源/代表文件：S9A1 `Serve100.Infrastructure/Storage/SqliteStateStore.cs` 及分部类（`SqliteStateStore.*.cs`）。
- 结论：持久化仓储基础设施（事务、快照、回执、迁移），不是独立客户端玩法/协议功能 → `不适用`，`当前状态=不适用`。`opcode-scan` 不适用；无成功样本概念。风险：不涉及抓包；若需验证存储一致性，应通过具体业务模块的保存/回滚用例，而非单列抓包。

## 4. 别名-待合并清单（35 行，供集成者合并）

> 目标键是**建议归并目标**，最终由集成者确认；本报告不改总账。合并时请保留各行备注里的差异/风险说明。

### 4.1 shard-05（19 行）

| 行键 | 目标键 | 依据摘要 |
|---|---|---|
| `admin` | `gmoperator` | ref `GameHandler.Admin.cs`+`LocalGmAdmin.cs` 本地 HTTP GM 管理 vs S9A1 `LocalGmOperatorService` 命名管道；生产命中 `LocalGmAdmin.cs`；含 `/local/gm/clone` 等子路由（关联 agent-04 `characterclone`） |
| `game` | `routing` | ref `GameHandler.cs` 总分发器 vs S9A1 `Routing.cs`+`TcpServer`；非单一功能 |
| `dialogue` | `quest` | 115CN C2S 31/S2C 202 NPC 对话 vs S9A1 `LocalQuestsModule` 1/31 + `questquestion` 1/33 |
| `automaticcard` | `cardreward` | 精灵 `AutomaticCards.cs` op71 组队共享翻牌/自动翻 vs S9A1 `LocalDungeonSettlementModule` 1/71、ref `CardRewardService` |
| `completionticket` | `questticket` | 精灵 `CompletionTickets` 觉醒/任务完成券 vs S9A1 `LocalQuestTicketModule` 1/507/1422 |
| `entrystate` | `entry` | 精灵 `GameServer.EntryState.cs` 构造 ACK4 入场状态 vs S9A1 `LocalEntryModule/LocalEntryPackets`（entry 已完成） |
| `evildomtransition` | `evildomrun` | 精灵 Evildom 结算/切换分支（0/46、0/72）；与 `evildomrun`/`evildombossdrop` 同族，S9A1 无 |
| `fatiguecn115` | `dailyfatigue` | 115CN 疲劳 0/36 + 角色列表剩余值 vs ref `FatigueService`/精灵 `DailyFatigue`/S9A1 0/36 |
| `gmadmin` | `gmoperator` | ref `LocalGmAdmin.cs` 本地 HTTP GM 管理桥（生产命中） vs S9A1 命名管道 GM 操作服务 |
| `loginreplycn115` | `entry` | 115CN 登录应答 1/1 vs S9A1 登录/选角（entry）；115CN 另有 HTTP `loginapi` 属不同层 |
| `npcquest` | `quest` | 精灵 1/33 NPC 任务交互、1/34 交任务 vs S9A1 `LocalQuestsModule`/`LocalQuestQuestionModule` |
| `partyhub` | `ordinaryparty` | 精灵 `PartyHub.cs` 组队状态/容量 vs S9A1 `LocalOrdinaryParty` + `party/partycreate` |
| `questprotocolcn115` | `quest` | 115CN 任务协议编解码 vs S9A1 `LocalQuestsPackets`/`LocalQuestsModule` |
| `skilltrainingrequest` | `skilltraining` | ref op29 请求解析 vs `GameHandler.SkillTraining`；S9A1 `LocalSkillsModule` 1/29 |
| `startmapcn115` | `entry` | 115CN S2C 29 城镇地图 vs S9A1 entry/dungeon 投影；注意 115CN 29 与 S9A1 技能训练 29 冲突 |
| `throneroom` | `evildomrun` | 精灵 Evildom 王座房独立移动/清房（1/45、1/39、0/31）；S9A1 无 |
| `characterskill` | `skill` | ref `CharacterSkillCatalog` 初始技能/授予 vs S9A1 `LocalSkillCatalog`/`LocalSkills` |
| `pvfprogression` | `progression` | 115CN `PvfProgressionCatalog`（exptable/monsterexp/sptable）vs S9A1 `LocalProgressionCatalog`+`LocalDungeonExperienceCatalog` |
| `gmfeature` | `gmmailoutbox` | ref `GmFeaturePackets` GM 邮箱/宠物包构造 vs S9A1 `LocalGmMailOutbox`/`LocalGmMail`；**GM 宠物/生物注入部分 S9A1 无对应，见 new-features** |

### 4.2 shard-06（16 行）

| 行键 | 目标键 | 依据摘要 |
|---|---|---|
| `anton` | `antonraid` | ref/精灵 安东团本 C2S 650–662 + 复用副本流程；S9A1 无；与 `antonraid`/`antoncontract`/`antonentry` 同属一功能 |
| `gameconnection` | `routing` | 115CN 游戏端口会话状态机（握手 2496/1554、登录 1、选角 4、副本/战斗/结算）；与 `channelconnection`（通道端口）不同；S9A1 对应 `Routing`/`TcpServer`+entry/dungeon 模块 |
| `fatigue` | `dailyfatigue` | ref `FatigueService` 每日 06:00 重置/入新房扣 1；S9A1 0/36 + 副本流程；精灵 `DailyFatigue` |
| `itemuse` | `potion` | ref `ItemUseService.ConsumeRecovery` 消耗品恢复 vs S9A1 `LocalPotionModule` 1/44、`LocalHpMpModule` 1/897、`LocalExperienceItemModule` 1/44/30；`LocalItemUsePackets` 仅辅助 |
| `branch` | `entry` | 精灵 `CharStore.Branch` 角色创建分支（grow_type）+ 技能分支授予 vs S9A1 entry 创建与 classchange/skills 的 GrowType/技能授予 |
| `containermove` | `asset` | ref `ContainerMoves` 1/19 个人/账号仓库移动 vs S9A1 `LocalAssetsModule` 1/19/20/305–308；已有 op19 成功样本 |
| `exile` | `exilerun` | 精灵 `GameServer.Exile` 流放者山脉（1/1816、0/1947/1948）与 `ExileRun` 同属一功能；S9A1 无 |
| `gameserver` | `routing` | 精灵 `GameServer.cs` 总分流/总状态 vs S9A1 `Routing`+`TcpServer`+各模块；非单一功能 |
| `itemmovecn115` | `asset` | 115CN `ItemMoveCn115` CMD19（29/32 字节）vs S9A1 `LocalAssetsModule` 1/19/20；已有 op19 成功样本 |
| `loginrequest` | `entry` | 精灵 `LoginRequest` 登录请求解析 vs S9A1 `LocalEntryModule`+`TcpServer` |
| `oculuslobby` | `oculu` | 精灵 `GameServer.OculusLobby` 大厅/入口计数 0/1734/1769/537 vs S9A1 `LocalOculusModule`（12/1735/1736/1734/1769） |
| `relay` | `partyudp` | 精灵 `GameServer.Relay` 组队点对点 TCP 中继（端口 20181、13 字节帧）与 `PartyUdp`（op11/26 端点/UDP 上报）同属组队中继；S9A1 无 |
| `sale` | `commerce` | 精灵 `CharStore.Sale` NPC 出售 1/22 vs S9A1 `LocalCommerceModule` 1/22；已有 op22 成功样本（`prod-scan2-sale2`） |
| `siroccochallengecount` | `siroccochallenge` | 精灵 `SiroccoChallengeCounts` 每日/每周入场计数（100000531）与 `GameServer.SiroccoChallenge` 同属一功能；S9A1 无 |
| `sirocostory` | `sirocoquestchain` | 精灵 `CharStore.SirocoStory`（任务 12301 story_map_ready/完成）与 `GameServer.SirocoQuestChain` 同属一任务链；S9A1 无 |
| `pvfquest` | `quest` | 115CN `PvfQuestCatalog` 从 PVF 解析任务目录 vs S9A1 `LocalQuestCatalog` |

## 5. 新增-待归类候选（11 行，跨版本新增，非别名）

> 这些键已存在于总账（多数 `跨版本新增候选=是`），相对 S9A1 确属新增/无对应实现；CSV 标 `新增-待归类`、`当前状态=待抓`。**均未在成品服实测，生产命中见各行原列（多为未观察）。**

| shard | 行键 | 来源/代表文件 | 源码可能 opcode | 建议归并/备注 |
|---|---|---|---|---|
| 05 | `blackcrow` | 精灵 `GameServer.BlackCrow.cs`、`BlackCrowRun.cs` | 1/1851、1852、1853、1856、1857；0/2002 状态；0/537、1734 次数 | 黑鸦之境；S9A1 无；注意 S9A1 1851/1852 是战令 S2C 推送（opcode 冲突）；与 `blackcrowrun`（shard-07）同族，建议合并到 `blackcrow` 或 `blackcrowrun` |
| 05 | `playermenu` | 精灵 `GameServer.PlayerMenu.cs` | C2S 13 字节（未单独确认请求 opcode）→ S2C 0/7；kind 0 组队邀请、10 团队邀请、15 菜单 | 查看玩家菜单/邀请入口；S9A1 无直接对应；与 `partyinvite`/`raidinvite` 相关，建议归入组队/社交族 |
| 05 | `siroccochallenge` | 精灵 `GameServer.SiroccoChallenge.cs`、`SiroccoChallengeDungeons.cs`、`SiroccoChallengeRun.cs` | 1/16 入场、1/46 结算、1/45、0/589 顺序副本信息、0/537 次数 | 希洛克征战；S9A1 无；本 shard 的 `sirocoquestchain` 与 shard-06 `siroccochallengecount`/`sirocostory` 同族；counts 已建议并入本键 |
| 05 | `sirocoquestchain` | 精灵 `GameServer.SirocoQuestChain.cs`、`SirocoQuestChain.cs` | 1/33 触发、1/34 完成、1/45 移动、0/561、0/29 投影 | Sirocco 任务链（12301 等）；S9A1 无；shard-06 `sirocostory` 已建议并入本键 |
| 06 | `avataroptionrule` | 精灵 `AvatarOptionRules.cs`（`avatar-option-rules.json`） | 无独立 opcode；约束时装穿戴职业/选项 | S9A1 无同名规则；建议归入 `avatar` 族或确认是否缺失校验 |
| 06 | `blackcrowremodel` | 精灵 `CharStore.BlackCrowRemodel.cs` | 1/1854（RANDOM_CHANGE_ABILITY，11B）、1/1855（SET_CHANGE_ABILITY，6B）；changeability.etc | 实际是**装备变更能力**（非黑鸦副本、非 S9A1 `remodel` 升级改造）；S9A1 无；`opcode-scan` 1854/1855 未抓成功；建议改名/单列 `changeability`（见 new-features） |
| 06 | `characterstat` | ref `GameWorld/CharacterStatCatalog.cs`；精灵同名 | 无独立 opcode；PVF 派生基础属性表 | S9A1 无同名 stat 目录；跨版本候选；需确认成品服角色面板数值来源 |
| 06 | `epicquest` | 精灵 `EpicQuests.cs` | 随 1/33、34 等任务流程；hunt/clear/npc range | S9A1 无 Epic/Hunt 任务规则（由通用 `LocalQuests` 处理）；跨版本候选 |
| 06 | `guidequestreward` | 精灵 `GuideQuestRewards.cs` | 随任务 6404 完成；奖励 490014161 x2 | S9A1 未检索到 6404/490014161 特殊处理；疑似 S9A1 缺失奖励修复；需确认成品服 6404 是否发放 |
| 06 | `partyinvite` | 精灵 `GameServer.PartyInvites.cs` | 1/11 接受、1/12 创建、1/13 离队、0/9 队伍信息 | S9A1 有组队创建 12/离开 13，但未见邀请/接受 1/11；建议并入 `party` 族或单列 |
| 06 | `specialdungeon` | 精灵 `GameServer.SpecialDungeons.cs` | 复用 1/16、1/1736、1/15、1/72、1/1735、1/42 等 | 特殊副本通用分发/人数策略（Oculus/Evildom/Exile/BlackCrow/Sirocco/Ozma/Prey/CosmoFiend）；S9A1 无；跨版本候选，建议按特殊副本族归并 |

## 6. 未确认/阻塞与跨版本冲突

1. **生产支持未确认**：`admin`/`game`/`dialogue`/`anton`/`gameconnection` 等跨版本行 `生产运行时命中=未观察`；`anton` 在 S9A1 完全无实现，需先查成品服运行时/入口是否含 Anton，否则后续抓包可能不可达。
2. **GM 通道二选一**：生产运行时同时命中 `LocalGmAdmin.cs`（ref 本地 HTTP 管理）与 `LocalGmOperatorService`/`LocalGmMailOutbox`（S9A1 命名管道），需确认成品服实际启用哪套（或两者并存）。`admin`/`gmadmin`/`gmoperator`/`gmfeature`/`gmmailoutbox` 的归并以此为前提。
3. **共享 opcode 冲突（必须在实抓时按上下文/包体区分）**：
   - `507`：`questticket`（默认）、`fatigueitem`（Action 58）、`auraskin` 宠物皮肤（Action 230）、`level100capsule`（Action 193）、inner 透传（Action 239）。
   - `33`：`questquestion`（Question 型任务）与普通 `LocalQuestsModule`。
   - `44`：`potion`、`disguise`、`experienceitem`（经验道具）。
   - `897`：`hpmp` 与 `sevenbuff`。
   - `23`：`equipmentrepair`（8 字节单修/全修）与 `automaticrepair`（7 字节自动修理）；成功样本 23 请求为 8 字节 `00FFFFFFFF000000`（evidence `prod-scan2-repair2`），归属需 lead 确认。
   - `12`：普通组队创建与 Oculus 创建（`SemiRaidType==6` 分支）。
   - `16/15/42/46/69/70/71/72/132`：普通副本/特殊副本/安东团本共用（Anton 上下文依赖）。
   - `29`：S9A1 技能训练 29 vs 115CN 城镇地图 S2C 29。
   - `1851/1852`：S9A1 战令 S2C 推送 vs 精灵 BlackCrow C2S 开始（1851/1852）；`217`：S9A1 全修 vs ref 后台上报（agent-04 已发现，本报告从 `LocalCommerceModule.cs:73,101` 与 ref `GameHandler.cs:779-783` 复核）。
4. **无独立 opcode/被动挂钩项**：`dungeonspecialreward`（随 4/15/16/37/42/71/72/120/143）、`petcare`（包装全部 class1，重点 3/7/8/44，回 0/103）、`tutorial`（包装 39/42/46/120/143）、`fatigue`（策略+0/36）、`gameplayprofile`/各类规则目录（随模块）；不能用“发某 opcode 收同 opcode 回包”判成功，需看状态投影/通知/存档变化。
5. **opcode 未确认项**：`avatarbox`（commerce 仅见 `LocalAvatarBoxCommand` 分支，未见独立读取路由；待核对 1/160/510 礼盒流程）；`seriawarp`（未见独立 C2S，随城镇传送）；`playermenu` 请求 opcode（精灵侧发送 0/7，请求入口未在文件内显式编号）；`channeldirectory` 为通道 opcode 18 / 115CN msg 1/17，非游戏 class1 opcode。以上均在 CSV 备注标未知，未编造。
6. **抓包前需备份/可回滚**：改名（90 天冷却/券）、转职/职业替换（任务/技能/SP 重算）、时装变更能力/徽章（消耗材料）、任务券/疲劳药、翻牌/特殊副本奖励次数、邮件/钱包/GM 发放。建议每项先备份角色存档与 `runtime` 状态，再实抓。
7. **自动化归一化局限**：`feature-ledger` 的跨版本候选存在同功能多键（如 `anton`/`antonraid`/`antoncontract`/`antonentry`；`exile`/`exilerun`；`relay`/`partyudp`；`sirocco*`；`blackcrow`/`blackcrowrun`/`blackcrowremodel`；`itemuse` vs `potion`/`hpmp`；`fatigue`/`fatiguecn115`/`dailyfatigue`），本报告已尽量按功能归并；`blackcrowremodel` 与 `blackcrow` 实际不同（前者是装备变更能力），不要按文件名合并。

## 7. 新功能与总账外候选

- 严格意义“总账完全没有主键”的功能：本轮未发现（所有代表文件均已由总账某键覆盖；shard 行键本身都在总账）。
- 但发现 3 项**归属不完整/命名误导**、建议集成者处理（详见 `agent-03-new-features.md`）：
  1. `changeability`（装备变更能力，精灵 `BlackCrowRemodel`，op1854/1855）现挂在误导性的 `blackcrowremodel` 下，建议拆出/改名；
  2. `gmpet`（GM 宠物/生物列表注入与校验，ref `GmFeaturePackets.Creatures/ValidateCreatures`）无独立键，隐含在 `gmfeature`；S9A1 无对应；
  3. 复核确认 agent-04 的 `characterclone`（ref `GameHandler.Admin.cs` `/local/gm/clone` + `CharacterService.ClonePetIdentity`；S9A1 无 clone 端点），建议作为 `admin`/`gmoperator` 子功能或新键登记。

## 8. 自检

- CSV 完整性：`shard-05.csv`、`shard-06.csv` 各 98 行（1 表头 + 97 数据），每行 22 字段；UTF-8 BOM + CRLF 保持与原文件一致；无未转义逗号/引号。
- 字段核对：`owner=agent-03`（97+97）、`领取状态=已完成`（97+97）；`检查结果` 分布见 §1；`当前状态=不适用` 仅出现在 `检查结果=不适用` 的行；`已抓成功opcode`/`证据` 未新增；凡别名行 `备注` 均含“目标…”。
- 本报告中的 opcode 均标注源码位置或常量来源；未确认处已写明“未确认/未收录/未实抓”。未访问真实服务、玩家库、GM、数据库，未运行 git。
