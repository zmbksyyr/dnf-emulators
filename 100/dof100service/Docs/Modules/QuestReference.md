# 任务全生命周期对照：DNF100CN-Perfect 与 Serve100

**用途**：按“接取 → 进度 → 交付 → 下一段”定位负责的代码。根特城外 #6372 的关键区别是：**能选中剧情图、目标房清完、提交任务、领取下一任务、切换场景是五件事**。不要用一次结算、一个提示或一次任务列表刷新替代其余步骤。

参考版本：[REHomeGOD/DNF100CN-Perfect，846ba134](https://github.com/REHomeGOD/DNF100CN-Perfect/tree/846ba13426ea9344cb608b9df04b21247bc05442)。下文“参考”文件以 `02-开发源码/精灵的诗歌/src/FreshRoot/` 为根，行号固定于该提交；“本地”以 `Server/src/` 下 `G=Serve100.Game/`、`H=Serve100.Host/`、`R=Serve100.Infrastructure/Resources/`、`P=Serve100.Protocol/` 表示，按方法名查阅当前工作树，测试以 `Server/tests/Serve100.Tests/` 为根。C 表示请求，A 表示同号响应，N 表示通知。此文是源码及表数据对照，不是客户端实测、全任务兼容或已部署的证明。本地设计细节见 [任务模块索引](Quests.md)。

## 剧情副本通关与结算

入口见 `G/LocalStoryDungeonRules.cs`。剧情资格来自入场时冻结的迷宫和任务关联，交付后仍能核实本局。普通副本、教程、团本及带专属结算的玩法保留各自流程。

1. C37 加载、C39 击杀或物件移除共用房间与副本状态更新。独立战斗层按实际地图取演员。房间地图和别名分别匹配任务，同一局同格只计一次房间数。清房条件按本地 PVF 的难度、房间数及目标地图检查，进入末房前仍可折返。
2. 任务可以在计入目标房间后就绪。进入结算还要满足终点、场上目标和剧情条件。首领先死时，最后一个任务物件的持久回执记录通关时间及经验总数，结算同时复核死亡和物件回执。
3. `H/LocalDungeonCombatModule.TryScriptedSettlementAsync` 在 C37、C39、C33、C34、C46 后重查。优先使用本局有效 C117，缺失时按已提交的终点事实选择确认对象。单人已加载末房的提前评分仅在当前会话、角色、局、地图和死亡轮次一致时使用。C46 和任务完成标记都不能单独触发清场。
4. 排查时按同一个 RunId 对照死亡或物件回执、任务目标、结算 entry 和 result。回归入口见 `LocalDungeonSettlementTests.StoryCombat.cs`、`.StoryObjectives.cs`、`.PassiveHuntOrder.cs` 与 `.Weiyang.cs`。

## 本轮全库对照和实现范围

- [逐 ID 对照表](QuestReferenceDiff.tsv)与[差异摘要、复现命令](QuestReferenceDiff.md)由 `Tool/Compare-QuestReference.py` 生成。三份参考主目录按 ID 比较；逐字段比对使用 Perfect 的完整原文，不拿其余两库的扁平数据替代。本地与参考同号 2902 项，57 项有规则字段差异。#3553、#12469 的目标和 48 项职业奖励均按本机 PVF，不移植本机缺少的任务号或职业物品。
- **有序父子任务**：普通 C31、子步 C34、重接旧存档中的父任务时，`LocalQuestsRules.AttachNextStoryChild` 仅给双向绑定的 epic QuestClear/2 补首个未完成且可接的子步；需要物品的接取继续用原事务。放弃父任务只撤销仍在接的普通顺序子步，不清历史完成或奖励收据。不是无条件完成下一任务。
- **入图分配**：`LocalQuestCatalog.Entry.cs` 从本机任务目标和 `n_quest/autoacceptquest.etc` 建索引；`LocalDungeonEntryQuests.Apply` 在单人和队员入图扣费成功后、存盘前执行。151 个百分比经验通关任务按当前级升级所需经验计算，12 个地区日常按声明的副本集合计数；#7322 地下城的十选一任务只保留一个在接，按游戏日隔离领取凭据。预览不接取，接取不发奖。#6250 和九个地区委托按参考的章节进度判断补接窗口。
- **目标与交付**：猎杀目标 -2、-3 分别要求服务端精英/具名和首领证据，双目标独立计数；任务收集的难度是下限，非仅普通难度。交付自选物品沿用原始行号，不能不选或选不符合角色的行。补齐 #6392 自选、#8660 会面和 #8662 既有公告板位置。#8775 降临按 `AeternaStory.Pvf.cs`，在解锁的永恒大陆播放后用 C33 确认、港口交付，移动本身不完成。
- **独立任务迷宫**：对照 795 条参考任务号、地下城和首房组合，本地直接匹配由 692 到 770。新增 78 条依赖本地世界入口、任务条件与迷宫连接，不把入口解锁当成已接。尚未直接吻合的 25 条包含专用觉醒、对话和版本差异，不能按表强制跳转。普通地图与使命迷宫共用入口时保留普通路线；非战斗电影层可跟随主房清除，独立战斗层仍需自身清房凭据。
- **边界**：普通目录不含所有专项活动。#4740、#4742、#4744 涉及决斗场，#12443–12445 属于刃影活动区域猎杀（#12443 还引用本版本缺失的 #12461），#12463 为隐藏职业觉醒；没有绕过这些专用入口、伪造前置或补发奖励。回归入口：`LocalGameplayRulesTests.EntryQuests.cs`、`LocalGameplayRulesTests.OrderedStorySteps.cs`、`MainlineDungeonResourceTests.Standalone.cs` 和 `MainlineDungeonResourceTests.Continuation.cs`。资源、规则和模拟协议测试不代替自然游玩。

## 1. 任务数据和存档：区分规则、事实、客户端显示

| 参考数据 | 这版原始行数 / 用途 | 读取位置 |
| --- | --- | --- |
| `quest-catalog.json` | 2,926；其中主线 946、剧情 108、子任务 76、自动任务 151。职业、等级、前置、互斥等 | `QuestCatalog.cs:11–43` |
| `epic-quests-meta.json` | 猎杀 185、组合任务 32、子地图 17、通关条件 192、自动接取映射 19、随机日常组 1 | `EpicQuests.cs:11–52`、`QuestObjectives.cs:35–54` |
| `npc-quests.json`、`quest-collection-drops.json` | 634、396；NPC、材料及部分任务掉落规则 | `NpcQuests.cs:7–44`、`QuestCollectionDrops.cs:8–40` |
| `siroco-quest-layouts.json`、`epic-quest-layouts.json.gz` | 285、510；按任务号去重，剔除失效配对，修正部分同格地图，不能相加当作可玩数 | `SirocoQuestChain.cs:12–47` |
| `quest-rewards.json.gz`、`past-quests.json` | 2,899 个奖励定义、1,022 条历史任务规则 | `QuestRewards.cs:14–28,61–144`、`PastQuests.cs:9–63` |

- 参考的 `CharStore.cs:2451,2541–2617` 读取真实完成、已接列表；`GameServer.CompletionTickets.cs:8–11` 把提交后的角色同步回当前会话和角色列表。选角 `GameServer.cs:3387–3405` 补当前子步、去掉与真实完成重复的已接项、恢复指定已达标的子步；不把按显示资格过滤后的列表反写成存档。
- 本地 `R/LocalQuestCatalog.cs` 的 `Prepare/PrepareRows/Parse` 读 PVF 任务索引，普通任务、过去任务、完成券分开准备；普通目标保留资源哈希和不支持原因。`G/LocalGameplayProfile.cs::LocalActiveQuest` 与 `G/LocalQuests.cs::ValidateActive/IsCurrentDungeonCandidate` 对照定义、剩余计数和凭据。表里有名字、普通目录能解析、能投影、能完整通关分别验证，不能从参考 JSON 数量推算本地缺口。

## 2. 可见、可接、已接和已完成

1. **新接资格**：参考 `QuestCatalog.cs:105–171,192–260` 校验职业、转职/觉醒、正反目标、前置、互斥、问答、活动、故事簿及每日组。前置同组全部满足、组间任选完整一组。北方避难所职业分支、三觉入口、活动和超等级日常均有特例，不能普遍降级放行。
2. **已接展示**：`QuestCatalog.cs:67–103,315–354` 的有效完成包含少数隐藏剧情开关；有效已接排除已完成和无效子步。新接资格变化不应抹掉旧进度。N21 手册候选还要收纳有效已接，部分隐藏、系统和无名任务除外，否则客户端可能收到了 N561 却看不到任务。
3. **虚拟通行标记**：`QuestCatalog.cs:261–314` 从前置表反建后继图，生成 N342 时保护真实已接和该链尚未完成的后继，避免加速通行标记覆盖剧情；只影响发送，不写完成存档。例：12171 在接时不能虚报 12172 完成，12176/12177 同理。通行标记来源见 `QuestCatalog.DungeonGates.cs:45–84`。
4. **快照**：`Packets.cs:11156–11197` 的 N561 是条数及按 ID 排序的“任务号 + 剩余值”；`GameServer.cs:302–311` 的共用快照为 N561、压缩 N342、N703；N21 由调用处另发。N703 是账号故事簿章节，不是接下一任务通知。
5. **本地对照**：`G/LocalQuests.cs::AcceptanceIssue` 校验真实前置、回答值、互斥和子步；`H/LocalQuestsModule.cs::ProjectionPackets/NativeCleared/ProjectAsync` 将已接、可接及券候选合并，原生通道的顺序为 N561、N21、N342，`ProjectAsync` 还会发 N703；直接使用 `ProjectionPackets` 的调用点不是完整的 `ProjectAsync`。非原生分支用 N356。`G/LocalRaid.cs::EntryFlags` 等叠加部分频道显示位，不能当作真实完成资格。比较两边时看内容和触发点，不要仅为对齐顺序改包。

## 3. 接、放、回调与父子步

| 阶段 | 参考实现 | 本地对应及差异 |
| --- | --- | --- |
| C31 接取 | `GameServer.cs:3915–4013`：读取任务号，检查历史分支、状态和接取资格，补子步，保存后才 A31。新接通常再 N345、快照、N21；重复已接通常只 ACK。已完成请求失败，清理冲突并刷新。 | `P/LocalQuestsPackets.cs::ReadId`、`H/LocalQuestsModule.cs::Handler`、`G/LocalQuests.cs::Accept/LocalQuestsExecutor`。本地上限 20，依赖 `LocalQuestAcceptanceItems` 同步接取道具；区分完整刷新、仅 ACK 和抑制重复回调。 |
| C32 放弃 | `GameServer.cs:4015–4059`、`QuestObjectives.cs:201–243`：拒绝锁定任务和顺序父任务下的单独子步放弃；放弃顺序父任务时移除相关在接项及进度。8736 解除子任务在接但保留已挣得的进度；5654 收回借用道具。 | `G/LocalQuests.cs::Abandon` 对符合条件的顺序子步拒绝单独放弃，随父任务撤销其在接状态；其余有物品或专属规则的任务仍按原有约束。 |
| C33 确认 | `GameServer.cs:4061–4174` 分流 NPC、范围、事件、电影、专用玩法；一般完成确认读取已有证据及剩余值，客户端传入增量不直接代表击杀或通关。 | `P/LocalQuestsPackets.cs::ReadTrigger` 区分省略、显式触发和补零；`G/LocalQuests.cs::Trigger`、`G/LocalQuestAcceptReplay.cs` 负责进度与防重入。 |
| C34 交付 | `GameServer.cs:4176–4190` 读任务号和可选选择号，处理专用任务后走普通领取；见第 6 节。 | `P/LocalQuestsPackets.cs::ReadComplete` 与 `G/LocalQuests.cs::LocalQuestsExecutor` 有本地请求结构、倍率、尾值和收据检查；不能据参考的宽松长度认定某个短包有效。 |

**父子步不同于前后置链。** 参考 `EpicQuests.cs:52–140` 从组合任务表建立子到父映射。顺序型 subtype 2 只允许第一个未完成子步；接取、选角、子步提交后通过 `AddNextSteps` 补当前步。8736 是并行子步特例。普通运行时 `QuestClearReady` 检查所需子项全部完成；355 直接检查 2674，不改父子归属。父任务完成从在接移除其子项，不伪造其余分支已领奖。参考 GM 批量算法另有自己的判定，不是运行时判定。

- 仅部分子步可自动提交：`CharStore.QuestCompletion.cs:99–113` 处理匹配地图的子步及 3157/3425/3682 三个指定物件子步。`LevelStory.Pvf.cs:9`、`LevelStory.cs:105–143` 限定 13 个无独立交付 NPC 的已达标事件步，且父子均在接。`LevelStory.HuntResume.cs:9–38` 恢复指定猎杀步骤。`GameServer.StoryRequirements.cs:155–185` 的“续交主线”是城镇文字命令，不是副本按钮。
- 本地查 `G/LocalQuests.cs::RequireDungeonChildAcceptance/ApplyClearedRoomToNewChild/RequireCompletedDungeonTerminal/RequireCompletedTownTerminal`、`G/LocalQuestMixedDungeonParents.cs`、`G/LocalQuestTownHandInParent.cs`、`H/LocalQuestsModule.cs::AutoCompleteSatisfiedDeliveryChildren`。部分父任务可凭真实终步和前序收据共同领取，不能把普通相邻任务并为父子，也不能把一张图的清房记录借给下一张图。

## 4. 进度来源、自动接取和掉落

| 来源 | 参考文件和实际条件 | 本地检查点 |
| --- | --- | --- |
| 位置、会面 | `SirocoQuestChain.cs:104–131` 的地面范围左上含、右下不含；`LevelStory.cs:11–17` 的指定 NPC 范围有额外边距。`GameServer.SirocoQuestChain.cs:96–158` 可等实际移动后重检，已达标重复 C33 仅 ACK。`GameServer.NpcQuests.cs:17–182` 校验会话/位置特例，`NpcQuests.cs:29–53` 保存会面。 | `G/LocalQuestTownRange.cs`、`LocalQuestChildNpcRanges.cs`、`LocalQuestNpcVisibility.cs`、`H/LocalQuestsModule.cs::ArrivalProjection`。 |
| 入图自动接取 | `QuestObjectives.cs:103–132,267–328` 按任务声明的副本和最低难度、自动接表、艾肯日常、7322 日常组抽取；与入口消耗和疲劳一起保存。变更时 `GameServer.cs:5055–5062,5226–5228` 同步角色及 N561。 | `G/LocalDungeon.cs` 入场事务调用 `LocalDungeonEntryQuests.Apply`，`G/LocalDailyQuestRules.cs` 按日隔离，`H/LocalQuestsModule.Story.cs` 处理 C16 新接后的列表刷新。仅依据本机存在且有处理逻辑的定义；不将专项活动拍平成普通任务。 |
| 击杀、物件 | `GameServer.cs:5615–5641`、`EpicQuests.cs:162–235`、`QuestObjectives.cs:56–70`：按已接当前步、目标类别、图、最低难度、怪物及 Boss 身份计，最多三个剩余值各占 9 位；-2 指名单目标，-3 指 Boss。物件由 `GameServer.QuestObjects.cs:17–124` 验证。 | `G/LocalDungeonCombat.cs`、`LocalDungeonPassiveCombat.cs`、`LocalQuests.cs::AdvanceDungeon/Remaining`；按事件键去重，检查本地解析器接受的怪物代码，不照搬参考通配符。 |
| 收集、材料 | `QuestCollectionDrops.cs:24–89` 合并同物品总需求，物品 0 代表金币，锁定堆不用于交付但计入掉落上限。按目标匹配、概率、试验次数、持有上限入包；成功才 N14 和 N561。纯收集按缺项位图；收集兼会面是缺量加会面标志。 | `G/LocalQuestDrops.cs::Plan/ValidateReceipt`、`LocalDungeonPassiveQuestDrops.cs`、`R/LocalMainlineQuestDrops.cs`；区分任务入包、普通地面掉落、原生掉落开关。同次死亡不能发两份。 |
| 普通剧情战利品 | `GameServer.StoryDrops.cs:90–174,286 起` 按剧情地图、怪物等级/种类、难度、队伍等生成掉落；与定向任务收集分开。 | `G/LocalDungeonCombat.cs`、`R/LocalDungeonDropCatalog.cs`、`LocalIndependentDropCatalog.cs`；不要把道具允许列表当成掉率。 |
| 清房、通关、每日 | `GameServer.SirocoQuestChain.cs:42–92` 对照目标地图；`QuestObjectives.cs:10–33,138–198,245–265` 按通关、难度、每日上限、团本终局等记录，按疲劳日清理日常完成。 | `G/LocalQuests.cs::AdvanceDungeon` 分开处理 RoomCleared、DungeonCleared 和指定多房条件；`LocalDailyQuestRules.cs::Refresh/CompletionKey` 对支持项按游戏日分隔领取凭据。 |

参考剩余值总入口为 `CharStore.QuestCompletion.cs:12–70`，还分流称号、宠物、副职业、决斗、觉醒、活动、团本和专属物品。**剩余为零只代表可进入交付校验**，不代表已保存奖励。重复触发时优先比较任务是否已经达标，避免重复刷新导致剧情重入。

## 5. 剧情地下城：入口、房间、结算和“开始下个任务”

### 5.1 选择和运行

- **C15**：参考 `GameServer.cs:4391–4416`、`GameServer.StoryEntry.cs:121–137` 在适用城镇从当前角色重建快照和 N21，再 A15、N27。这里不是自动接取入口。
- **C16**：`GameServer.StoryEntry.cs:56–116` 检查世界入口、等级、人数、疲劳、难度、前置或在接。`SirocoQuestChain.cs:50–76` 按地下城索引，主路线优先于 Secondary，要求未完成、职业适用、已接或父任务在接且为可用子步。参考该方法没有客户端 hint 参数。本地 `G/LocalDungeon.cs` 把不在有效候选内的旧 hint 清零，`R/LocalMainlineDungeonCatalog.cs::Qualified/GateAllowed/Available/Get` 还要求资源身份和有效已接；hint 仅用于在合格任务间选择，不授权接取。关联到子步时，本地也要求子步已经合格在接。
- **起图和过门**：参考 `GameServer.cs:5089–5096,5208–5285` 选路线、N9、A16、人物资料、N28、N29、N36、N120；`SirocoQuestChain.cs:78–103` 的 N28 体偏移 7 为 maze、8/9 为 Boss 坐标。C45 另看 `GameServer.SirocoQuestChain.cs:161–271`、`StoryRouteDoors.Pvf.cs:722 起` 的坐标邻接、门和层；相同地图号不等于同一格。本地按 `R/LocalDungeonCatalog.cs::ParseDefinition/QuestConnections`、`G/LocalDungeon.cs::SelectEnterDifficulty`、`H/LocalDungeonFlow.cs` 检查。
- **终局**：参考 `GameServer.cs:5380–5385,5821–5833` 从载入或击杀检查房间。普通目标图保存 ready；`StoryFullClear.cs:12–34`、`GameServer.StoryScene.cs:16–87,132 起` 对指定路径另验全清、电影、终端角色移除或物件。普通剧情结算 `GameServer.StorySettlement.cs:58–126` 校验终点和当局证据，以本次入场去重记录通关、经验、翻牌；不是 C34。本地看 `G/LocalDungeonCombat.cs`、`LocalDungeonScriptTerminal.cs`、`LocalQuestCinematic.cs`、`LocalDungeonSettlement.cs`。

### 5.2 根特城外：同一入口，八张剧情图

参考 `StoryEntry.Pvf.cs:174`、`StoryRouteDoors.Pvf.cs:517`、`siroco-quest-layouts.json`、`past-quest-texts.json` 和 `quest-catalog.json`。世界入口 12，地下城 5107，Lv.90，单人。每段均按任务关联迷宫，不能把 5107 当作普通房间号或始终选 maze 0。

| 任务 | maze | 首房 | 目标 / Boss | 房数 |
| --- | ---: | ---: | ---: | ---: |
| 6371 紧急情况 | 0 | 35909 | 35916 | 8 |
| 6372 贵族与帝国的联盟 | 1 | 35917 | 35925 | 9 |
| 6373 执行计划 | 2 | 35926 | 35933 | 8 |
| 6374 前往发射塔 | 3 | 35934 | 35940 | 7 |
| 6375 浮出水面的主谋 | 4 | 35941 | 35948 | 8 |
| 6376 朋友与敌人 | 5 | 292101137 | 292101143 | 7 |
| 6377 昨日的同僚 | 6 | 35901 | 35908 | 8 |
| 6378 营救鹰眼杰克特 | 7 | 292101549 | 292101555 | 7 |

#6372 脚本为 `[episode] / [clear map]`，前置 6371，接取 NPC 58、完成 NPC -1，关联 6373。#6373 前置 6372、完成 NPC 336。它们是两个独立任务，不是 subtype 2 子步。#6372 首房坐标 (5,0)，目标 (0,1)。本地特殊点：#6376 的第二个整数 12008 是首房同行 APC，不是第二个通关目标；见 `R/LocalQuestCatalog.cs`、`R/LocalMainlineDungeonCatalog.cs::PrepareCore`、`G/LocalQuests.cs::RequireDungeonObjective`。实际八段资源和入口测试见 `MainlineDungeonResourceTests.cs::GhentStory`、`MainlineDungeonResourceTests.Ghent.cs::GhentEntry`。

### 5.3 参考库的回城和本地的自动续接是不同机制

- **已核实的参考行为**：`GameServer.cs:6457–6521` 的通用 C72 在必要时补结算/免费牌，预览只回 A72；确认回 A72 后进入 C42 返回流程。`GameServer.cs:6676–6716` 中可见 N23、N24、N1734、N345、任务快照、N21、N2，最后 A42。卢克、红玉、智慧等另有专门重试/续层路径，不能推及普通剧情。
- **没有找到的行为**：在参考该版本未见通用 C72 按 `[relation quest]` 自动交 #6372、自动接 #6373 或直接合成下一局 C16。关联字段、完成 NPC -1、N21 出现新任务、发出 N561/N342/N703 都不是后继已接凭据。C31 的顶层剧情接取不以“下一目标必须在旧房间内”为通用条件。
- **本地不能照搬 C42**：`G/LocalDungeonSettlement.cs::ExitAsync` 的普通选项分支和 `H/LocalDungeonSettlementModule.cs` 的 `ChoicePreview/ExitConfirmed/Exited` 分开处理预览、内层选择、外层确认；已有针对 `[1,1或2,1]` 后跟 `[1,3,1]` 的确认判定。后一次不能覆盖先前目的地。普通退场由 `H/LocalRevivalModule.cs::SendAsync` 发 N23/N24，重试/另选可以继续收到真实 C15/C16。看 `LocalDungeonSettlementTests.cs` 的后续选图用例。
- **本地独立策略**：`R/LocalQuestCatalog.cs::Parse` 只给顶层 epic/episode 清图任务、完成 NPC 为 -1 且有唯一有效关联任务号的行设置 `StorySuccessor`。根特八段中测试期望仅 6372→6373、6374→6375、6377→6378 有此标记。标记不等于无条件交付。
- **显示与提交分开**：`H/LocalQuestsModule.Story.cs::StoryRoutes` 包装 C15 和 C72。`RefreshStoryAsync` 在适用场景刷新 N561、N342、N703、N21，不改存档。`ContinueStoryAsync` 在已提交的选项 1 离场收到外层确认后，才核对原局、唯一任务连接、当前任务剩余 0、同局目标清房凭据、后继的前置/任务类型/同图和下一迷宫资格等；跳过需选择奖励、交材料等复杂情况。先预演资格，再调用普通交付和接取命令，**是先后两次提交，不是一笔原子操作**；不能把它写成参考已有的功能，也不应把服务端内部命令算作收到的客户端请求。
- **最小复核**：同一角色同一局按时间核对目标清房 → 6372 剩余 0 → C72 选择及退场状态 → 是否有真实 C34/C31 或内部交接结果 → 6372 领取收据及 6373 在接 → 真实 C15/C16 的新局。不要预设请求全部出现或固定顺序。若 C31 在旧图到达，检查 `G/LocalQuests.cs::LocalQuestsExecutor` 中顶层 epic、episode、`IsStandaloneDungeonOffer` 和 `IsSoldorosFollowup` 的区别。允许接下一段不代表能用旧图 35925 完成新图 35933。
- **回归范围**：`MainlineDungeonResourceTests.Continuation.cs::GhentContinuation` 模拟已提交离场，启用原生编解码，验证 `01 01 01` 后仍持有原任务、`01 03 01` 后交接、重复确认不再领奖、离场和 C15(0) 的任务通知顺序，以及 C16 携带旧任务号时仍按新任务入图。覆盖 6372→6373（首房 35926）、6374→6375（35941）、6377→6378（292101549）；6373 的交付 NPC 是 336，同样操作不交付。该用例不代表完整客户端自然点击、翻牌或连续通关实测。

## 6. 交付：领奖、一次性副作用和刷新

- 参考 `CharStore.QuestCompletion.cs:72–147` 核验共享任务记录、已接、未完成、角色、子步和剩余；专用地图/物件回调另行验证。`:149–234` 在拟提交状态中扣材料/金币、解析奖励、检查容量、移除在接、写完成和场景标志、挂下一子步；`:235–325` 清进度、更新装备槽、觉醒、技能、经验，并区分明确交付和自动子步。共享任务已由同账号其他角色完成时只同步，不再奖励。
- `QuestRewards.cs:61–144` 的百分比自动任务、主线经验倍率、职业筛选固定/可选道具和金币表都是参考实现的策略，不直接移植数值。`QuestCatalog.cs:594 起` 的 `NextStoryLevel` 只为满足条件的主线交付测算追赶等级，不负责接取下一任务。`GameServer.QuestRewards.cs:117–153` 先更新必要职业/技能状态，再 A34、钱包和道具变更、快照及 N21。
- 本地 `G/LocalQuests.cs::Rewards/Materials/MarkCompleted/LocalQuestsExecutor` 校验选择、已提交目标、来源局和领取收据，联领奖励保留父子两份记录。通过 `PrepareGameplayChangeAsync` 提交角色和资产；重放不能再加物品或经验。`H/LocalQuestsModule.cs::Handler` 在副本内使用 N37 等更新，避免无谓重建角色。验证满包、缺材料、失败重试和同一 C34 重放，不只检查成功 ACK。

## 7. 跳过、票券、故事簿与 GM

| 场景 | 参考项目 | 本地对应 / 边界 |
| --- | --- | --- |
| 过去任务 | `GameServer.cs:3150–3153`、`GameServer.PastQuests.cs:7–26`：城镇 Lv.17 起，C1422 预览、C1449 执行。`PastQuests.cs:35–91` 仅低于当前等级的适用任务树；避开阵营、问答、觉醒和冲突，完成后清理旧状态。 | `R/LocalQuestCatalog.Past.cs`、`G/LocalPastQuests.cs::Complete/CompleteThrough`。本地按存档答案校验，不能把 GM 包含当前等级的策略套给游戏按钮。 |
| 遗留任务道具 | `LevelStory.cs:19–71,77–103`：跳过时只补后续需要且应得未得的剧情代币/登船物，进城等还可按已完成来源、去向、现有持有量、当前需求补差额，不补普通经验金币。 | 对照 `G/LocalPastQuests.cs`、`LocalQuestAcceptanceItems.cs` 和 `LocalGmMainQuests.cs`。写完成标志不证明关键道具已给，须逐条核对来源。 |
| 完成券 | `CharStore.CompletionTickets.cs:6–63`、`GameServer.CompletionTickets.cs:32–60`：适用券校验槽位、绑定路线、扣券、更新完成/装备槽/觉醒和客户端投影。 | `R/LocalQuestCatalog.Tickets.cs`、`G/LocalQuestTickets.cs`、`LocalQuestTickets.Rules.cs` 和 `H/LocalQuestTicketModule.cs` 独立处理。券能处理不表示普通目标也支持。 |
| 故事簿 | `GameServer.StoryBooks.cs:64–101,114–132,135–251`：C507 action139 或 C44 由实际物品映射任务，消耗、解锁并直接接取；N703 另外汇总账号已完成章节。 | `R/LocalQuestCatalog.cs::StoryBookIds`、`P/LocalQuestsPackets.cs::StoryBooks`、`H/LocalQuestsModule.cs::StoryBooks` 是章节展示链；有展示不代表道具消费、接取也已验证。 |
| GM 单项 | `GmApplication.cs:615–735`、`CharStore.cs:2499–2539` 直接设/撤完成标记，非正常领奖；`CharStore.GmPanelProgress.cs:33–84` 的批量接取、标完成、标可交各有门槛。 | `G/LocalGmExecution.cs::LocalGmQuestRules` 可在 GM 接取事务中补齐一条完整适用前置链，旧已接也可重检；`Clear` 不补普通领奖凭据。`G/LocalGmQuestUncomplete.cs` 负责撤销。普通 C31 不应继承 GM 权限。 |
| GM 等级范围和副本前置 | `QuestCatalog.Gm.cs:32–139,149–224` 预览、按条件选分支、复算并保存；按等级标记不发普通奖励，部分专用状态另处理。`QuestCatalog.DungeonGates.cs:88–136` 是单独的副本前置清单，不扣门票或疲劳。 | `H/GmWebMainQuests.cs`、`G/LocalGmMainQuests.cs::Plan`、`LocalPastQuests.cs::CompleteForGm` 处理本地主线范围；不要把两库 GM 操作视为逐项等价。 |

## 8. 后续修复的查证入口

| 症状 | 参考提交（相对上述仓库） | 本地优先复核 |
| --- | --- | --- |
| 重登后像没接、已接但只给普通图 | `a1732eea` 已接投影、`90ab965c` 后继通行标记 | 比对真实 Active/Cleared、N561/N21/N342、世界入口和当前迷宫；`QuestCallbackReplayTests.cs`、`MainlineDungeonResourceTests.cs` |
| 多目标计数异常、剧情代币断链 | `0a37d864` 逐目标 9 位、`74e689f3` 地图/NPC/代币 | `QuestDungeonCompletionTests.Hunt.cs`、`MainlineQuestDropTests.cs`、`QuestNpcRangeResourceTests.cs` |
| 组队剧情少人或卡门 | `0b8ea4be` 共享路线、`b9f01b5c` 借用路线过门、`d4b3708a` 组队结算返回 | 分开验证队长选图、队员同步、个人进度；同行不等于所有人都取得任务奖励 |
| 故事簿物品可用但章节不亮 | `b93e2bc2` 物品接取、`44ac9c01` N703 | 分开验证消耗、任务已接、交付、同账号换角色和空列表清理 |
| GM 与玩家正常流程不同 | `5898f977` GM 已接清单 | `GmMainQuestTests.cs`、`LocalGmQuestUncompleteTests.cs`、`LocalGmHostTests.WebQuests.cs`；核实是否只改标志，是否缺实际前置或必要道具 |

**验证口径**：表或源码只能说明规则存在；定向测试证明所构造的状态；自然游戏还需看任务栏、入场首房、目标清除、交付一次、下一段入场和重登留存。报告结果时分开列出，不能以其中一种代替其余各项。
