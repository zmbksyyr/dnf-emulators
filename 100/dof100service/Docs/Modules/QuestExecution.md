# 任务执行链与四套源码对照

排查“已完成却没后续”先按一次入图的角色、局、地图和顺序号，依次核对目标余量、剧情终点、结算、任务交付、后继可接。任务手册显示余量为零，只能证明服务端投影了就绪状态。原文差异见[逐项清单说明](QuestReferenceDiff.md)，台湾版与本机的详细接口见[任务全生命周期](QuestReference.md)。

## 通用目录之外的任务（2026-12-29）

本次复核采用台湾 1.4 `f1a95c5e`（2026-12-29）。先查 `GameServer` 实际分派、目录加载和事件调用，再用本版 QST、装备、称号槽、ACT 与交付收据反查。运行 `Tool/Measure-QuestTriggers.ps1` 看到 `Unsupported` 时，先排除以下专用路径。下文原有行号仍对应各节注明的旧快照。

| 机制 | 入口与边界 |
| --- | --- |
| 直接检查已交付任务 | `LocalQuestCatalog` 校验 `clear multi quest` 的 direct check、目标集合和最低完成数。`LocalQuestsRules.Remaining` 读真实完成位，C33 不创建子任务，C34 重新检查。 |
| 宠物与材料 | `LocalQuestCatalog.Pet` 用 CRE 和 EQU 核对物种、等级、成宠和允许的后继。`LocalPetQuestRules` 在接取时绑定实例与序列，C19 换宠后刷新列表。C34 由 `PreparePetQuestAsync` 同一事务消费材料和变更原宠，进化收据按宠物保存，普通 NPC 步骤按角色保存。 |
| 希望与场景 | `LocalQuestCatalog.Hope` 绑定分区和 ACT 波次，`LocalOperationHope.AdvanceMission` 读取真实击杀。隐藏场景由主线的级联标志开启，往事跳过和旧档 N342 也从主线完成位计算。 |
| 大司祭 | C17 核对 NPC，`LocalWeddingTrial` 在普通单人入场绑定，C46 按本局首次通关推进，C34 校验交付。台湾单人试炼与原二人提示有差异，不建立婚姻关系。 |
| 称号簿 | `LocalTitleBookCatalog` 按有效槽位载入。检查 `LocalTitleDungeon`、道具与角色事件、历史标志、`LocalTitleQuestModule` 和 `LocalTitleSection`。末格达成后排队邮寄，满箱保留。已停发的上游和缺前置的历史槽不能据此当成可新接。 |

### 典藏单人对练补充核对

典藏 1.2 的 `GameServer.cs` 将普通聊天转给 `GameServer.SoloDuel.TrySoloLessonAsync`。台湾 1.4 仍有计数实现，未查到上述聊天调用。当前本服用 `LocalQuestsModule.SoloChat` 接收赫顿玛尔广场爱莎身边的普通聊天。退出队伍、完成教学后输入“爱莎指引”。普通课程从 QST 的目标、模式、隐藏条件和 NPC 筛出，称号从有效槽、奖励物品和达成条件识别。

| 关键词 | 条件 |
| --- | --- |
| 单挑、个人 | 45 级起，每轮实胜各记 1 次，累计 15 次。个人使用进阶场。 |
| 擂台、配合 | 45 级起，四轮全胜记 1 次，累计 10 次。配合另需连招。 |
| 独胜 | 35 级起，每轮实胜记 1 次，累计 5 次。 |
| 双胜 | 同场第 2、4 轮各记 1 次，累计 30 次。 |
| 助阵 | 连招并且四轮全胜记 1 次，累计 30 次。 |

普通课程按“单挑接取”“单挑挑战”“单挑请教”“单挑交付”的形式使用。称号直接输入“独胜挑战”等，进度和领取由称号簿管理。配合、助阵沿用典藏的单人规则，在同轮或相邻轮的 12 秒内报告两种已学主动技能。C38 仅记录连招。C39 按本局冻结的对手顺序结算，校验本人存活和击杀来源。回城和翻牌均不授予大会材料，不写真人段位，也不推进觉醒任务。

## 参考实现

台湾版采用 `DNF100CN-Perfect` 提交 `846ba134`（路线表 `StoryRoutes.json` 取自 `4e135012`），典藏版采用 `100CN典藏单机版-1.2修复源码.zip`，两者以下均从 `02-开发源码/精灵的诗歌/src/FreshRoot/` 查找。精灵版采用 `poemtry-of-elves` 提交 `55c2dfa` 下的 `src/FreshRoot/`。三套 100 版的常规运行入口都读已经整理的任务表，不能只看 QST 文本或某张目录表判断运行行为。以下行号对应这些快照。C 为请求，A 为应答，N 为通知。

### 台湾版主流程

| 环节 | 文件及调用关系 |
| --- | --- |
| 目录与接取 | `QuestCatalog.cs:18–34` 合并 `quest-catalog.json` 与职业扩展。`EpicQuests.cs:25–52` 读 `epic-quests-meta.json`。`GameServer.cs:3915–4012` 在 C31 走 `QuestCatalog.CanAccept`，校验角色、前置组和互斥。`QuestObjectives.cs:107` 另处理入图分配。 |
| 父子与城镇 | `EpicQuests.cs:52–110` 的 `ParentOf / NextStep / CanUseStep / AddNextSteps` 决定当前子步。`LevelStory.cs:107–126` 恢复或推进已有事件。C33 由 `GameServer.NpcQuests.cs:17–181` 复核首次会面的场景，范围交给 `SirocoQuestChain.cs:120`。C35/623 更新位置后可重查已收到的事件。 |
| 剧情与清房 | `GameServer.cs:4391、4418` 的 C15/16 → `GameServer.StoryEntry.cs` → `SirocoQuestChain.ForDungeon`。`Packets.cs:11998–12031` 按原摆位发 N29。C37/39 → `GameServer.SirocoQuestChain.cs:42–93`。普通目标数活敌，特殊终点由 `GameServer.StoryScene.cs:58–164` 验证本局退场、物件、电影或切层。 |
| 结算与交付 | `GameServer.cs:5821–5854、6109、6457、6555` 处理清关 N31、评分 C46、退出 C72/42。`GameServer.StorySettlement.cs:58–126` 保存本局结算。C34 → `GameServer.QuestRewards.cs:11` → `CharStore.QuestCompletion.cs:75、115` 提交材料、奖励和完成状态。 |
| 解锁 | `QuestCatalog.cs:281–354` 分离真实完成、资格和手册投影，限制临时通行位覆盖在接及关联后继。N561 表示已接和余量，N21 表示手册候选，N342 表示完成位。 |

### 典藏 1.2 与精灵版的差别

| 环节 | 典藏 1.2 | 精灵 |
| --- | --- | --- |
| 目录、前置与父子 | `QuestCatalog.cs:19、180、256` → `EpicQuests.cs:56–117`。`GameServer.cs:4075、4187` 处理接取和放弃。 | `QuestCatalog.cs:14、223–285` 的 `BuildMergedQuests / PrerequisitesMet / CanRequestStory`，C31 在 `GameServer.cs:3769–3852` 保存接取。`EpicQuests.cs:44–104` 按父子关系和子图核对。 |
| 城镇 | `GameServer.cs:4238、4371–4408` → `GameServer.NpcQuests.cs:80、200、241–266、314`，范围另见 `GameServer.SirocoQuestChain.cs:132–153`。 | `GameServer.cs:3900、4051–4076` → `GameServer.NpcQuests.cs:7–8` 和 `GameServer.SirocoQuestChain.cs:4`。NPC 会话条件较宽。 |
| 剧情、清房 | `GameServer.StoryEntry.cs:58–157`、`SirocoQuestChain.cs:60–106` 区分后续首领层。C37/39 → `GameServer.SirocoQuestChain.cs:49–93` 分别核对目标与终点。 | `GameServer.cs:4210–4221` → `SirocoQuestChain.cs:94`。`Packets.StoryCast.cs:15–48` 保留演员。`GameServer.cs:4553–4562、4607–4621、4833–4854` 分开处理空房、演员和子图。特殊终点见 `GameServer.StoryQuestObjects.cs:191`。 |
| 结算、交付与解锁 | `GameServer.cs:6373–6414、6734、7090、7187` → `GameServer.StorySettlement.cs:70、106`。C34 经 `GameServer.cs:4351`、`CharStore.QuestCompletion.cs:117`，由 `GameServer.QuestRewards.cs:141–143` 刷新快照和后继。 | `GameServer.cs:5040、5226、5279` 处理评分和退出。C34 自 `3947` 分流，`GameServer.QuestSettlement.cs:14–67` 在子步或 NPC 交付时先撤旧目标再应答，`QuestCatalog.GuidanceOffers` 刷新引导。 |

### 115 自修版的资源规则

`DNF115自修版-完整源码-20261226.zip` 下以 `src/DNF115CN.Game/DNF115CN/Game/Protocol/` 为根。

1. `PvfQuestChain.cs:291、716、961–1046` 从 `QuestRecords` 取结构化任务段，经 `PvfQuestObjectives.Read` 解析。`Handlers/Cn115AcceptQuestHandler.cs:62–100` 校验前置、分支、互斥，写初始余量。`PvfQuestChain.Handoff` 读取关联或反向前置，只返回唯一合格后继，和 100 版有序子步分别处理。
2. `Handlers/Cn115QuestProgressHandler.cs:20`、`Cn115QuestRuntime.cs:216、326` 区分位置、交互、材料与电影。`PvfTownQuestContext.cs:50–64` 提供场景与 NPC 查询。`PvfAdventureBuilder.cs:560、632、4261–4332` 解析迷宫和结尾销毁，递归展开演员组，区分按怪物代码和按摆位引用。
3. `Cn115QuestAdventure.cs:5844–5889、6802–6831` 分开处理清房、结算和电影结束。`src/DNF115CN.Game/Cn110AdventureCompletion.cs:11–36` 再核对终点、回层及清关信号。C1417 可记录电影结束及尝试换图，单独收到电影号不能证明通关。
4. `Handlers/Cn115QuestFinishHandler.cs:68–74、226–293` 处理重复请求、交付、后继和城镇入口刷新。可借用判断顺序，115 的报文宽度、职业资源、等级衔接和存储接口需要独立对照。

## 本机共用入口与专用处理

下表从 `Server/src/` 查找。`R` 为 `Serve100.Infrastructure/Resources`，`G` 为 `Serve100.Game`，`H` 为 `Serve100.Host`。

| 场景 | 本机查证顺序 | 保留的边界 |
| --- | --- | --- |
| 接取与子步 | `R/LocalQuestCatalog.PrepareRows / Parse` → `G/LocalQuestsRules.AcceptanceIssue / Accept / AttachNextStoryChild`，后者在 `LocalQuests.cs`。前置组内全满足，组间任选。 | 普通有序子步核对父子双向声明，携带接取物品的子步走原事务。入图分配看 `LocalDungeonEntryQuests`，问答、职业、希洛克试炼和每日重置各有规则。 |
| 城镇回调 | `H/LocalQuestsModule.ArrivalProjection / NearbyHandIn` → `G/LocalQuestsRules.Trigger`。`LocalQuestTownRange` 处理范围，`LocalQuestTownHandInParent` 校验联合交付的前步凭据。 | 任务指定 NPC、实际城镇区域和当前阶段的近身判定分开核对。通信器、决斗训练、觉醒和副本会面保留各自的触发来源。 |
| 选图与剧情 | `H/LocalQuestsModule.Story.cs` → `R/LocalDungeonCatalog` → `G/LocalQuestRoute`。`LocalDungeonCinematicDestroy.Prepare / ValidateQuest` 校验本局演员、电影、任务及资源。 | 只写目标地图的独立支线还需匹配本局迷宫和实际目标图。换层看 `LocalStoryBossLayer`、`LocalDungeonStoryScene`。专用玩法和普通剧情分别核实。 |
| 清场与结算 | `G/LocalStoryDungeonRules.Record / Advance / CanFinish` → `LocalQuestsRules.AdvanceDungeon`，`H/LocalDungeonCombatModule.TryScriptedSettlementAsync` 汇合加载、退场、评分等事件。 | 按本局复核实际击杀、无奖励退场和物件凭据。目标已达、末房已清、已发 N31、已收 C46 和已发 N34/35 分开查。 |
| 交付与解锁 | `G/LocalQuestsExecutor.ExecuteAsync` 校验交付、扣材、发奖并写收据。`H/LocalQuestsModule.ProjectionPackets / NativeCleared` 输出手册。`ContinueStoryAsync` 预演同一入口的唯一后继。 | `LocalRaid.EntryFlags`、`LocalQuestDuelTraining.LobbyFlags` 只影响对应显示或准入。排查时同时查真实完成位。不能从显示位生成奖励或为多分支代选后继。 |

## 台湾版底座和本机运行边界

`Tool/Import-StoryRoutes.py` 在开发时读取台湾版 `epic-quest-layouts.json.gz`、`siroco-quest-layouts.json`、`epic-quest-rooms.json.gz`、`extended-quest-rooms.json` 和 `StoryBoss.cs`。按 `Packets.ExtendedRooms.cs` 的顺序合并摆位。生成的 `StoryRoutes.json` 随 Infrastructure 编译，服务端运行时无需访问同步盘。该表参与迷宫缓存键。更新参考版本后应重新生成并审阅差异。

- `StoryRouteTable` 按任务连接、副本、起始图和参考表声明的迷宫号选路线。基础图与层必须同格。摆位按原行校验怪物模板、类型和数量。服内实际演员编号由本局分配。仅给核对一致的非阻塞友方设置原生友方队伍，不能从“非阻塞”直接推断阵营。
- `LocalDungeonCinematicBindings` 查本版 MAP 的基本动作、ACT 的触发器与电影，以及 CMT 同一段行为里的演员和销毁指令。转层还要看怪物 MOB 的 `[die cinematic]`，按电影声明的地图筛选。按生成行引用和按模板引用分别处理。模板只能在目标唯一时解析，坐标锚点不得当成怪物。直接由 ACT 执行的退场记录动作目标和资源摘要，等待客户端对该演员的实际回报。
- `LocalDungeonCinematicBindings.Stages.cs` 检查转层条件和最终摆位。普通布景、重复目标图和独立战斗层分别处理。独立层在 C37 后拥有自己的生成位。若 C45 先于触发者的 C39 到达，本局保留请求，所需演员全部提交后再发转层。基础房清理不会替代终点退场。6032 借用同图终点已有的演员，12401 的两个同模板敌人各有自己的生成位。投影与参考表的 AIC 代码及其顺序也须相符。
- 同一格连续换三、四层时，`BindStageChain` 按路线表的完整顺序把各层接在一起。每层由自己的开场电影切到下一层，只有末层保留阻塞演员、任务目标和出口，前面的层不清房也不结算。涉及 3265、3452、7911、7962、7979、12137、12139。对应台湾版 `SirocoQuestChain.NextLayer`。剧情没走完就离开该格，再进来会整格重建并从第一段电影重播。3600 的三张图没有任何换层脚本，客户端不会请求换层，保持按首图清房。
- C39 可能早于 C37。`LocalDungeonCombatModule` 在房间加载期间收到本层演员的首次死亡时先存下，不应答也不记功，C37 入库后按收到的顺序处理。对应台湾版 `StoryDummy.cs`。原先会当成无效死亡丢掉，首领已经消失，任务和结算都不会再来。
- `LocalQuestRoute` 共用地图、迷宫任务连接和电影资格。只有地图条件的独立支线，无须伪造目的副本。已接任务、当前步骤、本局地图和固化资源仍要吻合。脚本移除不发普通击杀奖励，晚到的友方清理不改变结算。
- `LocalQuestHuntTarget` 将猎杀的四列和五列目标拆为副本、最低难度、目标码、目标种类和数量。击杀、被动物件、剩余阻塞和交付凭据复用该解释。指定怪物与通配计数对关门的影响不同。城镇材料会面按任务声明的 NPC、所在区域、步骤和实际物品判断。

## 按同一机制做回归

以下命令从仓库根目录运行。用 PowerShell 7.5 及以上版本。第一行用于升级台湾版底座，`$freshRoot` 指向该版本的 FreshRoot 目录。先记录当前成品，再检查新构建。

```powershell
py -3 Tool/Import-StoryRoutes.py $freshRoot
pwsh -NoProfile -File Tool/Measure-QuestTriggers.ps1 -Output Work/quest-before
dotnet build Server/tests/Serve100.Tests/Serve100.Tests.csproj -c Release --no-restore -p:DebugType=none -m:1
pwsh -NoProfile -File Tool/Measure-QuestTriggers.ps1 -Bin Server/artifacts/bin/Serve100.Tests/release -Baseline Work/quest-before -Output Work/quest-after
py -3 Tool/Measure-QuestBranches.py -Evidence Work/quest-after -Output Work/quest-branches -Baseline HEAD
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --suite full --evidence-root dist/Server/Data/Pvf --case 'Story target layers' --case 'Dungeon cinematic actual PVF all' --case 'Story navigation keeps' --case 'Story boss deaths reuse'
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --suite full --evidence-root dist/Server/Data/Pvf --case 'Story reports 12430' --case 'Story cinematic terminals' --case 'Sky Castle 12308' --case 'Quest12308' --case 'First-awakening 7123' --case 'Mainline hunt' --case 'Mainline events and quest drops' --case 'Dungeon 3455 boss' --case 'Dungeon 3425 credits'
```

先看 `room-changes.json` 的逐格增减，再从 `groups.csv` 按机制追 `issues.csv`、`quests.csv` 和 `rooms.csv`。检查旧层是否丢失、终点是否仍未阻塞、资格是否仍被拒绝。资源表里有演员而服务端投影为空时，逐类核对是否属于纯布景、共享摆位、独立战斗或专用玩法。禁止依据静态告警自动清房。测试需验证玩家操作产生的事件、顺序、重放与后继，静态结果无法说明客户端是否播放。

检查 `room-changes.json` 中的 `LostBindings`。工具会逐格比较已有电影绑定、演员位置与模板、同伴，避免总数掩盖回退。`rooms.csv` 中 `SourceDeaths` 为切换前需要的生成行。`BoundMovieSlots` 的电影号为 0 时，查看对应 ACT 直接退场目标。特判扫描的 `current.csv` 可以按文件、行号和任务或地图编号筛查。`summary.json` 的行数按文件与物理行去重，语义相同的多行、校验和必要的专用脚本都可能命中。间接常量和复杂运算可能未命中。

**缺失父任务的旧子步。** 台湾版 `QuestCatalog.cs:195–197`、典藏 1.2 同文件 204–206、精灵 `QuestCatalog.cs:163–165` 均把旧卢克子步与可接任务区分开。3879、3880 声明的父任务 3878 未入索引，当前 3881 直接以前置 3877 开放。旧副本脚本留有 70564，不能由此推导一条新任务链。审计保留原始行和缺父证据，在 `orphan-subquests.csv` 单列。只有缺父的 sub 被排除在有效清图分母之外。其他缺前置仍须核实。

## 两个可复查的判断

**城镇材料会面。** 台湾版 `GameServer.NpcQuests.cs:47–127` 和典藏版同文件按区域判断首次会面。本机从 `[seek n meet npc]` 的 `[int data]` 末项取目标 NPC。当前数据中 27 项受支持，24 项是无副本的剧情主任务或子步，另有副本 3634、3688 和觉醒 6420。C33 在异地只回显。多种材料齐全时，在当前场景走近目标也可记录会面。3680 在西海岸可对应多个阶段，3763 在区域 14/0 找 NPC 79。两者的交付 NPC 字段均为 -1，目标 NPC 仍然存在。扣材、发奖和后继仍由交付事务处理。

**呼啸峡谷 12430。** 100 版 QST 仅指定目标 400004001。台湾和典藏的 `extended-quest-rooms.json` 都保留 13 个摆位，`StoryBoss.cs` 分别在第 88、99 行标明 15002 清理的 413–421 无奖励。现场 C39 清到最后一个这类演员时已发就绪，随后终点 411（75099）的 C39 被旧版任务与副本匹配拒绝。应检查当前地图、迷宫关联和终点凭据。精灵版对应房表缺此图，空首领房规则不能用来推断该图已结束。

在仓库根目录用已生成的测试程序集复核城镇材料路径。用例覆盖 24 个资源地点、两组多材料子步、异地回调、缺材料和交付重放。实际客户端界面需结合会话日志确认。

```powershell
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --suite full --evidence-root dist/Server/Data/Pvf --case 'Story reports town material NPCs' --case 'Story reports 3173' --case 'Story reports 3193' --case 'Story reports early quests' --case 'Slough parent3729'
```
