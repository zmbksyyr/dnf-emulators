# agent-01 静态分诊报告（shard-01 / shard-02）

- 任务：`task-1`（静态分诊 shard-01、shard-02）
- 负责人：`agent-01`
- 日期：2026-12-15
- 工作区：`E:\BaiduNetdiskDownload\客户端\DNF100A\源码`
- 协调仓库：`_bteam/dof100service`（分支 `scan/coordination-2026-12-15`）
- 范围与约束：本轮仅做静态分诊。**未启动/操作游戏、成品服、GM、数据库，未做网络抓包，未运行任何 git 命令**；只写了 `Scan/shards/shard-01.csv`、`shard-02.csv`、本报告与 `agent-01-new-features.md`。未改总账、assignments、README、其他 shard。
- 参考输入：`Scan/README.md`、`Scan/tasks/shard-01.md`、`shard-02.md`、`Scan/feature-ledger-2026-12-15.csv`；源码 `S9A1/Server/src`、`devtools-x/ref/Server100/Server/Serve100`、`参考源码/115CN服务端源码/src`、`参考源码/精灵之诗-poemtry-of-elves/src/FreshRoot`；成功样本 `devtools-x/work/successful-protocols-20261215.json`。

## 1. 结论统计

| shard | 行数 | 静态核对 | 不适用 | 别名-待合并 | 新增-待归类 | 当前状态 |
|---|---:|---:|---:|---:|---:|---|
| shard-01 | 97 | 49 | 30 | 14 | 4 | 待抓 67，不适用 30 |
| shard-02 | 97 | 50 | 28 | 14 | 5 | 待抓 69，不适用 28 |

- 两个 shard 全部行的 `owner=agent-01`、`领取状态=已完成`。
- **没有实际抓包**：未写 `通过`/`部分通过`/`缺-待补`，未填 `已抓成功opcode`/`证据`；`当前状态` 仅对明确 `不适用` 的 58 行改为 `不适用`，其余 136 行保持 `待抓`。
- 现有成功样本（`successful-protocols-20261215.json`）：opcode `18,19,22,23,26,31,32,34,95`。按 `build_feature_ledger.py` 的归属：commerce=18/22/23/26/95，asset=19，quest=31/32/34，automaticrepair=23。与本次两个 shard 直接相关的是 `mail`/`mailbox` 的 **opcode 95**（证据目录 `prod-scan2-mailclaim-20261215`，归 `mail`/`commerce`）；其余深查项均无成功样本。
- `新增-待归类` 口径说明：总账由文件名归一化生成。本次用同一归一化规则核对 S9A1/ref/115CN/精灵之诗 源码文件，**0 个文件缺键**（见 §6），故不存在“源码里存在但总账完全没记录的文件级功能”。本报告与 CSV 中 `新增-待归类` 用于**确认“非别名、S9A1 无实现”的跨版本新增候选行**（总账中已以候选键存在，`当前状态` 仍为 `待抓`）；真正无独立总账键的子功能（在线时长、骑士赛）另见 `agent-01-new-features.md`。
- 说明：`本地已核对/未实抓` 的行在 `检查结果` 用 `静态核对`，不代表行为已验收；`别名-待合并` 一律保留了原功能键，只在 `备注` 写目标键，供集成者合并。

## 2. 深查项：shard-01（top 10 + Module/Handler/Service）

> 每项给出：代表文件、源码请求/opcode（含核对位置）、建议前置状态、建议抓包方式、是否已有成功样本、风险/阻塞。opcode 均来自源码路由/构建器，未确认处明确标注。

### 2.1 `abaddon`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalAbaddonModule.cs`、`Serve100.Game/LocalAbaddon.cs`、`LocalAbaddonMechanics.cs`、`LocalAbaddonMail.cs`、`Serve100.Protocol/LocalAbaddonPackets.cs`、`LocalAbaddonMechanicsPackets.cs`、`LocalDungeonFlow.cs`、`LocalDungeonSettlementModule.cs`、`LocalDungeonCatalog.Abaddon.cs`、`SqliteStateStore.Abaddon.cs`；上游/_bteam/移植包同源。
- 请求/opcode：C2S class1 **1701**（计时）、**1702**（超时）、**1703**（血量报告 `LocalAbaddonMechanicsPackets.ReadHp`）；S2C **1722**（First 列表，`LocalDungeonFlow.cs:211`）、**1772**（Second 列表，`:212`）、**1723**（邮件附件投影，模块内）、**1724**（`Result(best,elapsed)`，`LocalDungeonSettlementModule.cs:176`）。
- 成功判定：原生写包为 fire-and-forget，**没有独立 ACK**；需看服务端是否推进 run、记录 `LocalAbaddon*` 结果，以及 1722/1772/1723/1724 投影是否出现；不能只看同 opcode 回包。
- 前置状态：角色已进入 Abaddon 副本/活动（副本入口、活动开启、等级/门票）。建议先由 GM 开启活动/给门票，再进副本。
- 建议抓包方式：**被动抓包**为主（真实客户端进副本并触发机制）；relay 构造 1701/1702/1703 需先处于对应 run，且 1703 需真实怪物/血量上下文。
- 已有成功样本：无（18/19/22/23/26/31/32/34/95 均不属于 abaddon）。
- 风险/阻塞：活动/入口前置未确认；1703 为血量上报，容易被误判为普通回包；涉及文件较多（规则、邮件、结算），需一次完整副本流程。

### 2.2 `avatardisassembly`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalAvatarDisassemblyModule.cs`、`Serve100.Game/LocalAvatarDisassembly.cs`、`LocalAvatarDisassemblyCatalog.cs`、`Serve100.Protocol/LocalAvatarDisassemblyPackets.cs`、`Serve100.Infrastructure/Resources/LocalDisassemblyRecipe.cs`。
- 请求/opcode：C2S class1 **202**（`LocalAvatarDisassemblyPackets.Read`：`Slot` + `Template`）；S2C **202**：成功 `Accepted(source,rewards)`，失败/未授权 `Rejected()`（`[0,0,0]`）；成功后追加 **N13** 背包与装扮包投影。
- 成功判定：按 body 区分 `[...,]` Accepted 与 `Rejected()`；成功还需观察 N13 背包/装扮包更新。
- 前置状态：角色拥有可分解的装扮（`SpecialAssets.Items` 中 `Location==1` 且槽位/模板匹配），并准备对应配方/材料；建议 GM 发放目标装扮与材料。
- 建议抓包方式：**UI（装扮分解界面）被动抓包**优先；也可 relay 构造 202 请求（需先具备上述物品状态）。
- 已有成功样本：无。
- 风险/阻塞：失败回包只有 3 字节，不能仅凭 opcode 判成功；装扮状态需前置管理；分解会消耗道具，需先备份/可回滚。

### 2.3 `crystalcontract`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalCrystalContractModule.cs`、`Serve100.Game/LocalCrystalContract.cs`、`LocalCrystalContractResources.cs`、`Serve100.Protocol/LocalCrystalContractPackets.cs`。
- 请求/opcode：C2S class1 **527**（`ReadSelection`：`Origin` + `Selection`）；S2C **527** Accepted/Rejected（失败为 `LocalCommercePackets.Rejected`）；失败另发 **N488** 公告；模块还通过 `ProjectionHandler` 包装所有 C2S class1 路由，并在成功/状态变化时发送 **889**（`LocalCrystalContractModule.cs:96`）。`N66 premium97` 资源入口/投影由 `LocalPremiumModule` 提供。
- 成功判定：527 回包为 Accepted 结构，且 889 投影/服务状态更新；不能只凭 527。
- 前置状态：账号/角色具备水晶契约权益（premium 相关）与所需材料；建议 GM 发放权益/材料；需进入有该入口的城镇界面。
- 建议抓包方式：**UI（水晶契约入口）被动抓包**；relay 构造 527 需 GM 预置权益。
- 已有成功样本：无。
- 风险/阻塞：失败时复用共享错误包（代码注释明确 Error0 为中性失败，不猜具体错误码）；889 是模块通知，不能单独当成功证据；依赖 premium 状态。

### 2.4 `equipmentdurability`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalEquipmentDurabilityModule.cs`、`Serve100.Game/LocalEquipmentDurability.cs`、`Serve100.Protocol/LocalEquipmentDurabilityPackets.cs`、`Serve100.Game/LocalItemAssets.cs`、`LocalAssets.Validation.cs`。
- 请求/opcode：C2S class1 **48**（`Read`：U8 worn slot）；**无 ACK48**；成功以 S2C **N14** 核心装备更新（`LocalAssetsPackets.OrdinaryWornUpdate(slot, ItemView)`）体现。
- 成功判定：N14 中对应 worn slot 的耐久字段确实变化，且 `LocalEquipmentDurability*` 记录为 Applied/Committed；不能凭 48 回包（本来没有）。
- 前置状态：角色装备耐久可下降/已下降，且处于可写状态；建议 GM 或本地角色准备一件可损耗装备（或通过战斗/死亡触发）。
- 建议抓包方式：**被动抓包**（战斗中触发耐久变化/修理后）或 **relay 构造 op48**（需先有可写装备）。
- 已有成功样本：无。
- 风险/阻塞：无 ACK，容易被误判为“无响应”；需确认耐久变化的触发场景（战斗/死亡/特定道具）；会改写存档，需备份回滚。

### 2.5 `inventoryacquisition`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalInventoryAcquisitionModule.cs`、`Serve100.Game/LocalItemRules`、`LocalAssetsModule`、`LocalAssetsPackets`；上游/_bteam/移植包同源。
- 请求/opcode：**无独立客户端 opcode**。该模块包装所有 C2S class1 路由（`Routes` 中 `route.Key is {Transport:Game,Direction:ClientToServer}`），在检测到“获得物品”（`HasAcquisition`：背包同模板总数增加）后，对服务端已有的 N13 完整背包包补充 **N14** 新物品标记（`Delta`）。
- 成功判定：执行任一“获得物品”的既有流程（如 18 丢弃回收/22 出售/23 修理/31 接取/32 任务/34 任务/95 领邮件等；成功样本语义以 `successful-protocols-20261215.json` 及对应 `build_*.py` 为准）时，在 N13 完整背包之后出现 N14 增量新物品标记，且与提交后的快照一致。
- 前置状态：角色背包有新增物品落点（空槽/可堆叠），能触发一次获得物品；无需单独 GM。
- 建议抓包方式：**被动抓包**，复用已有成功样本的场景（18/22/23/34/95 任一）观察是否附带 N14 标记；无需单独构造。
- 已有成功样本：无独立样本（它依附于其他流程；现有 18/22/23/34/95 成功样本可用来复验本行为）。
- 风险/阻塞：不是独立入口，不能“单独抓 inventoryacquisition”；只对 `BagPacket` 的 N13 且 body[0]==0 做替换/补发，其他投影不走；判断依赖 before/after 快照，前端表现仍需 UI 观察。

### 2.6 `playermail`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalPlayerMailModule.cs`、`Serve100.Game/LocalPlayerMail.cs`、`LocalPlayerMailValidation.cs`、`Serve100.Infrastructure/Resources/LocalPlayerMailPolicy.cs`、`Serve100.Protocol/LocalPlayerMailPackets.cs`、`SqliteStateStore.PlayerMail.cs`。
- 请求/opcode：C2S class1 **94**（发送，附件 1 个，条件尾 4 字节）、**315**（发送，附件计数 U8，最多 10 个，条件尾 8 字节）、**324**（收件人查询）；S2C **94/315** 成功 `[01]` + N13 背包，**324** 成功 `RecipientAccepted(name, group, level, job, growType)`；失败为共享错误包。
- 成功判定：94/315 回 `[01]` 且 N13 背包扣减正确；324 回 RecipientAccepted 结构；不能只凭同 opcode。
- 前置状态：发件角色在城镇且背包有可寄物品/金币；收件人角色存在且名字可解析（同服）；建议 GM 创建/确认收件人角色与物品。
- 建议抓包方式：**UI（邮件发送界面）被动抓包**优先；relay 构造 94/315/324 需先有收件人名字与附件。
- 已有成功样本：无（95 是邮件领取，不是 94/315/324 发送）。
- 风险/阻塞：请求体有条件尾和两种格式（94/315 不同），长度需按协议确认；发送会转移资产，需备份；收件人解析与角色在线状态可能影响结果。

### 2.7 `sevenbuff`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalSevenBuffModule.cs`、`Serve100.Game/LocalSevenBuffService.cs`、`Serve100.Protocol/LocalSevenBuffPackets.cs`、`Serve100.Host/LocalHpMpModule.cs`。
- 请求/opcode：C2S class1 **897**（76 字节报告，slot3；`ReadKnownReport` 校验 body 结构）；S2C **897** 回 `LocalCharacterServiceModule.Packet(...)`（CharacterService 状态）；非七 buff 的已知 HP/MP 报告（`body[2]==4`）由 `LocalHpMpModule` 分流处理，本模块会回 4 字节 `Unsupported` 且不耗费 slot3。
- 成功判定：897 回包为 CharacterService 结构且七 buff 服务状态/权益变化；需区分 HP/MP 分支。
- 前置状态：角色拥有七 buff/服务权益（slot3），在城镇/可用状态；建议 GM 发放服务权益。
- 建议抓包方式：**UI 购买/使用服务后被动抓包**，或 relay 构造 897（需精确 76 字节原生结构）。
- 已有成功样本：无（897 不在成功列表）。
- 风险/阻塞：与 `hpmp` 共用 897，抓包需按 body 区分；76 字节内容约束严（除首字段外须为 0）；错误响应只有 4 字节。

### 2.8 `videocommunication`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalVideoCommunicationModule.cs`、`Serve100.Game/LocalQuests.cs`、`Serve100.Protocol/LocalQuestsPackets.cs`。
- 请求/opcode：C2S class1 **194**（旧流程，`Opcode`）、**467**（菜单空体确认，`MenuOpcode`）；成功时走 `LocalQuestTriggerCommand` 完成任务，并调用 `LocalQuestsModule.ProjectAsync` 发送任务投影（任务投影 opcode 由任务模块生成）；**无独立 ACK**。
- 成功判定：任务 3734/3741 变为已完成并出现任务投影；仅返回 `LocalVideoCommunicationRejected` 不算。
- 前置状态：城镇就绪角色，且进行中任务满足白名单：`3734`（NPC 2000 梅尔文，前置 3733）或 `3741`（NPC 2001 皇女艾丽婕，前置 3740），且为史诗 `MeetNpc`、无材料/奖励/子任务/觉醒奖励等；需 GM 设置对应任务进度。
- 建议抓包方式：**UI 点击视频通信装置**被动抓包；relay 构造 194/467 需先有上述任务状态。
- 已有成功样本：无（34/31/32 是普通任务样本，不等于本功能）。
- 风险/阻塞：前置链很长（前置任务、目标 NPC、资源形状三元组），失败时可能无回包；建议 GM 精确设置任务状态并预留 UI 验收。

### 2.9 `channelconnection`（Handler，top）→ 别名-待合并 → `channel`
- 来源/代表文件：115CN `参考源码/115CN服务端源码/src/115CN.Server/Hosting/ChannelConnectionHandler.cs`；对照 `115CN.Protocol.Channel`、`ChannelSessionKey`、`ChannelFrameSplitter`。
- 请求/opcode：频道端口 7001，op **11 CONNECT→12 CONNECT_ACK**、**9 GET_SCRIPT→10 SCRIPT_ACK**、**17 ASK_CHANNEL_INFO_NEW→18 CHANNEL_INFO_NEW_ACK**，另有旧 op **1 ASK_CHANNEL_INFO→3**、**5 CHECK_SCRIPT→6**（见文件头注释）；11/13 字节头差异与 CRC 由帧层处理。
- S9A1 对应：`Serve100.Host/LocalEntryModule.cs` 注册 Channel 路由 `11/9/17`（`:37`、`:478` `Channel()`，长度 11→32、9→0、17→24），配套 `TcpServer`（`TransportKind.Channel`）、`LocalChannelCatalog`、`ChannelDirectoryPackets`、`LocalChannelInformationPackets`。
- 结论：与 shard-02 的 `channel`（ref `ChannelHandler`）是同一频道层功能的两种实现，**非独立新增**；目标键 `channel`。
- 已有成功样本：无（频道登录层未在成功列表）。
- 风险/阻塞：属于登录/频道基础设施，不是玩法协议；旧客户端 op1/5 是否仍用需实抓确认。

### 2.10 `mailbox`（Handler，top）→ 别名-待合并 → `mail`
- 来源/代表文件：ref `devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.Mailbox.cs`、`Game/Characters/CharacterService.Mailbox.cs`、`Network/Core/ProtocolContracts.cs`。
- 请求/opcode：C2S **96**（打开邮箱，空体）、**95**（领取，`MailStateRequest(body,false)`）、**134**（状态变更，`MailStateRequest(body,true)`）；S2C **96**（成功 `[01]+U16 可用邮件数`）、**95**（`[01]+U32 数量+每项 U64 mail/U64 claim/U32 0`）、**134**（`[01]+U32 数量+每项 U64 id+U16 state`），并追加 **97** 邮箱背包、**99** 邮件告警。
- S9A1 对应：`LocalCommerceModule.cs` 处理 **95/96/134**（`:93-95`、`:361-363`），`Serve100.Protocol/LocalMailPackets.cs` 提供 S2C 97/99 等（`Open/Alarm/Mailbox/MailboxPages`）。
- 成功样本：**已存在** opcode 95 成功样本（`successful-protocols-20261215.json`：请求 `0300000001...`，响应 `01...`，证据 `prod-scan2-mailclaim-20261215`）；按成功样本映射归 `commerce`/`mail`，本行未新抓。95 请求成功结构为 `[01]+U32 数量+...`。
- 建议：归并到 `mail`；后续补 96/134/97/99 与失败分支；无需单列 mailbox 抓包。
- 风险/阻塞：ref 与 S9A1 的 95 请求长度/格式需以真实样本为准（成功样本 requestContentLen=28）；96/134 尚未实抓。

### 2.11 `onlineevent`（Service，top）→ 新增-待归类（真实新增候选）
- 来源/代表文件：ref `Game/Events/OnlineEventService.cs`、`Network/Handlers/GameHandler.Events.cs`、`Network/Builders/OnlineEventPackets.cs`、`Network/Handlers/GameHandler.ClientEvents.cs`。
- 请求/opcode（ref x64 档案，注释说明与 x86 编号不同）：S2C **108**（活动目录，压缩）、**1198**（在线时长进度）、**1232**（骑士赛状态）、**1233**（名册）、**1234**（奖池/个人投注）、**1235**（对阵）、**97/99**（结算邮件/告警）；C2S **1285**（进入/查询类，空体或 13B）、**1286**（投注，22B）、**1287**（历史，空体或 13B）；回包 `[01]+U32 result`（0 成功、4 不可用/失败）。
- 玩法：事件 **2347 在线时长奖励**（读取 `event/chn_event/chn_attendanceevent.evt`，4 阶段，06:00 日切）与 **2365 骑士大赛**（`chn_joust.evt`，8 骑手、7 场、投注/结算入邮件）。
- 前置状态：需 GM 活动开关（EventConfig Attendance/Joust）+ 活动 PVF 资源；角色在城镇/在线；投注需材料/等级。
- 建议抓包方式：**被动抓包**（GM 开启活动后登录/在线观察 108/1198/1232-1235）+ UI 参与骑士赛（1285/1286/1287）。
- 已有成功样本：无。
- 风险/阻塞：**S9A1 无任何实现**（源码全文无 `chn_attendance`/`chn_joust`/Attendance/Joust 引用）；活动资源是否在成品服 PVF 中存在未确认；S2C 编号为 ref x64 档案，成品服可能不同；活动开关需 GM。详见 `agent-01-new-features.md`。

## 3. 深查项：shard-02（top 10 + Module/Handler/Service）

### 3.1 `absoluteavatar`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalAbsoluteAvatarModule.cs`、`Serve100.Game/LocalAbsoluteAvatarCompound.cs`、`LocalAbsoluteAvatarCatalog.cs`、`Serve100.Protocol/LocalAbsoluteAvatarPackets.cs`。
- 请求/opcode：C2S class1 **1113**（`Read`：`Source/Product/Ability/Inputs`）；S2C **1113** 成功 `Accepted(dto, productSlot)` / 失败 `Rejected()`；成功后追加 **N13** 普通背包 + 装扮包。
- 成功判定：1113 Accepted 且 N13 背包/装扮包变化；失败/未授权为 Rejected。
- 前置状态：角色拥有源装扮（背包槽）+ 合成材料/目标装扮；需角色职业/分支满足资源；建议 GM 发放源装扮与材料。
- 建议抓包方式：**UI 绝对时装合成**被动抓包；或 relay 构造 1113（先备物品）。
- 已有成功样本：无。
- 风险/阻塞：请求字段多（含 Inputs 数组），长度需按协议确认；合成消耗资产，需备份；失败分支可能与成功共用部分结构，需按包体判别。

### 3.2 `avatardrill`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalAvatarDrillModule.cs`、`Serve100.Game/LocalAvatarDrill.cs`、`LocalAvatarDrillCatalog.cs`、`Serve100.Protocol/LocalAvatarDrillPackets.cs`。
- 请求/opcode：C2S class1 **206**（`Read`：`Avatar/Source/Avatar/Template` 等）；S2C 成功顺序：**N13** 装扮包 → **206** Accepted → **N13** 普通背包；失败 **206** Rejected。
- 成功判定：206 Accepted 且新装扮出现、源材料扣减；按模块注释，成功包会保留装扮对象，先发装扮包再 ACK。
- 前置状态：角色拥有目标装扮（`SpecialAssets` `Location==1` 且槽位/模板匹配）与钻取材料；建议 GM 发放。
- 建议抓包方式：**UI 装扮钻取/提炼**被动抓包；或 relay 构造 206。
- 已有成功样本：无。
- 风险/阻塞：同 2.2，消耗资产需备份；请求长度/字段需确认；UI 表现未观察。

### 3.3 `disguise`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalDisguiseModule.cs`、`Serve100.Game/LocalDisguise.cs`、`LocalDisguiseCatalog.cs`、`Serve100.Protocol/LocalDisguisePackets.cs`、`LocalPotionPackets.cs`。
- 请求/opcode：C2S class1 **44**（使用伪装书，`TemplateId==LocalDisguiseRules.Book`；否则交回内层处理）、**211**（应用：`Read` Kind/Form/Source）、**212**（取消：`ReadCancel`）；S2C：44 回 ACK44 + N13 背包；**211/212 无原生 ACK**，成功/取消后回 **N2** `Mode0` 角色投影（注释说明为复用既有投影消费者，不冒充原始抓包）。
- 成功判定：211 后 N2 mode0 中伪装字段变化（`LocalDisguiseModule.Decorate`），212 后恢复；不能期待 211/212 的专属 ACK。
- 前置状态：角色在城镇、拥有伪装书/对应道具；选择合法 Kind/Form；建议 GM 发道具。
- 建议抓包方式：**UI 使用伪装书/变装界面**被动抓包；relay 可构造 44/211/212。
- 已有成功样本：无。
- 风险/阻塞：211/212 无 ACK 且依赖 mode0 观察；伪装状态有过期/城镇/副本条件；错误分支可能无回包。

### 3.4 `experienceitem`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalExperienceItemModule.cs`、`Serve100.Game/LocalExperienceItems.cs`、`LocalExperienceItemResources.cs`、`LocalExperienceBooks.cs`、`Serve100.Protocol/LocalPotionPackets.cs`、`LocalExperienceBookPackets.cs`。
- 请求/opcode：C2S class1 **44**（经验道具，`LocalExperienceItemCatalog.GetExperienceItem(templateId)` 命中；未命中交回内层）、**30**（经验书，`Read` slot）；S2C：**44** 或 **30** ACK（`LocalPotionPackets.Accepted/Rejected`、`LocalExperienceBookPackets.Accepted/Rejected`）；成功后按场景追加投影：副本内 **N37**（LoadComplete）+ N13，城镇内 N2(mode0/mode1)、N19、任务投影、资产投影；经验书失败另发 ServerNotice。
- 成功判定：44/30 ACK 成功结构 + 经验/等级变化（N37 或 N2 投影中经验/SP/TP 更新）+ N13 扣减；仅 ACK 不够。
- 前置状态：角色未满级（经验书需 <100 级、道具未锁定且在背包）；准备经验道具/经验书；建议 GM 发道具。
- 建议抓包方式：**UI 使用经验道具/经验书**被动抓包；relay 构造 44/30。
- 已有成功样本：无。
- 风险/阻塞：opcode 44 与 potion/disguise 等共用，需按模板识别；两种场景（副本/城镇）投影不同；经验书 30 与 potion 44 的包体不同；避免误把 ACK 失败当成功。

### 3.5 `hpmp`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalHpMpModule.cs`、`Serve100.Game/LocalHpMpRecovery.cs`、`Serve100.Protocol/LocalHpMpRecoveryPackets.cs`、`Serve100.Game/LocalSevenBuffService.cs`。
- 请求/opcode：C2S class1 **897**，仅普通 HP/MP 报告由本模块处理（`LocalHpMpRecoveryPackets.IsOrdinaryReport`：`body[0]==1 && body[2]==4`，先经 `ReadKnownReport` 校验 76B 结构）；S2C **897** 回 `LocalCharacterServiceModule.Packet(...)`（CharacterService 状态）；与 `sevenbuff` 共用 897。
- 成功判定：897 回包为 CharacterService 状态且 HP/MP 恢复权益/计时变化；需与 sevenbuff（slot3）分支区分。
- 前置状态：角色拥有 HP/MP 恢复服务权益（slot4）且处于可上报场景；建议 GM 发放服务。
- 建议抓包方式：**UI 使用/触发 HP/MP 恢复服务**被动抓包；relay 构造 897 需 76B 原生结构（首字段 1、slot4）。
- 已有成功样本：无（897 不在成功列表）。
- 风险/阻塞：与 sevenbuff 同 opcode；`ReadKnownReport` 对除首字段外的字节要求严格；错误回包 4 字节；服务权益与角色状态影响结果。

### 3.6 `level100capsule`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalLevel100CapsuleModule.cs`、`Serve100.Game/LocalLevel100Capsule.cs`、`LocalLevel100CapsuleResources.cs`、`Serve100.Protocol/LocalQuestTicketPackets.cs`（解析/ACK）以及 `LocalSkillsModule`/`LocalQuestsModule`/`LocalAssetsModule`（成功投影）。
- 请求/opcode：C2S class1 **507**，仅 `Action==193` 且模板 `490016725`（`LocalLevel100CapsuleRules.TemplateId`）由本模块处理；S2C **507** ACK（`LocalQuestTicketPackets.Accepted/Rejected`）；成功追加 N2(mode0/mode1)、N19、任务投影、资产投影。
- 成功判定：507 ACK 成功 + 角色等级/成长分支变化（N2 mode0/mode1、N19 等）；失败为 Rejected。
- 前置状态：角色已初始化且等级 < 100、职业/分支合法（`Job<=15`、`GrowType>>4<=3` 等），背包有 Lv100 胶囊（`490016725`）；建议 GM 给胶囊。
- 建议抓包方式：**UI 使用 Lv100 胶囊**被动抓包；relay 构造 507+Action193。
- 已有成功样本：无。
- 风险/阻塞：507 与 `LocalQuestTicketModule` 共用，需 `Action==193` 才进入；升级会大幅改角色状态，需备份；Lv100 胶囊模板/资源需与成品服一致。

### 3.7 `potion`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalPotionModule.cs`、`Serve100.Game/LocalPotions.cs`、`Serve100.Protocol/LocalPotionPackets.cs`。
- 请求/opcode：C2S class1 **44**（`Read`：Slot/List/NativeReference/TemplateId/Reserved）；S2C **44** ACK（Accepted/Rejected）；成功后 N13 背包；宠物药水（petfed）另发 **N103** 饱食度 + N13 宠物包。
- 成功判定：44 ACK 成功 + 物品扣减/效果投影（宠物药水需 N103 与宠物包）；注意 `LocalPotionModule` 无内层回退，模板不匹配应由上游/其他模块处理，抓包时需确认路由顺序。
- 前置状态：角色拥有对应药水/宠物药水且未锁定；宠物药水需宠物在 `Location==3, Slot==26`；建议 GM 发药水。
- 建议抓包方式：**UI 使用药水**被动抓包；或 relay 构造 44（按模板）。
- 已有成功样本：无。
- 风险/阻塞：44 被 potion/disguise/experienceitem 共用，需按模板区分；宠物药水路径特殊；消耗资产需备份。

### 3.8 `skill`（Module，top）
- 来源/代表文件：S9A1 `Serve100.Host/LocalSkillsModule.cs`、`Serve100.Game/LocalSkills.cs`、`LocalSkillCatalog.cs`、`LocalSkillBuilds.cs`、`LocalSkillStyles.cs`、`Serve100.Protocol/LocalSkillsPackets.cs`、`LocalSkillStylePackets.cs`。
- 请求/opcode：C2S class1 **28**（技能栏/槽位，`ReadSlot`）、**29**（技能训练，`ReadTraining`）、**483**（技能重置，`ReadReset`）、**260**（技能风格切换，`ReadSwitch`）、**439**（指令锁，`ReadCommandLocks`）、**331**（指令保存，`ReadCommands`）；另 **120/143** 初始化包由 `InitializationHandler` 处理；S2C 包括 **19**（技能表）、**28/29/483/260/439/331** 的 ACK/投影。
- 成功判定：29 训练成功回 SkillTrainingPackets.Success + N19 投影（对照 ref `GameHandler.SkillTraining.cs`）；重置/风格/指令各自按对应 ACK 与投影判断；仅同 opcode 不够。
- 前置状态：角色在城镇、已选角色；技能训练需 SP/TP 与职业分支，重置需对应道具/条件；建议 GM 给 SP/TP/重置道具，设置等级。
- 建议抓包方式：**UI 技能面板**被动抓包（训练/重置/风格/指令）为主；relay 构造 28/29/483 等。
- 已有成功样本：无（成功样本的 31/32/34 属 quest）。
- 风险/阻塞：子功能多且 opcode 各异；29 训练与 `skilltraining` 别名同功能；风格/指令锁涉及客户端同步；需 GM 前置 SP/TP。

### 3.9 `channel`（Handler，top）
- 来源/代表文件：ref `Network/Handlers/ChannelHandler.cs`；对照 115CN `ChannelConnectionHandler.cs`；S9A1 `LocalEntryModule.cs`、`TcpServer.cs`、`LocalChannelCatalog.cs`、`ChannelDirectoryPackets.cs`。
- 请求/opcode：频道端口 7001（AES key = `yyyyMMdd + "000006"` 形式）：C2S **11 CONNECT**（32B）→ S2C **12**（4 零 + 32B key seed）、**9 GET_SCRIPT**（空体）→ **10**（`Protect(script)`，频道脚本含 19 号频道、可选 200 Anton）、**17 ASK_CHANNEL_INFO_NEW**（24B）→ **18**（`Protect(directory)`）；ref 注释/实现为 11→12→9→10→17→18 阶段机。S9A1 `LocalEntryModule.Channel` 处理同样 11/9/17（`:478`，长度 32/0/24），S2C 用 `PacketCodec.EncodeChannel`；另有 `LocalChannelInformationPackets.Opcode=1`、`ChannelDirectoryPackets`（op18 明文）。
- 成功判定：阶段机按序完成且 12/10/18 回包可解密/结构正确；不能只看 opcode。
- 前置状态：启动器/客户端连接频道端口；无需账号（登录前阶段）。
- 建议抓包方式：**被动抓包**（真实客户端登录/切频道时抓 7001 端口）为主；`LocalChannelCatalog`/`ChannelDirectoryPackets` 可用于比对。
- 已有成功样本：无（18/19 等是 game 包，不是频道层）。
- 风险/阻塞：频道层与登录/启动器强绑定；ref 的 200/19 频道与本地配置相关；op1/5 旧流程是否使用未确认。

### 3.10 `companion`（Handler，top）→ 新增-待归类（真实新增候选）
- 来源/代表文件：ref `Network/Handlers/GameHandler.Companion.cs`、`GameHandler.CompanionProjection.cs`、`Game/Characters/CharacterService.Companion.cs`、`CharacterService.CompanionProgression.cs`、`Game/Dungeon/CompanionPlan.cs`、`Infrastructure/CompanionControls.cs`、`Infrastructure/NativeCompanionEvidence.cs`、`Network/Builders/CompanionPackets.cs`。
- 请求/opcode：**无普通客户端 C2S 路由**；GM 侧 `AdminCompanion`（`/admin` 的 companion 配置：enabled、source_character_ids、balance/progression/random_equipment）。投影为私有 opcode **0x7F41（ProjectionOpcode）**，信封 `PRJ1`（magic `0x314A5250`, v3, 72B 头），由配对 x64 助手消费。
- 玩法：支援佣兵/同伴——冻结来源角色快照（最多 32 个来源、装备/技能/外观/属性），下一副本生效；GM 可配平衡/成长/随机装备。
- 前置状态：GM 配置（同账号下来源角色）、配对 x64 helper/客户端资源；角色在城镇/进入副本前冻结。
- 建议抓包方式：**GM 配置 + 客户端/helper 被动抓包**（观察 0x7F41 信封）；无普通游戏 UI 入口可 relay 构造。
- 已有成功样本：无。
- 风险/阻塞：**S9A1 无实现**（只有副本 NPC 同伴概念，无来源角色支援佣兵系统）；依赖未公开的 x64 helper 与原生证据；`CompanionControls.ProjectionImplemented=true` 但 `gameplay_verified=false`，官方注释亦称"游戏内流程仍待验收"；需先确认成品服是否具备该 helper。配套行 `companioncontrol` 已标别名→`companion`。

### 3.11 `skilltraining`（Handler，top）→ 别名-待合并 → `skill`
- 来源/代表文件：ref `Network/Handlers/GameHandler.SkillTraining.cs`、`Network/Parsers/SkillTrainingRequest`、`Network/Builders/SkillTrainingPackets.cs`、`Game/Characters/CharacterService.cs`（`TrainSkills`）。
- 请求/opcode：C2S class1 **29**（`SkillTrainingRequest.Read`）；S2C **29** `SkillTrainingPackets.Success(result)` + **19** `ScenePackets.Skills(c)`。
- S9A1 对应：`LocalSkillsModule` 的 **29**（`LocalSkillsPackets.ReadTraining`，`SkillHandler`），成功回 N29 训练结果 + N19 技能投影。
- 结论：与 `skill` 的 29 分支同功能，**别名**；目标键 `skill`。
- 已有成功样本：无（29 不在成功列表）。
- 风险/阻塞：需 SP/TP 与职业分支；与 `LocalSkillsModule` 其他子命令共用模块；ref 的 `AllowsSkillTraining` 要求城镇+已选角色。

### 3.12 `fastjar`（Service）→ 静态核对
- 来源/代表文件：S9A1 `Serve100.Game/LocalFastJarService.cs`、`LocalAccountPremium.cs`、`LocalCharacterServiceCatalog.cs`、`LocalCharacterServiceRules.cs`。
- 请求/opcode：**无独立客户端 opcode**。常量：`Slot=7, PurchaseType=107, Commodity=100882, Template=2682206, Price=160, SourceHash=7C4130...`；由商城购买（commerce 付款/商品 100882）→ `LocalAccountPremium` 按 `PurchaseType=107` 调用 `LocalFastJarService.Extend` 续期 slot7；`LocalCharacterServiceCatalog` 把 slot7 映射为 `lottery_fastbreak`/364,60 资源。
- 成功判定：购买成功后 `LocalAccountPremium.Services` slot7 到期时间延长，且 N897/角色服务投影中 slot7 生效；无独立 ACK。
- 前置状态：角色有 Cera 余额（`Price=160`）、在可购买商城界面；商品/模板/资源哈希需与成品服一致。
- 建议抓包方式：**UI 商城购买 slot7 服务**被动抓包（复用 commerce 流程）；无独立 relay 目标。
- 已有成功样本：无（commerce 的 18/22/23/26/95 样本可作购买流程参考，但不覆盖 slot7 续期）。
- 风险/阻塞：不是独立协议入口；依赖商城商品配置与 Cera；`SourceHash` 固定，成品服资源不同可能拒绝；建议归并 `premium`/`commerce` 观察，不单独列抓包任务。

## 4. 别名-待合并清单（28 行）

> 目标键均为总账已有键；CSV 保留原行，仅 `备注` 标注目标键，未改总账。`当前状态` 保持 `待抓`。

### shard-01（14）
| 功能键 | 目标键 | 依据（代表文件/对应关系） |
|---|---|---|
| channelconnection | channel | 115CN 频道层 7001；S9A1 LocalEntryModule.Channel + TcpServer；与 ref ChannelHandler 同域 |
| mailbox | mail | ref 95/96/134/97/99；S9A1 LocalCommerceModule(95/96/134)+LocalMailPackets；95 已有成功样本 |
| systemmail | mail | ref 系统邮件投递；领取仍走 95/96/134；S9A1 LocalGmOperatorService.Mail/LocalGmMail |
| playerrevival | revival | ref NOTI32/ACK41；S9A1 LocalRevivalModule 40/41/42/132（32/35 等） |
| book | itemamplification | S9A1 LocalEquipmentCraftCatalog.Book = 增幅书注册表；归 LocalItemAmplification |
| channelhandoff | channel | 精灵切频道会话交接票据（op585 相关），频道层基础 |
| commercerequest | commerce | ref 商城/交易请求解析器 |
| disassemblyrecipe | avatardisassembly | S9A1 装扮分解配方/资源 |
| outbox | gmmailoutbox | S9A1 GM 邮件发件箱 LocalGmOperatorService.Outbox / LocalGmMailOutbox |
| ozmaentry | ozmaraid | 精灵 Ozma 团本入场消耗；S9A1 无该团本 |
| rosterbuilder | characterrostercn115 | 115CN S2C 2 角色列表拼装 |
| siroccodungeon | siroccoraid | 精灵希洛克团本引导/小队数据（kind10） |
| skillreset | skill | 精灵技能重置；S9A1 op483 重置 + LocalSkillResetRules |
| bladesongdungeon | bladesong | 精灵刀影之歌活动专属地下城数据 |

### shard-02（14）
| 功能键 | 目标键 | 依据（代表文件/对应关系） |
|---|---|---|
| skilltraining | skill | ref op29 技能训练；S9A1 LocalSkillsModule op29 |
| bladesongrestriction | bladesong | 精灵刀影之歌活动角色限制/专属任务 |
| cashpurchase | commerce | ref 现金商城购买（CashShopCatalog）；S9A1 LocalCommerceModule/LocalCashPayment |
| channeltable | channel | 精灵频道表解析；S9A1 LocalChannelCatalog |
| companioncontrol | companion | ref 支援佣兵配置/冻结快照；companion 子部件 |
| craft | equipmentcraft | S9A1 制作 NPC/制作目录 LocalCommerceCatalog.Craft |
| petinventory | petbag | 精灵宠物背包/列表；S9A1 petbag 存储 + LocalPetCare/LocalPetGrowth |
| preyrun | preyraid | 精灵 Prey-Isis 团本运行状态，与 GameServer.PreyRaid 同功能 |
| questhunt | quest | 精灵任务 5154 幽灵猎捕准备标记，归任务域 |
| rostercontract | characterrosterorder | ref 角色列表(S2C 2)读取语法；S9A1 LocalEntryModule.Roster |
| skillseal | magicseal | 精灵装备封印记录/耐久键迁移（兼 AvailableTp；TP 部分归 skill） |
| npcshop | npcpurchase | ref NPC 商店目录；S9A1 npcpurchase/commerce |
| seal | magicseal | 精灵装备解封(魔法封印)属性随机目录；S9A1 LocalMagicSeal |
| settlement | dungeonsettlement | ref 结算包构建器（31/34/35/37/70/72 等）；S9A1 LocalDungeonSettlementModule |

## 5. 新增-待归类清单（9 行，真实跨版本新增候选）

> 共同点：`S9A1` 与上游无实现、`跨版本新增候选=是`，且**不是**另一既有键的别名；`当前状态` 保持 `待抓`。

| 功能键 | shard | 来源 | 依据 | 建议抓包/前置 |
|---|---|---|---|---|
| onlineevent | 01 | ref | 在线事件：在线时长(2347)+骑士赛(2365)；op108/1198/1232-1235/1285-1287 | GM 开活动+PVF 资源；被动/UI；详见 new-features |
| cosmofiendwarrun | 01 | 精灵 | 超时空漩涡/之战(kind12)团本数据与流程；60 分钟/门票 | 团本协议(精灵 op667 等)；需门票/入口 |
| preyraid | 01 | 精灵 | 普雷·伊希斯团本(kind9)协议/流程；12 人 3 队 2 阶段 | 团本共用 op667/668/669/670/662/663 |
| petbead | 01 | 精灵 | 宠物宝珠规则（卡牌/等级/目标/材料）；S9A1 仅装备附魔珠 | 需宠物与宝珠/材料；无独立 opcode 确认 |
| companion | 02 | ref | 支援佣兵（来源角色快照投影）；私有 op0x7F41(PRJ1)；GM 配置 | GM + 配对 x64 helper；见报告 3.10 |
| level100gear | 02 | 精灵 | Lv100 魔法封印防具套装数据/校验（5 件套） | 与 level100capsule 不同；需 Lv100 套装/礼盒 |
| ozmaraid | 02 | 精灵 | Ozma 团本(kind8)协议/流程 | 团本共用 op667 等；入场消耗见 ozmaentry |
| siroccoraid | 02 | 精灵 | 希洛克攻坚战(kind10)协议/流程 | 团本共用 op667 等；引导数据见 siroccodungeon |
| talismanboxe | 02 | 精灵 | 护符盒奖励池/发放（普通/圣护符盒） | 需护符盒与护符；无独立 opcode 确认 |

## 6. 总账覆盖与真正未登记项

- 用 `build_feature_ledger.py` 相同的 `feature_key()` 归一化规则，对 4 套源码树（S9A1/ref/115CN/精灵之诗）逐文件比对总账 781 键：**缺键数均为 0**。
- 因此本轮未发现“文件级、总账完全未登记”的新功能文件；`新增-待归类` 用于上表“确认非别名、S9A1 无实现”的候选行。
- 发现 **2 个无独立总账键的子功能**（均属 ref `onlineevent` 服务内，且各有独立客户端 opcode）：**在线时长奖励（事件 2347）**、**骑士大赛/赛事（事件 2365）**。已写入 `agent-01-new-features.md`，建议集成者决定拆分独立键或继续并入 `onlineevent`。

## 7. 不适用（58 行）分组摘要

- **抓包/诊断/回放/输出工具（12）**：captureplaintextdecoder、goldenreplay、dungeondiagnostic、interactiondiagnostic、rawcaptureexport、rawwirecapture、starteraudit、udpendpointprobe、jsonlinesdiagnosticsink、runtimelogging、boundedconsoletextwriter、instancepath。
- **加解密/帧/编码/协议基础设施（20）**：channelinfocipher、channelsessionkey、dfocustom16cipher、dfocustom8cipher、xtealittleendiancipher、cn115cipherdispatch、legacyencoding、verificationtail、nativegamecodec、packetcodec、gameframesplitter、channelheader11、channelprotection、nativefinishedtemplate、nativeequipmentfield、actorprojection、request、gameerror、resourcepin、resource。
- **持久化/存储/模型（12）**：accountrow、charrow、auditrepository、characterwritetransaction、equipmentrepository、sessionrepository、avatarcapacity、growth、zerodurability、sqliteoption、sqliteschemamigration、sqlitewindowsloader。
- **PVF/资源解析基础设施（8）**：pvfarchiveformat、pvfdocument、pvfsection、pvfsectionkey、pvfcipher、pvffileitem、pvfpreparationcache、pvfresourceprovider。
- **启动/工具/GM 工具链（5）**：clientsourcepackage、gmapi、gmapplication、gmclientindexcommand、serverruntime。
- **其他 helper（1）**：nativecompanionevidence（companion 原生投影证据基础设施）。
- 合计 12+20+12+8+5+1 = **58**，与 CSV `检查结果=不适用` 行数一致；`channelhandoff`、`outbox` 等已归 `别名-待合并`，不在本组。

（精确逐行请以两个 shard CSV 的 `检查结果=不适用` 与 `当前状态=不适用` 为准。）

## 8. 未确认 / 阻塞 / 建议

### 8.1 未确认（静态无法判定）
1. **成品服实际装载/行为**：`生产运行时命中` 为“是”只说明内存出现同名模块/类，不等于协议已实现或客户端流程可走；本轮未访问成品服，无法确认。对 `onlineevent`、`companion`、`seal`、`skillseal`、`cashpurchase`、`npcshop`、`playerrevival`、`settlement`、`activitycontrol` 等跨版本候选，需成品服/抓包确认。
2. **跨版本 opcode 编号**：`onlineevent` 的 108/1198/1232-1235/1285-1287 来自 ref x64 档案，注释明确“与 x86 profile 不同”；成品服编号需实抓确认。精灵团本 op667-670/662/663 来自精灵源码注释，成品服是否支持未确认。
3. **115CN 协议形态**：`experiencestatecn115`(NOTI37)、`townslayerstatscn115`(S2C 2 mode1)、`creatureworldcn115` 的成品服使用情况未确认；本轮按“候选归 entry/progression/pet”静态核对，未强行合并。
4. **`channelhandoff` 的 op585** 仅在注释出现，成品服是否使用该切频道流程未确认。
5. **`fastjar` 的商城商品/资源哈希**（Commodity=100882 等）是否与成品服一致未确认；`LocalLevel100Capsule` 模板 `490016725` 是否在成品服 PVF 中可用未确认。
6. **`videocommunication` 任务/资源白名单**（3733/3734、3740/3741、NPC 2000/2001）依赖成品服 PVF 与任务状态，未确认可触发。

### 8.2 建议的后续抓包顺序（按性价比）
1. **已成功流程复用验证**（无需新前置）：`mail`/`mailbox`（95 已有样本；补 96/134/97/99 与失败分支）、`inventoryacquisition`（在 18/22/23/34/95 场景观察 N14 新物品标记）。
2. **单步、前置简单**：`equipmentdurability`(48→N14)、`potion`(44)、`experienceitem`(44/30)、`disguise`(44/211/212)、`skin` 相关；可用 relay 构造 + GM 发道具。
3. **需 GM 前置**：`playermail`(94/315/324)、`sevenbuff`/`hpmp`(897)、`skill`/`skilltraining`(28/29/483/...)、`level100capsule`(507+193)、`avatardisassembly`(202)、`avatardrill`(206)、`absoluteavatar`(1113)、`crystalcontract`(527→889)、`abaddon`(1701-1703)。
4. **UI/入口依赖强**：`videocommunication`(194/467，需任务链)、`channel`/`channelconnection`（登录/切频道被动抓包）。
5. **需先确认成品服能力**：`onlineevent`、`companion`、精灵团本（ozma/prey/sirocco/cosmofiendwar/bladesong）、`level100gear`、`petbead`、`talismanboxe`。

### 8.3 风险提示
- 所有涉及资产/角色状态的抓包（分解、合成、邮件、升级、商城购买）需先备份角色/账号，记录可回滚点。
- 不要凭“收到同 opcode 回包”或“首字节 01”单点判通过：如 48 无 ACK、211/212 无 ACK、abaddon 无 ACK、onlineevent result=4 为失败、disguise 走 N2 投影。
- 别名合并前，建议集成者复核 `seal`/`skillseal`→`magicseal`、`playerrevival`→`revival`、`settlement`→`dungeonsettlement`、`rostercontract`→`characterrosterorder`、`petinventory`→`petbag`、`craft`→`equipmentcraft` 这 6 组跨版本架构差异的边界（目标键在总账中的 `类别` 与归属 shard 不同）。
