# Agent-02 第一轮静态分诊报告（shard-03 / shard-04）

- 任务：`task-2`（shard-03、shard-04 第一轮静态分诊）
- 负责人：`agent-02`
- 日期：2026-12-15
- 范围：`Scan/shards/shard-03.csv`（97 行）、`Scan/shards/shard-04.csv`（97 行）
- 方法：只读阅读 `S9A1/Server/src`、`devtools-x/ref/Server100`、`参考源码/精灵之诗-poemtry-of-elves`、`参考源码/115CN服务端源码` 与 `Scan` 既有材料；未启动/操作游戏、成品服、GM、数据库，未做网络抓包，未运行任何 git 命令。
- 结论边界：本报告中的 opcode 均来自源码路由/协议常量（已注明文件），**不是实抓结论**；`生产运行时命中` 沿用总账，本轮未重新验证。`检查结果=静态核对` 不等于“通过”，全部行 `当前状态` 维持 `待抓`（仅明确 `不适用` 的行改为 `不适用`）。

## 1. 状态计数

| 分片 | 行数 | owner | 领取状态 | 静态核对 | 别名-待合并 | 新增-待归类 | 不适用 | 当前状态=待抓 | 当前状态=不适用 |
|---|---:|---|---|---:|---:|---:|---:|---:|---:|
| shard-03 | 97 | agent-02 | 已完成 | 48 | 26 | 7 | 16 | 81 | 16 |
| shard-04 | 97 | agent-02 | 已完成 | 50 | 25 | 2 | 20 | 77 | 20 |

- 无 `通过`、`部分通过`、`已有成功样本` 标记；`已抓成功opcode` 列全部留空（本轮无新增实抓）。
- `证据` 列未填（无本轮证据目录）。

## 2. 已有成功样本对照（复用 lead 提供的 `devtools-x/work/successful-protocols-20261215.json`）

用 S9A1 路由/协议源码把现有 9 个成功 opcode 对回功能，供后续补抓复用。**仅记录为“可复用线索”，未据此把分片行改为已有成功样本。**

| opcode | S9A1 请求语义（来源） | 证据标签 | 对应功能键（总账） | 与本分片关系 |
|---:|---|---|---|---|
| 18 | C18 丢弃 `LocalInventoryDiscardPackets.Read`；活动副本空消耗也复用 C18（`LocalCommerceModule.cs` 的 opcodes 列表、`LocalFateModule.cs`） | prod-scan2-discard2 | `inventorydiscard`（shard-04 row 95）；活动分支属 `fate` | **shard-04 `inventorydiscard` 有可复用样本**，须核对确为丢弃分支 |
| 19 | C19 移动 `RequestParser.Move` / `LocalAssetsModule` / `LocalSpecialAssetsModule`（`LocalSpecialAssetsModule.cs` 包裹 C19） | prod-scan2-current3 | `move`、`specialasset`、`inventorymove`（shard-04 row 46 别名指向 move） | **shard-03 `specialasset` 有相关样本**，但样本是否为特殊资产/头像分支未确认 |
| 22 | C22 出售 `LocalCommercePackets.ReadSale`（`LocalCommerceModule.cs`） | prod-scan2-sale2 | `commerce` / `sale` | 非本分片主项 |
| 23 | C23 自动修理/装备修理 `LocalAutomaticRepairModule`（7 字节全修请求）与 `LocalEquipmentRepairPackets.Read` | prod-scan2-repair2 | `automaticrepair`（已验证）、`character` 的自动修理分支 | **shard-03 `character` 含此分支**；整体 CharacterService 仍未实抓 |
| 26 | C26 拆解 `LocalCommercePackets.ReadDisassembly`（`LocalCommerceModule.cs`） | prod-session-route40 | `disassembly` / 拆解相关 | 非本分片主项 |
| 31 | C31 任务接受 `LocalEntryPackets.QuestAcceptOpcode`（`LocalEntryModule.cs`） | prod-scan2-questaccept | `quest`（已验证） | 非本分片主项 |
| 32 | C32 任务操作（`LocalQuestsModule.cs` 32/33/34） | prod-scan2-quest32 | `quest` | 非本分片主项 |
| 34 | C34 任务操作（`LocalQuestsModule.cs`） | prod-scan2-quest | `quest` | 非本分片主项 |
| 95 | C95 邮件读取/领取 `LocalCommercePackets.ReadMail(body,false)`（`LocalCommerceModule.cs`；C134 为 `ReadMail(true)`） | prod-scan2-mailclaim | `mail` / `mailbox` | 与本分片 `mailboxalarm`/`gmmail` 相邻，非主功能 |

> 结论：两个分片中**直接可复用既有样本的只有** `inventorydiscard`(18)、`specialasset`(19，部分)、`character`(23，自动修理分支，部分)，以及别名行 `inventorymove`(19)。其余 19 个 top/Module 项均无对应成功样本；`party`/`partycreate`/`partyleave`、`hpmprecovery`(C897) 也无成功样本。

## 3. shard-03 逐项：top 10 + 全部 Module/Handler/Service（row 1-11）

| 功能键 | 类别 / 来源（代表文件） | 源码路由 / opcode | 建议前置状态 | 建议抓包方式 | 是否已有成功样本 | 风险 / 阻塞 |
|---|---|---|---|---|---|---|
| `ancientheroluckybox` | Module；S9A1 `LocalAncientHeroLuckyBoxModule.cs`（C1829 开启 / C1830 动画完成 / C1715 探针→N1987 宝物能量，`LocalAncientHeroLuckyBoxModule.cs:11-14,40-46,83`） | C1829、C1830、C1715；N1987 | 赛丽亚房间；背包有圣者遗物箱；PVF 奖池/`LocalPvfAncientHeroLuckyBoxCatalog` 就绪；账号宝物能量可写 | 被动抓包（真实客户端开箱 UI）为主；relay 需构造 `ReadOpen` 请求并固定 PVF 奖池 | 无 | 依赖 PVF 奖池与账号状态；错误分支（0x0002/0x0007 等）不算成功；开箱后还会推 0/13、0/14、0/1987，需按包序识别 |
| `avatardye` | Module；S9A1 `LocalAvatarDyeModule.cs`（C490，`LocalAvatarDyePackets.Read`） | C490；响应 1/490 + 0/13 背包 + 0/13 头像栏 | 特殊资产栏有目标头像；背包有染色道具；角色已选角进城 | 被动抓包（头像染色 UI）；或 relay 构造 `Read` 请求 | 无 | 需要对应头像与染料；回包顺序敏感（先 ACK 后替换 bag，`LocalAvatarDyeModule.cs:36-38`） |
| `dungeondrop` | Module；S9A1 `LocalDungeonDropsModule.cs`（C43 地面拾取，`ReadPickup`，支持 20/24B） | C43；响应 1/43 + 0/39 + 0/14 + 0/13 | 副本内、地面有可拾取物；角色/队伍状态正常 | 被动抓包（副本内拾取）或 GM/副本脚本造掉落；relay 需固定副本掉落种子 | 无 | 依赖副本内状态与掉落；0/39 为增量地面反馈，不能重放绝对快照（源码注释） |
| `fate` | Module；S9A1 `LocalFateModule.cs`（Destiny2 活动副本；拦截 C1918/1919/1894/1895/1896/681/18 及 C15/16/37/45/40/41/42/72/43/39，`LocalFateModule.cs:10,65-66,142-191`） | C1918/1919/1894/1895/1896/681/18 + 通用副本 C15/16/37/45/40/41/42/72/132/43/39 | 命运活动目录/副本开启；角色等级与活动资格；任务/入场前置（由 `LocalFateCatalog` 决定）；建议先备份存档 | 被动抓包为主（活动流程长、状态机多）；按阶段用 relay 分步探针（授权→节点→结果→装备/商店/阵营→退场） | 无 | 状态机复杂、跨 C15/16/37/45/40/41/42 多路由；C18 与普通丢弃共号；C1896 无匹配 ACK（源码注释），不可伪造成功包 |
| `levelticket` | Module；S9A1 `LocalLevelTicketModule.cs`（C410，`LocalLevelTicketPackets.Opcode`） | C410；响应 1/410 + 任务投影（0/356 等） | 背包有等级券；角色符合使用资格；任务/等级状态可写 | 被动抓包（使用等级券 UI）；relay 构造 `Read` 请求 | 无 | 依赖等级券与任务投影；`LocalQuestsModule.ProjectionPackets` 参与回包，需核对任务状态 |
| `nativefinished` | Module；S9A1 `NativeFinishedModule.cs`（NativeGameCodec 首发补包；包裹 C4/8/63/120/143；固定回包 C2/433/637/1499/1873；AfterBootstrap 32 包与 AfterSelect 推送，`NativeFinishedModule.cs:51-72`、`NativeFinishedTemplates.cs`） | C2/4/8/63/120/143/433/637/1499/1873；N13、N108、N1370、N1280、N1434 等 | `Server:NativeGameCodec=true`；首登模式（`SERVE100_NATIVE_FIRST_LOGIN_MODE` 非 0）；新角色/首次登录会话 | 被动抓包（真实客户端首发登录全过程）；不建议 relay 硬拼首发补包序列 | 无（运行时命中=未观察） | 依赖首登会话与原生编码开关；`FixedReplies`/`AfterBootstrap` 字节来自成品服抓包模板，需核对与当前客户端版本匹配；关闭 NativeGameCodec 时路由原样返回 |
| `premium` | Module；S9A1 `LocalPremiumModule.cs`（无独立 C2S；包裹全部 C2S，按契约到期推送 0/66，`LocalPremiumModule.cs:11-47`；类型：征服者/技能大师/水晶/成长契约） | 无独立 C2S；N66 | 角色已选角且处于可投影阶段；账号持有至少一种高级契约（`LocalPremiumCatalog`）；C4 选角或后续任意 C2S 触发 | 被动抓包：登录/选角后任意操作；先用 GM/点券购买造出契约，再观察 N66 | 无 | 无独立请求，仅能由状态变化触发；契约到期/续期与竞技场(duel)模式会改变推送值，需记录前置 |
| `specialasset` | Module；S9A1 `LocalSpecialAssetsModule.cs`（包裹 C19 移动，并参与 C143/120 投影，`LocalSpecialAssetsModule.cs:8-14`） | C19（移动）；C143/120 投影；N13/14 包 | 角色已选角进城；背包/特殊资产栏有可移动物（头像/宠物/装备等）；目标槽位可用 | 被动抓包（移动头像/宠物到相应栏位）；relay 复用 C19 `Move` 请求并核对内存/落库 | **部分相关**：C19 已有成功样本（prod-scan2-current3），但样本是否为特殊资产/头像分支未确认 | C19 与普通装备移动共号；特殊资产分支需用头像/宠物道具单独验证；143/120 投影未实抓 |
| `companionprojection` | Handler；refServer100 `GameHandler.CompanionProjection.cs`（副本内伙伴投影，S2C 32577=0x7F41，`CompanionPackets.cs:13`） | S2C 32577；进入副本/房间时投影，离开/切换清空 | 需要在副本中且启用伙伴计划（ref `run.Companions`，`Tutorial=false`）；依赖 `NativeCompanionEvidence` 原生内存读取 | 静态阶段不建议抓；若成品服确有伙伴系统，用真实客户端副本内被动抓包 | 无（S9A1 无此实现） | **别名→`companion`**。S9A1 的 `Companion` 仅副本 NPC 同伴字段（`LocalDungeonCompanion`），不是玩家伙伴系统；ref 独有，需先确认成品服是否支持伙伴 |
| `antonraid` | Service；refServer100 `AntonRaidService.cs` + 精灵 `AntonRaid.cs`；同族 `GameHandler.Anton.cs`/`AntonContract.cs` | C650-662（命令）；N569-588（通知）；含 570/571/572/574/575/577/578/579/581/583/584/585/587/588 | 需在 Raid 频道；角色教程完成；安徒恩入场券/周清计数；建议 GM/存档准备 | 先确认成品服是否装载 Anton；若支持，真实客户端进团本被动抓包，按阶段验证 656 建团/658 开始/651 过场/开卡等 | 无（S9A1 无 Anton；成品服运行时有 `AntonRaid` 迹象但本轮未验证） | **别名→`anton`**。协议为 ref 原生 100 转写（非 A21 宽度），不能拿旧版编号直接套；成品服支持性未确认，是 README 优先项 |
| `character` | Service；refServer100 `CharacterService.cs`（角色管理：列表/创建/装备/背包/伙伴/邮箱等）；S9A1 对应 `LocalCharacterServices`（角色服务权益：自动修理/HPMP/七倍 buff） | S9A1：C23 自动修理、C897 角色服务快照/1-897；ref 侧为角色创建/列表/改名/装备/背包等多路由聚合 | 自动修理：装备有耐久损耗且持有契约/服务；快照：角色进城后任意 C2S | 自动修理分支可复用现有 C23 样本与真实客户端；快照走被动抓包；不建议按“CharacterService”整键抓包 | **部分相关**：C23 自动修理有成功样本（prod-scan2-repair2，对应 `automaticrepair` 已验证）；897 快照无样本 | **总账合并口径问题**：ref `CharacterService.cs` 与 S9A1 `LocalCharacterServices` 是不同概念被同名合并；建议拆分或改名（见 new-features 报告）。S9A1 侧工作量大但分散在 entry/assets/character 子模块 |

## 4. shard-04 逐项：top 10 + 全部 Module/Handler/Service（row 1-11）

| 功能键 | 类别 / 来源（代表文件） | 源码路由 / opcode | 建议前置状态 | 建议抓包方式 | 是否已有成功样本 | 风险 / 阻塞 |
|---|---|---|---|---|---|---|
| `arcade` | Module；S9A1 `LocalArcadeModule.cs`（C50 创建 / C52 座位 / C1279 回合，`LocalArcadePackets.cs:15-16`；S2C 41/42/43） | C50、C52、C1279；N41/42/43 | 角色符合街机/竞技场资格；处于对应频道/城镇；匹配可创建房间 | 被动抓包（街机/竞技场 UI 建房、入座、结算）；C1279/C52 无确认 ACK 消费者，以 N41/42/43 驱动 | 无 | 依赖模式与频道资格；回包主要是房间通知，opcode 成功判定要看通知结构；需核对本地 100 客户端街机入口是否可达 |
| `battlepass` | Module；S9A1 `LocalBattlePassModule.cs`（C1767 任务 / C1768 领取 / C1772 社交，`LocalBattlePassModule.cs:15-17`；推送 0/1850-1852） | C1767、C1768、C1772；N1767/1850/1851/1852 | 战令周期/排期激活（`LocalBattlePassSchedule`）；任务与奖励目录就绪；角色已选角/进城 | 被动抓包（战令 UI 查看任务、领取）；relay 需先有可领取任务进度 | 无 | 依赖排期与任务进度；每日/每周周期切换会刷新任务（`RefreshMissions`）；C1772 社交在本服固定空状态（源码注释） |
| `dungeonsettlement` | Module；S9A1 `LocalDungeonSettlementModule.cs`（C117 首领/对象确认、C46 战绩、C69 卡卷、C70 卡布局、C71 选卡、C72 退出、C1645 过场；`LocalDungeonSettlementModule.cs:14-16,95-107`） | C117、C46、C69、C70、C71、C72、C1645；S2C 115/31/14/13/1771 | 副本通关/首领房结算阶段；`run.Phase=Ready`；卡牌奖励计划已生成 | 被动抓包（通关后结算全流程，重点 C71 免费/付费卡与 C72 退出）；relay 需构造完整通关状态 | 无 | 结算依赖副本内状态与卡牌计划；C71 有免费/付费两分支；C72 在锦标赛/OCULUS 退出时有特判；C117 末尾两字节为 0，需 BodyProbe（`NativeFinishedModule.cs:70-71`） |
| `fatebox` | Module；S9A1 `LocalFateBoxModule.cs`（C160 开启命运箱；仅识别命运活动/奖励箱来源，否则转交原路由，`LocalFateBoxModule.cs:11-17,51-66`） | C160；N160 + 0/13 | 背包有命运活动箱/奖励箱；处于命运活动状态（`LocalFateBoxReplay`/目录命中） | 被动抓包（活动开箱 UI）；relay 构造 `Read` 并核对来源模板归属 | 无 | 来源判定严格：普通礼盒同样走 C160，但会转交原处理器；需先确认 sourceTemplate 属于 FateBox 目录 |
| `lottery` | Module；S9A1 `LocalLotteryModule.cs`（C27 开启抽奖箱，`LocalLotteryModule.cs:10`） | C27；1/27 + 0/13 | 背包有抽奖来源道具；奖励为普通装备/武器（源码要求 `Kind is Weapon or Equipment` 且 `Location=0`） | 被动抓包（抽奖 UI）；relay 构造 `Read`（SourceSlot/DoubleReward） | 无 | 奖励类型受限；重放返回失败但带权威背包，不能重复成功；需核对 PVF 抽奖表 |
| `qualitybox` | Module；S9A1 `LocalQualityBoxModule.cs`（C81 普通 / C1733 神话 / C1826 单属性神话，`LocalQualityBoxPackets.cs:5-8`） | C81、C1733、C1826 | 背包有对应品质箱；PVF 品质箱目录就绪 | 被动抓包（开箱 UI，三种箱各一次）；relay 分别构造三种请求 | 无 | 三套 opcode/解析分支不同（`ReadMythologySingle`/`ReadMythology`）；需分别覆盖成功与失败 |
| `randombox` | Module；S9A1 `LocalRandomBoxModule.cs`（C1122 随机礼盒，需钥匙，`LocalRandomBoxModule.cs:10`） | C1122；1/1122 + 0/13 | 背包有随机礼盒与对应钥匙；数量合法；`LocalPvfRandomBoxCatalog` 就绪 | 被动抓包（随机礼盒 UI）；relay 构造 `Read` | 无（运行时命中=未观察） | 依赖礼盒+钥匙双道具；运行时未观察，需先确认成品服是否启用随机礼盒模块 |
| `teleport` | Module；S9A1 `LocalTeleportModule.cs`（C237 传送道具，`LocalTeleportPackets.cs:6`） | C237；1/237 + 0/23 + 0/24 | 背包有传送道具；目标城镇/区域可达且已解锁；角色已选角 | 被动抓包（使用传送道具）；relay 构造 `Read`（Slot/Template/List/Town/Area/X/Y/NativeMode） | 无 | 目标区域/坐标校验由 `LocalTeleportCatalog` 决定；成功后推 0/23/0/24 场景投影 |
| `event` | Handler；refServer100 `GameHandler.Events.cs`（在线活动：108 引导、1198 出勤、1232-1235 竞猜、1285/1286/1287 请求，`GameHandler.Events.cs:51-124`） | N108、N1198、N1232-1235；C1285、C1286（body 22 的下注分支）、C1287；ref 仅此 | 成品服启用在线活动（`events.Effective.Attendance/Joust`）；角色已选角 | 若成品服支持，真实客户端活动 UI 被动抓包；S9A1 无此实现，暂不 relay | 无（S9A1 无 OnlineEvent） | **别名→`onlineevent`**。ref 独有，S9A1 无 OnlineEvent/Joust/Attendance；需确认成品服是否有活动配置与客户端入口。C1286 路由在 ref `DispatchEvent` 中按 body 长度分支，未单独核对路由表 → 标待确认 |
| `cardreward` | Service；refServer100 `CardRewardService.cs`（结算免费/付费卡；ref `GameHandler.cs` case 69/70/71/72，C71=CardSelect，`GameHandler.cs:248-249,663-685`） | ref C69/70/71/72（C71 选卡）；对应 S9A1 C69/70/71/72 | 副本通关结算、卡牌布局已下发；C71 选卡（付费卡需金币） | 与 `dungeonsettlement` 同一流程，被动抓包一次覆盖；ref 侧仅静态参考 | 无 | **别名→`dungeoncardreward`**。ref 的 CardRewardService 是 S9A1 `LocalDungeonCardRewardCatalog`+`LocalDungeonSettlementModule` 的同功能架构差异，不单列 |
| `dungeon` | Service；S9A1 `LocalDungeon`/`LocalEntryModule.cs`（C15 选图/C16 进入/C37 加载/C45 移动/C191 场景控制，`LocalEntryModule.cs:22-24,203-211`）+ `LocalRevivalModule`（C38-43/46/47/117）；115CN `DungeonService.cs`；ref 对应 Dungeon 流程 | C15、C16、C37、C45、C191；C38-43、C46、C47、C117（部分与 fate/dungeonsettlement 重叠） | 角色已选角进城；副本目录与门票/疲劳/等级资格满足；队伍状态满足 | 被动抓包（真实客户端选图→进入→加载→移动→退场）；relay 需先过 C15/C16 并满足资格 | 无（31/32/34 属任务，26 属拆解，均非副本进出/移动链路；18/19 等不构成副本成功样本） | 主链路与 fate 活动、Revival、Settlement 多模块共用部分 opcode；成功判定要看 16/37 的 ACK 与 N28/N29 等场景包；疲劳/门票/等级/阵营资格变化多 |
| `sqlite` | Store；115CN `SqliteStore.cs`（连接工厂+迁移执行器） | 无（存储基础设施） | — | 不需抓包 | 无 | **别名→`sqlitestate`**（S9A1 `SqliteStateStore`/`SqliteSchemaMigrations` 同层） |

## 5. 别名合并建议汇总

### 5.1 团本/玩法家族（ref/精灵独有，S9A1 无；建议家族内合并后再由 lead 决定是否作为新功能保留）

| 分片/行 | 功能键 | 建议目标键 | 依据 |
|---|---|---|---|
| shard-03 r10 | `antonraid` | `anton` | 同属安徒恩团本；`anton` 为 Handler 入口，`antonraid` 为 Service，`antoncontract` 为协议层 |
| shard-03 r14 | `antoncontract` | `anton` | 同上；C650-662/N569-588 |
| shard-04 r14 | `antonentry` | `anton` | 精灵侧安徒恩周清计数（`CharStore.AntonEntry.cs`） |
| shard-03 r9 | `companionprojection` | `companion` | ref 伙伴系统投影；S2C 32577；同族 `companionplan`/`companionprogression` |
| shard-03 r27 | `companionplan` | `companion` | 伙伴计划状态 |
| shard-04 r27 | `companionprogression` | `companion` | 伙伴成长（`CharacterService.CompanionProgression.cs`） |
| shard-03 r53 | `ozmarun` | `ozmaraid` | 精灵 Ozma 团本运行状态，属 Ozma 族（`ozmaentry`/`ozmaraid`/`ozmarun`） |
| shard-03 r73 | `siroccoraidentry` | `siroccoraid` | 精灵 Sirocco 团本入场计数，属 Sirocco 族 |
| shard-04 r73 | `siroccorun` | `siroccoraid` | 精灵 Sirocco 团本运行状态 |
| shard-03 r36 | `evildombossdrop` | `evildomtransition` | 精灵恶灵副本首领掉落池，属 Evildom 族（`evildomrun`/`evildomtransition`/`evildombossdrop`） |
| shard-04 r36 | `evildomrun` | `evildomtransition` | 精灵恶灵副本运行状态 |
| shard-03 r18 | `bladesongshop` | `bladesong` | 精灵刃影徽记兑换商店，属 BladeSong 族；C2S 入口未确认 |
| shard-04 r35 | `enlightenmentscroll` | `enlightenmentscene` | 精灵启示卷轴状态，属启示场景系统（`enlightenmentscene` 为 handler） |

### 5.2 refServer100 架构差异（S9A1 已有同功能）

| 分片/行 | 功能键 | 建议目标键 | 依据 |
|---|---|---|---|
| shard-04 r9 | `event` | `onlineevent` | ref 在线活动 handler；`onlineevent`=OnlineEventService（同为 ref 独有，S9A1 无 OnlineEvent） |
| shard-04 r10 | `cardreward` | `dungeoncardreward` | ref CardRewardService 对应 S9A1 副本卡牌奖励/结算 |
| shard-03 r55 | `petmove` | `specialasset` | ref 宠物移动对应 S9A1 C19 特殊资产/宠物移动 |
| shard-04 r46 | `inventorymove` | `move` | ref 容器移动对应 S9A1 C19 移动（`LocalSpecialAssets.Moves`/`LocalAssetsModule`） |
| shard-04 r93 | `avatar` | `specialasset` | ref AvatarPackets 对应 S9A1 头像/特殊资产报文 |
| shard-03 r65 | `questitemreward` | `questrewarditem` | ref QuestItemRewards 对应 S9A1 `LocalQuestRewardItems` |
| shard-04 r65 | `questobjective` | `questadvancement` | ref QuestObjective 对应 S9A1 `LocalQuests`/`LocalQuestAdvancement` |
| shard-04 r75 | `skillstate` | `skill` | ref SkillState 校验对应 S9A1 `LocalSkills`/`LocalSkillBuilds` |
| shard-04 r83 | `characterequipment` | `entry` | ref CharacterEquipmentCatalog 初始装备解析对应 S9A1 选角/初始装备（`LocalEntry`/`Starter`） |
| shard-04 r77 | `starterrepair` | `entry` | ref 初始装备数据迁移修复，非独立协议 |
| shard-03 r77 | `starterequipment` | `entry` | `_bteam` 初始装备生成，S9A1 对应 `LocalEntry`/`LocalGameplayExecution.Starter` |
| shard-03 r12 | `char` | `sqlitestate` | 精灵 `CharStore` 单体存档层，非协议功能；S9A1 对应 `SqliteStateStore`/`CharacterRow` 族 |
| shard-04 r24 | `characterservice` | `character` | S9A1 `SqliteStateStore.CharacterServices` 为 `character` 持久化 |
| shard-03 r39 | `faterewardboxe` | `faterewardbox` | S9A1 `LocalFateRewardBoxes` 与 `LocalFateRewardBoxCatalog` 同属命运奖励箱（归一化拆分） |
| shard-04 r19 | `boxe` | `cashavatar` | `LocalCashAvatarCatalog.Boxes` 是 `cashavatar` 目录分部 |
| shard-03 r21 | `cashpurchaserequest` | `cashpurchase` | ref 点券购买请求 DTO，属 cashpurchase 族 |
| shard-03 r83 | `cashshop` | `pvfcashshop` | ref/精灵 `CashShopCatalog` 对应 S9A1 `LocalPvfCashShopCatalog` |
| shard-03 r68 | `receiptfile` | `receipt` | 精灵回执文件，对应 S9A1 `receipt` 族 |
| shard-04 r67 | `receiptidentity` | `receipt` | 精灵回执标识，对应 S9A1 `receipt` 族 |
| shard-03 r70 | `rosterorderrequest` | `characterrosterorder` | ref 角色列表排序请求解析，对应 `CharacterRosterOrder`（ref 族） |
| shard-03 r23 | `charactercheckpoint` | `characterwritetransaction` | ref 角色事务回滚检查点，非独立协议 |
| shard-03 r44 | `gmgameplaycontrol` | `gmoperator` | ref GM 运行时参数设置，对应 S9A1 GM 控制面 |
| shard-04 r29 | `dailyfatigue` | `fatigueitem` | 精灵疲劳每日重置，S9A1 疲劳在 `LocalFatigueItems`/`LocalDungeon` |
| shard-04 r80 | `vagabond` | `offhandweapon` | 精灵副手光剑规则对应 S9A1 `LocalOffhandWeaponRules` |
| shard-04 r22 | `channelinfocn115` | `channelinformation` | 115 首包对应 S9A1 `LocalChannelInformationPackets` + `ChannelInfoCipher` |
| shard-04 r16 | `baglistcn115` | `asset` | 115 S2C13 背包快照对应 S9A1 `LocalAssetsModule.BagPacket`(0/13) |
| shard-04 r72 | `shoppacketscn115` | `commerce` | 115 CMD21 买/CMD22 卖对应 S9A1 `LocalCommerceModule` + `LocalNpcPurchases` |
| shard-03 r80 | `usestackablecn115` | `potion` | 115 CMD44 使用消耗品对应 S9A1 C44 `LocalPotionModule` |
| shard-03 r75 | `skillslotrepository` | `hotkey` | 115 技能快捷栏摆放存档对应 S9A1 热键保存族 |
| shard-04 r47 | `loginapi` | `entry` | 115 HTTP 登录 API 对应 S9A1 登录/选角前阶段（`ChannelEntry`/`LocalEntryModule`） |
| shard-03 r22 | `channelheader13` | `channelheader11` | 115 13B 频道头方言，对应 S9A1 频道帧头族 |
| shard-03 r41 | `gameheader` | `packetcodec` | 115 16B 游戏帧头，对应 S9A1 `PacketCodec`/`FrameAccumulator` |
| shard-03 r78 | `tcphost` | `tcpserver` | 115 通用 TCP 宿主，对应 S9A1 `TcpServer` |
| shard-03 r90 | `pvfdrop` | `dungeondrop` | 115 世界掉落目录，对应 S9A1 `LocalDungeonDropCatalog`/`LocalMonsterTemplateDropCatalog` |
| shard-04 r90 | `pvfdungeon` | `dungeon` | 115 副本目录，对应 S9A1 `LocalDungeonCatalog` |
| shard-03 r94 | `world` | `town` | 115 WorldCatalog（NPC/对话/商店定义），对应 S9A1 `TownCatalog`/`TownNpcPlacements` |
| shard-04 r12 | `sqlite` | `sqlitestate` | 115 `SqliteStore` 对应 S9A1 `SqliteStateStore`/`SqliteSchemaMigrations` |
| shard-04 r25 | `cipherslot` | `cn115cipherslot` | 115 14 密码槽描述表，S9A1 已有 `Cn115CipherSlot` |

### 5.3 总账外新功能

本轮**未发现总账外功能**，详见 `agent-02-new-features.md`。`新增-待归类` 行（总账内跨版本候选）为：
`awakeningtrial`、`chester`、`cutscene`、`enlightenmentscene`、`factionchoice`、`level100mail`、`sewing`（shard-03）；`famestatecn115`、`petskin`（shard-04）。

## 6. 不适用（纯基础设施/测试）说明

- shard-03（16 行）：`authhttphost`、`boundedlogfile`、`cn115cipherslot`、`dfokhazadcipher`、`inputpreflight`、`inventoryaudit`、`launchercompatibility`、`nativeevidence`、`packetfield`、`processcontrol`、`pvfcompiledcell`、`pvfformatexception`、`pvfstartupintegrity`、`pvfstringpool`、`resourcereadcache`、`sampleadjustment`。
- shard-04（20 行）：`authpending`、`bossvariantids100`、`chainaudit`、`charactercommanderror`、`dfomisty1cipher`、`effectiveconfiguration`、`gameopcode`、`gmpipehost`、`nativegoldbalance`、`packetwriter`、`protobufwriter`、`pvfcompiledrecord`、`pvfgroupitem`、`pvftextdiskcache`、`pvftoken`、`rijndael12table`、`runtimemanifest`、`samplecounter`、`testclearroom`、`wiretype`。
- 加密算法（`dfokhazadcipher`/`dfomisty1cipher`/`rijndael12table`/`cn115cipherslot`）不单列抓包，随真实连接与协议验证；PVF 解析内部模型与日志/配置/测试模块同样不需要玩法抓包。

## 7. 阻塞与未确认

1. **无实抓**：本轮所有结论均为静态；没有产生新的成功样本，不能把相关已有样本直接当作这些功能键已通过。
2. **S9A1 存在不等于成品服存在**：`生产运行时命中` 沿用总账；`nativefinished`/`randombox`/`companionprojection`/`antonraid`/`char` 等为“未观察”。
3. **ref/精灵/115 独有实现**：`anton*`、`companion*`、`ozma*`、`sirocco*`、`evildom*`、`bladesong*`、`enlightenmentscene`、`sewing`、`chester`、`awakeningtrial`、`level100mail`、`onlineevent`、`petskin`、`famestatecn115` 等，需先确认成品服是否装载/支持，再决定是否补抓。
4. **精灵独有玩法 opcode 未确认**：`bladesongshop`（源码注释明确“波西亚商店 C2S 包体未查到”）、`sewing`、`chester`、`factionchoice`、`cutscene`、`enlightenmentscene`/`scroll`、`level100mail` 等没有可直接引用的本地 100 C2S 编号；本报告未编造。
5. **115CN opcode 不可直接套用**：`GameOpCode.cs` 自述为 115CN 自有布局，需按真实客户端抓包替换；本报告把 115 项归为别名/基础设施，不将 115 编号用于成品服。
6. **总账合并口径问题**：`character`（ref CharacterService vs S9A1 CharacterServices）、`faterewardbox`/`faterewardboxe`、`dungeoncardluck`/`dungeonluck`、`char`/`charrow`/`characterservice` 等存在同名/近名误并或拆分，建议集成者评估改名或拆分。
7. **部分 ref 路由未逐行核对**：`event` 的 C1286（下注）未见独立路由注册，按 `DispatchEvent` body 长度分支推断，标待确认；ref 结算 C69/70/71/72 只核到 `GameHandler.cs` 的分发分支，未逐字段核对 body 格式。

## 8. 本轮修改文件

- `_bteam/dof100service/Scan/shards/shard-03.csv`
- `_bteam/dof100service/Scan/shards/shard-04.csv`
- `_bteam/dof100service/Scan/reports/agent-02.md`
- `_bteam/dof100service/Scan/reports/agent-02-new-features.md`
