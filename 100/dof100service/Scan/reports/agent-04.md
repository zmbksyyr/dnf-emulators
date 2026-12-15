# agent-04 第一轮静态分诊报告（shard-07 / shard-08）

- 任务：`task-4`（Gitee 协调分支 `scan/coordination-2026-12-15`）
- 分片：`shard-07`（97 行）、`shard-08`（97 行）
- 日期：2026-12-15
- 范围：只做静态分诊与源码核对；**未**启动/操作游戏、成品服、GM、数据库，**未**做网络抓包，**未**运行 git 命令。
- 产物：本报告、`Scan/reports/agent-04-new-features.md`、更新后的 `Scan/shards/shard-07.csv`、`Scan/shards/shard-08.csv`。
- 成功样本基准（`devtools-x/work/successful-protocols-20261215.json`）：当前成功 opcode 为 `18, 19, 22, 23, 26, 31, 32, 34, 95`。本报告涉及的 top / Module / Handler / Service 功能均**未**实抓；没有把任何一行写成 `通过` 或 `已有成功样本`，`已抓成功opcode` 列全部留空。

## 1. 分诊口径与统计

| 检查结果 | 含义 | shard-07 | shard-08 | 合计 |
|---|---|---:|---:|---:|
| 静态核对 | 源码已核对，能定位到 S9A1/参考实现或明确规则；尚未实抓 | 39 | 44 | 83 |
| 别名-待合并 | 明显是另一功能的命名/架构/跨版本拆分差异；备注写目标功能键 | 24 | 20 | 44 |
| 新增-待归类 | 主要存在于 refServer100/115CN/精灵之诗，S9A1 无对应实现、也无可归并主键，属跨版本新增候选 | 3 | 7 | 10 |
| 不适用 | 测试、纯基础设施、存储/加密/编解码/启动配置/诊断/传输等非独立客户端功能 | 31 | 26 | 57 |
| 合计 | | 97 | 97 | 194 |

补充口径：

- `当前状态`：仅 `不适用` 行改为 `不适用`；其余保持 `待抓`。
- `别名-待合并` 的“目标功能键”只表示**建议归并目标**，最终由集成者确认；没有改动总账。
- `新增-待归类` 的键本身已在总账中（多数 `跨版本新增候选=是`），含义是“相对 S9A1 功能集确属新增、需按新增功能归类”；真正总账缺失的主键见 `agent-04-new-features.md`。
- “未确认 opcode”均说明了检索范围（S9A1 的 `Serve100.Host` 路由、`Serve100.Protocol`、`Docs/Protocols`、`Docs/Modules`、参考源码），没有根据文件名或猜测补 opcode。

## 2. shard-07 深入项

覆盖：tasks 文件 top 10（`avatarcompound`、`communicator`、`emblemcompound`、`gm`、`pethatch`、`revival`、`uniqueavatar`、`adjustment`、`counter`、`cinematic`）+ 其余 `Module`/`Handler`/`Service`（`playerdeath`、`scene`）。

### S7-01 `avatarcompound`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalAvatarCompoundModule.cs`；规则与执行器在 `S9A1/Server/src/Serve100.Game/LocalAvatarCompound.cs`。
- 请求/opcode：C2S `1/99`（`LocalAvatarCompoundModule.cs:10`）；S2C `1/99` Accepted/Rejected，成功后追加 `0/13`（普通背包 + 装扮栏）（`:33-46`）。请求体字段由 `LocalAvatarCompoundPackets.Read` 解析，含 source/first/second/product/ability/randomStyle/kind（见 `:12-13`）。
- 建议前置状态：城镇就绪、已选中角色、背包内存在对应合成源道具（含特殊源 2683630 的内存合成分支）。
- 建议抓包方式：UI 被动抓包（装扮合成窗口）；备选 relay 构造 `1/99`，但需先以真实样本确认请求体长度。
- 已有成功样本：无（基准成功 opcode 不含 99）。
- 风险/阻塞：PVF 合成源/产物、数量与消耗规则；失败仅回 `1/99` 失败体；真实客户端 UI 行为未观察。

### S7-02 `communicator`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalCommunicatorModule.cs`；规则在 `Serve100.Game/LocalCommunicator.cs`；包体在 `Serve100.Protocol/LocalCommunicatorPackets.cs`。
- 请求/opcode：C2S `1/507`（`LocalCommunicatorModule.cs:11`），**Action=239**；请求 19 字节 `slot/list/reserved/action/arg0/arg1`；成功后发 `1/507` ACK + `0/23` Area + `0/24` Town（`:22-24`）。业务为通讯器任务道具：任务 12122、道具 10312154，使用后传送到任务场景并触发对话（`LocalCommunicator.cs:5-24`）。
- 建议前置状态：已接任务 12122 且持有通讯器道具、城镇/任务场景条件满足（`LocalCommunicatorRules.Supported`）。
- 建议抓包方式：UI 被动抓包（在任务/城镇使用通讯器道具）；注意 `1/507` 被多个模块共用，抓包必须按 Action 字段区分。
- 已有成功样本：无。
- 风险/阻塞：`1/507` 是复合分发路由（见 §4.1），若抓取到 507 需先判 Action；任务/道具前置不满足会被拒绝。

### S7-03 `emblemcompound`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalEmblemCompoundModule.cs`；`LocalEmblemCompoundPackets.cs`、`LocalEmblemCompound.cs`。
- 请求/opcode：C2S `1/256`（`LocalEmblemCompoundModule.cs:9`）；请求为多行 `(slot, template)`；S2C `1/256` + 成功时 `0/13` 背包（`:30-33`）。
- 建议前置状态：城镇就绪、选中角色、背包内存在与请求 slot/template 完全匹配的源徽章。
- 建议抓包方式：UI 被动抓包（徽章合成窗口）。
- 已有成功样本：无。
- 风险/阻塞：源徽章必须在背包且与请求一致，否则服务端先回拒绝；产物与奖励表由 PVF 目录决定。

### S7-04 `gm`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalGmModule.cs`；`Serve100.Protocol/LocalGmPackets.cs`；规则/文档 `Docs/Modules/Gm.md`、`Docs/Protocols/Gm.md`。
- 请求/opcode：C2S `1/176`（`LocalGmModule.cs:33`；`LocalGmPackets.Opcode=176`）；包体为 U32LE 长度 + 1..256 可打印 ASCII；识别 `//item`、`//quest`、`//questclear2`、`//apc`、`//kill` 五种命令。S2C：无通用成功 ACK，走已有资产/任务/死亡投影；`0x7F42`（APC 本地通知）、`0x7F43`（失败提示）为本地扩展（`LocalGmPackets.cs:12`、`Docs/Protocols/Gm.md`）。
- 建议前置状态：`Gameplay.GmAccounts` 精确授权 + 本地启动器安装 `client.localGmCommands` 桥接；`//item`/`//quest`/`//questclear2` 需城镇就绪；`//apc`/`//kill` 需角色存活且处于已加载副本房间（`Docs/Modules/Gm.md:13-22,50-52`）。
- 建议抓包方式：本轮约束**不实操 GM**，建议留待专门的 GM 通道测试；如后续要抓，需改本机 `Server/config/local.json` 并匹配启动器构建。
- 已有成功样本：无（176 不在基准成功 opcode 中）。
- 风险/阻塞：需本机配置与特定启动器；`//item` 首次发放会触发同步资源准备；GM 权限默认空名单。

### S7-05 `pethatch`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalPetHatchModule.cs`；`LocalPetHatchPackets.cs`、`LocalPetHatch.cs`。
- 请求/opcode：C2S `1/102`（`LocalPetHatchModule.cs:13`，替换原同 opcode 处理器）；请求 `(list, slot)`；S2C `1/102` + 成功时 `0/13` 宠物背包 + `0/105` 宠物/生物列表（`:23-33`）。
- 建议前置状态：城镇就绪、选中角色、背包有可孵化宠物蛋/孵化道具，对应 PVF 资源已准备。
- 建议抓包方式：UI 被动抓包（宠物孵化界面）；或 relay 构造 `1/102`。
- 已有成功样本：无。
- 风险/阻塞：依赖孵化道具与 PVF 宠物定义；失败分支只有 `1/102` 失败体；宠物数据落地需观察。

### S7-06 `revival`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalRevivalModule.cs`；`LocalDeathLifecycle.cs`；`Serve100.Protocol/LocalRevivalPackets.cs`；文档 `Docs/Modules/Revival.md`。
- 请求/opcode：C2S `1/40`（自身死亡 6B）、`1/41`（复活 2B 目标角色）、`1/42`（返回城镇）、`1/132`（选图退回）（`LocalRevivalModule.cs:16-19`）；另有 `1/{38,39,43,46,47,117}` 仅完整帧记录、不授予权威奖励（`:23-27,130-143`）。S2C：`0/32` 死亡/复活状态、`1/41` ACK、`0/14` 金币、`0/23`/`0/24` 回城投影等（`:90-128`）。
- 建议前置状态：已加载副本且角色死亡（40/41）；城镇恢复/选图状态（42/132）；准备复活币与可回滚存档（`Docs/Modules/Revival.md:3-11`）。
- 建议抓包方式：副本内死亡后被动抓包/UI（40→32→41/42）；`132` 需选图界面取消；也可用 relay 在已加载副本中构造 40/41/42，但死亡状态前置需 GM 或真实操作。
- 已有成功样本：无（基准成功 opcode 不含 40/41/42/132）。
- 风险/阻塞：需真实副本和死亡状态；死亡 10 秒后由时钟自动回城；`38/39/43/46/47/117` 在 S9A1 只是观测，不代表战斗奖励；`1/132` 过时取消在原生编解码开启时故意不回包（`:96-99`）。

### S7-07 `uniqueavatar`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalUniqueAvatarModule.cs`；`LocalUniqueAvatarPackets.cs`、`LocalUniqueAvatar.cs`。
- 请求/opcode：C2S `1/1787`（`LocalUniqueAvatarModule.cs:11`）；请求 `mode/material/first/second/target/product/ability/season`（`:32-33`）。S2C `1/1787` + 成功时 `0/1929` 能量条 + `0/13` 普通背包/装扮栏（`:50-58`）。另对既有 `1/120`/`1/143` 包裹 `0/1929` 能量条投影（`:12-27`）。
- 建议前置状态：城镇就绪、选中角色、拥有唯一时装及对应材料/升级条件。
- 建议抓包方式：UI 被动抓包（唯一时装合成/升级界面）；120/143 的能量条投影可在进城时被动观察。
- 已有成功样本：无。
- 风险/阻塞：模式对应不同槽位组合（`mode 0/1/2`）；失败仅回 `1/1787` 失败体；`120/143` 还叠加其他模块包装，抓包时注意通知顺序。

### S7-08 `adjustment`（不适用）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/AdjustmentModule.cs`；`Serve100.Protocol/AdjustmentPackets.cs`。
- 请求/opcode：C2S `0xFE/0xFF03`（class 254，opcode 65283）→ S2C `0xFF04`（65284）（`AdjustmentPackets.cs:8-9`；`AdjustmentModule.cs:12,20-23`）。仅 `TestModules.SharedBoundaryEnabled` 开启时注册（`Program.cs:221`；`AdjustmentModule.cs:9-12`）。
- 建议前置状态：测试配置 `TestModules.SharedBoundaryEnabled=true`；非 DNF 客户端协议。
- 建议抓包方式：不适用（由单测/合成向量覆盖；`CounterTests` 等）。
- 已有成功样本：无（非生产功能）。
- 风险/阻塞：不是成品服客户端功能，抓包无意义；标记不适用。

### S7-09 `counter`（不适用）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/CounterModule.cs`；`Serve100.Protocol/CounterPackets.cs`；`Docs/Protocols/Registry.json` 标 `TEST_ONLY`。
- 请求/opcode：C2S `0xFE/0xFF01`（65281）→ S2C `0xFF02`（65282）（`CounterPackets.cs:6-9`；`CounterModule.cs:23,33`）。仅 `TestModules.CounterEnabled` 开启（`Program.cs:221`）。
- 建议前置状态：测试配置开启；合成测试契约，不声明原生客户端 opcode。
- 建议抓包方式：不适用（单测覆盖）。
- 已有成功样本：无。
- 风险/阻塞：非生产客户端功能。

### S7-10 `cinematic`（新增-待归类）
- 来源/代表文件：`devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.Cinematic.cs`；派发在 `.../Network/Handlers/GameHandler.cs:974`。
- 请求/opcode：refServer100 C2S `1/1417`（`GameHandler.cs:974` `case 1417`）；包体 0..2 字节（2 字节时按 U16LE cinematic id，0 字节时 `cinematic=unknown`），条件为当前角色已加载副本 run 且 Phase 为 Dungeon/DungeonLoading（`GameHandler.Cinematic.cs:9-28`）。**仅记录日志，不 ACK、不保存、不推进场景**。S9A1 检索 `Serve100.Host` 路由、`Serve100.Protocol`、`Docs/Protocols`：未发现 1417 路由（`S9A1` 无命中）。
- 建议前置状态：副本内、当前 run 有效、加载/战斗阶段；用于跳过剧情。
- 建议抓包方式：UI 被动抓包（副本内跳过剧情动画），观察成品服是否收到/回包 1417。
- 已有成功样本：无。
- 风险/阻塞：非权威功能，客户端可能不依赖回包；成品服是否支持 1417 未确认；跨版本新增候选，需与 `dungeoncinematicbinding`/`questcinematic` 区分（后者是 S9A1 侧剧情数据/任务电影流程）。

### S7-11 `playerdeath`（别名-待合并 → `death`）
- 来源/代表文件：`devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.PlayerDeath.cs`；时钟启动 `GameHandler.cs:41`。
- 请求/opcode：无独立 C2S 路由。死亡由 `1/40` 上报后进入状态，250ms `DeathReturnClock` 计时，经 `SceneService.ReturnExpiredPlayerDeath` 触发回城（`GameHandler.PlayerDeath.cs:10-43`）。
- 建议前置状态：副本内角色死亡、等待 10 秒超时；或 `AllowsAutomaticDeathReturn` 生效。
- 建议抓包方式：被动抓包/UI：副本内死亡后等待超时，观察是否自动回城（1/40 → N32 → 23/24）。
- 已有成功样本：无（40/41/42/132 均无成功样本）。
- 风险/阻塞：refServer100 为独立时钟实现；S9A1 已由 `LocalDeathLifecycle` + `LocalRevival` 承担同一机制（`death`/`revival` 键），`playerdeath` 与 `death` 属跨版本架构差异，建议合并到 `death`；需成品服实测确认采用哪套，且超时场景耗时。

### S7-12 `scene`（不适用）
- 来源/代表文件：`devtools-x/ref/Server100/Server/Serve100/Game/Session/SceneService.cs`。
- 请求/opcode：**未发现独立 C2S opcode**。已查 refServer100 的 `Network/Handlers/GameHandler*.cs` 派发与 `SceneService.cs`：它是场景/死亡/回城/队伍投影的内部状态服务，由 40/41/42/72/35/36/1418 等处理器和时钟调用。
- 建议前置状态：无独立入口；随 `revival`/`dungeon`/`town` 流程间接验证。
- 建议抓包方式：不单独抓包，通过死亡/回城/切图场景覆盖。
- 已有成功样本：无。
- 风险/阻塞：纯内部服务，无法独立抓包判定；标记不适用；其覆盖由 `revival` 等项承担。

## 3. shard-08 深入项

覆盖：tasks 文件 top 10（`avatarconversion`、`containercoupon`、`equipmentcraft`、`goldexpansion`、`petrename`、`rubytreasure`、`uniqueavataraction`、`buffregistration`、`dungeoncombat`、`clientevent`）+ 其余 `Module`/`Handler`/`Service`（`questnavigation`、`shop`）。

### S8-01 `avatarconversion`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalAvatarConversionModule.cs`；规则 `Serve100.Game/LocalAvatarConversion.cs`；包体复用 `LocalQuestTicketPackets.cs`。
- 请求/opcode：**不是独立 opcode**：拦截 `1/507` 且 **Action=65**（`LocalAvatarConversionModule.cs:11,27`）；非 65 透传给内层。请求为 19 字节 `slot/list/reserved/action/arg0/arg1`（`LocalQuestTicketPackets.Read`）；`arg0` 为目标 list，`arg1` 为装扮槽。S2C 成功 `1/507` ACK + `0/13` 背包/装扮栏；失败 `1/507` 失败体 + `0/488` 公告（`:43-66`）。
- 建议前置状态：城镇就绪、存活城镇角色、变更券明确列明所选装扮（服务端会校验“Change ticket does not list the selected avatar”等）；`arg1 <= ushort.MaxValue`。
- 建议抓包方式：UI 被动抓包（使用装扮变更券）；507 共用路由，必须按 Action=65 过滤。
- 已有成功样本：无。
- 风险/阻塞：507 分发链顺序敏感（通信器/任务券/疲劳/胶囊/光环/装扮变更券共用）；需真实变更券与目标装扮；失败会带 488 公告。

### S8-02 `buffregistration`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalBuffRegistrationModule.cs`；`LocalBuffRegistrationPackets.cs`、`LocalBuffRegistration.cs`。
- 请求/opcode：C2S `1/1421`（`LocalBuffRegistrationModule.cs:18`）；请求 `(skill/part/list/slot)`；成功后回 `1/1421`，并在同一发送序列里用 `0/1361` 重置并恢复登记选择（`:22-29,44-49`）。失败回 `1/1421` 失败体 + `0/488` 提示（`:51`）。模块还对既有路由包一层投影：角色/资产 revision 变化或 `1/19`/`1/20` 后补发 `0/1360`/`0/1361`（`:55-76`）。
- 建议前置状态：城镇就绪、角色存活且 `Initialized`、所选技能已学且等级>0、装备在背包或穿戴栏；需 `Gameplay` 已加载。
- 建议抓包方式：UI 被动抓包（BUFF 强化登记界面）；进图/换装场景可被动观察 1360/1361 投影。
- 已有成功样本：无。
- 风险/阻塞：前置（技能+装备）严格；投影与 `1/19`、`1/20` 耦合，需要完整流程样本；失败有 488 提示。

### S8-03 `containercoupon`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalContainerCouponModule.cs`；`LocalContainerCouponPackets.cs`。
- 请求/opcode：C2S `1/400`（金库容器券，`cargo=true`）与 `1/422`（普通背包容器券，`cargo=false`）（`LocalContainerCouponModule.cs:10-11`）；请求仅 1 个 `ushort slot`。S2C：`1/400` ACK（仅400）+ `0/13` 普通背包；`400` 还发 `0/13` 金库（`:22-29`）；`422` **无 ACK 消费者**，只发 `0/13` 容量/背包投影（`:22-24` 注释）。
- 建议前置状态：城镇就绪、选中角色、持有对应扩容/容器券（金库或背包），背包可容纳。
- 建议抓包方式：UI 被动抓包（使用扩容券）；首轮重点抓 `1/400`（有 ACK），`1/422` 以 `0/13` 结果判定。
- 已有成功样本：无。
- 风险/阻塞：`422` 无 ACK，成功判定不能只看 opcode 回包；需确认客户端是否还会发 400。

### S8-04 `dungeoncombat`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalDungeonCombatModule.cs`；协议 `LocalDungeonPackets.cs`；参考 `devtools-x/ref/Server100/.../DungeonCombatService.cs`。
- 请求/opcode：C2S `1/39`（怪物死亡上报，`LocalDungeonCombatModule.cs:14-20,175-201`）；`1/37` 加载投影（`:16-17,22-43`）。成功后（NativeGameCodec 开启）先回 `1/39` 8 字节成功 `[1,0,0,0,0,0,0,0]`，再按结果发 `0/38` 死亡/掉落、`0/37` 经验/等级、任务投影、`0/31` 等（`:189-249`）。
- 建议前置状态：已进入副本且当前房间已加载（`LocalDungeonPhase.Ready`）、角色存活、`Gameplay.ClientDelegatedCombatEnabled` 开启、客户端委托战斗；GM `//kill` 也复用该链路（`LocalGmModule.cs:74-85`）。
- 建议抓包方式：主通道 UI/被动抓包（副本内正常击杀怪物，观察 C39→ACK39→N38/N37）；relay 构造 39 需严格匹配 actor/owner key 与当前 run，风险高。
- 已有成功样本：无（39 不在基准成功 opcode 中）。
- 风险/阻塞：依赖客户端委托战斗与真实击杀；伪造/错配 39 会被拒；宽被动对象/actor 0 有特殊投影规则（`:206-220`）；`refServer100` 有 `DungeonCombatService` 可作实现对照，但不替代成品服抓包。

### S8-05 `equipmentcraft`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalEquipmentCraftModule.cs`；`LocalEquipmentCraftPackets.cs`（`UpgradeOpcode=80, ForgeOpcode=430, BeadOpcode=272, AmplifyBookOpcode=205, ExpertEnchantOpcode=593, RemodelOpcode=1734`）；规则/执行器 `Serve100.Game/LocalEquipmentCraft*.cs`；文档 `Docs/Modules/Equipment.md`。
- 请求/opcode：C2S `1/{80,430,272,205,1734}`（`LocalEquipmentCraftModule.cs:10`）：
  - `80` 强化/增幅/券（method 0=Reinforce、1=Amplify、其他=Ticket），ACK `1/80` + `0/14` 增量 + `0/13/0/14/0/2`（`:30-38,49-72`）；
  - `430` 锻造，ACK `1/430` + 完整 `0/13`/`0/14`/`0/2`（`:45-46,74-79`）；
  - `272` 单颗宝珠附魔，先发完整背包/穿戴投影再 `1/272` ACK（`:46,77-80`）；
  - `205` 增幅书（amplification book，`ReadAmplifyBook`；action 2 为随机升级并带显示名），ACK `1/205` + `0/14`/`0/2` 等（`:39-44,68-71`；`LocalEquipmentCraftPackets.cs:64-74`）；
  - `1734` 智慧产物改造，ACK `1/1734` + `0/14` 等（`:30-38,49-72`）。
  - 常量 `ExpertEnchantOpcode=593` 已定义但**未**在 Routes 注册（`:10` 只注册 5 个；已查 `LocalEquipmentCraftModule.cs`、`LocalEquipmentCraftPackets.cs`）。
- 建议前置状态：城镇就绪、可见且具有对应功能的 NPC（upgrade/amplify/forge/enchant 等，见 `Docs/Modules/Equipment.md` 打造表）、目标装备满足满耐久/无异次元属性/分组等条件、金币与材料充足。各类前置不同。
- 建议抓包方式：UI 被动抓包分别覆盖 5 条链路（强化/增幅、锻造、附魔、附魔书、改造）；relay 构造需按各自请求格式与资源状态，工作量大。
- 已有成功样本：无（80/430/272/205/1734 均不在基准成功 opcode 中）。
- 风险/阻塞：五条链路资源/前置复杂；`205` 失败用共享背包错误码 17、其余多为 19（`:84`）；`593` 未路由；`1734` 与 `0/1734` 完整快照投影（`Docs/Modules/Equipment.md`）需注意。

### S8-06 `goldexpansion`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalGoldExpansionModule.cs`；`LocalGoldExpansionPackets.cs`；文档 `Docs/Protocols/GoldExpansion.md`；`Serve100.Game/LocalGoldExpansion*.cs`。
- 请求/opcode：C2S `1/972`（14 字节：13 字节未知前缀原样保留，最后 1 字节目标阶段；`LocalGoldExpansionModule.cs:32,38`；`Docs/Protocols/GoldExpansion.md:5-8`）。S2C 成功 `1/972`（6 字节 `01/stage/result=0`）、失败 `1/972`（8 字节，result=1 金币不足/4 其他）、状态 `0/938`（1 字节 stage）+ 成功时 `0/13` 钱包（`.cs:44-50`；Git 文档 `:9-14`）。`1/120`/`1/143` 首次进城加载时附带 `0/938`（`:8-27`）。
- 建议前置状态：城镇就绪、选中角色且等级≥60、阶段<8、金币足够（每次 500 万）；`Docs/Protocols/GoldExpansion.md:14-16`。
- 建议抓包方式：UI 被动抓包（金币携带上限扩充窗口）；可先观察进城的 `0/938`，再点扩充。
- 已有成功样本：无（972/938 不在基准成功 opcode 中）。
- 风险/阻塞：请求 14 字节、未知 13 字节前缀不能改写；结果按 stage/result 严格判定；需足够金币与等级；972 与 938 的发送时序按消费者接入，未取得原线上完整交换。

### S8-07 `petrename`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalPetRenameModule.cs`；`LocalPetRenamePackets.cs`、`LocalPetRename.cs`。
- 请求/opcode：C2S `1/100`（`LocalPetRenameModule.cs:12`，替换同 opcode 原处理器）；请求 `(slot, kind, name)`；S2C `1/100` ACK + `0/101` 改名 + `0/105` 生物列表 + `0/13` 宠物背包（`:22-36`）；ACK 先于后续状态（`:33` 注释）。
- 建议前置状态：城镇就绪、选中角色、目标宠物在宠物栏（代码定位 `Location==3 && Slot==26`）、持有改名券；名称符合长度/字符规则。
- 建议抓包方式：UI 被动抓包（宠物改名界面）；建议先记录当前宠物/券状态，再改名。
- 已有成功样本：无。
- 风险/阻塞：需改名券与目标宠物位置；名称校验/敏感词未在源码中确认；ACK 后客户端回调依赖旧来源数量（`:33` 注释）。

### S8-08 `rubytreasure`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalRubyTreasureModule.cs`；`LocalRubyPackets.cs`；文档 `Docs/Protocols/RubyCurse.md`。
- 请求/opcode：C2S `1/1719`（领取，20 字节 5×I32 来源索引；`LocalRubyTreasureModule.cs:12,48`）与 `1/1875`（合成/查询，24 字节；`:13,20`）。S2C `1/1719`/`1/1875` 结果 + `0/1738` 宝匣列表 + `0/14` 背包增量（领取时）（`:57-70`）。零数量查询只发 `0/1738`，不发成功 ACK（`:35-37`；`RubyCurse.md:10-13`）。
- 建议前置状态：角色已进入/拥有红玉宝匣楼层进度与宝箱来源、在线；领取需有可领宝箱，合成需有效来源与数量 1..5。
- 建议抓包方式：UI 被动抓包（红玉宝匣领取/合成窗口）；建议先被动记录 `0/1738` 与来源列表。
- 已有成功样本：无（1719/1875/1738 不在基准成功 opcode 中）。
- 风险/阻塞：1719/1875 与 `rubycurse` 楼层/入场规则联动；来源索引范围 0..99 且不重复；零数量查询与合成成功演出需区分。

### S8-09 `uniqueavataraction`（静态核对）
- 来源/代表文件：`S9A1/Server/src/Serve100.Host/LocalUniqueAvatarActionModule.cs`；`LocalUniqueAvatarActionPackets.cs`、`LocalUniqueAvatarAction.cs`。
- 请求/opcode：C2S `1/1786`（`LocalUniqueAvatarActionModule.cs:10`）；请求 1 字节 action；成功时发 `0/2` Mode0 角色外观投影（`:39-44`）；失败回 `1/1786` 失败体（`:45`）。
- 建议前置状态：`NativeTownProfile140=true`（服务端/启动器 profile 匹配）、城镇内角色、拥有对应唯一时装（action 2/3 会预加载装扮 0..7 槽）。
- 建议抓包方式：UI 被动抓包（唯一时装动作/展示切换）；需匹配的启动器 profile，否则服务端直接拒绝。
- 已有成功样本：无。
- 风险/阻塞：强依赖 `NativeTownProfile140`；动作值 2/3 需要准备装扮资源；纯外观状态。

### S8-10 `clientevent`（别名-待合并 → `dungeonsettlement`）
- 来源/代表文件：`devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.ClientEvents.cs`；派发 `GameHandler.cs:777`。
- 请求/opcode：refServer100 C2S `1/1426`（空体；`GameHandler.cs:777` `case 1426: RecordCardSkip`）；仅记录“卡牌动画跳过”，**无 ACK、不推进场景**；条件：当前 run 有效、已提交结算且存在 `CardReward`/免费奖励（`GameHandler.ClientEvents.cs:8-23`；注释说明原生在奖励 UI 发空 1426 前发 op71，随后发 op72）。S9A1 检索 `Serve100.Host` 路由/`Serve100.Protocol`/`Docs`：**无 1426 路由**。
- 建议前置状态：副本结算阶段、免费翻牌已提交、卡牌奖励 UI 已打开（客户端触发 71/1426/72 序列）。
- 建议抓包方式：UI 被动抓包（通关翻牌时点“跳过/继续”），同时观察 71/1426/72 顺序。
- 已有成功样本：无。
- 风险/阻塞：`1426` 是跨版本候选且无常驻业务状态；S9A1 的卡牌流程由 `LocalDungeonSettlementModule`（1/71、1/72、1/117 等）承载，是否要补 1426 需成品服实测确认客户端是否发送；建议归并到 `dungeonsettlement`，或由集成者按新增候选登记。

### S8-11 `questnavigation`（别名-待合并 → `dungeonsettlement`）
- 来源/代表文件：`devtools-x/ref/Server100/Server/Serve100/Network/Handlers/GameHandler.QuestNavigation.cs`；派发 `GameHandler.cs:724`。
- 请求/opcode：refServer100 由 C2S `1/72` 且退出选项 `(A=1,B=3)` 触发 `NextQuestSettlement`（`GameHandler.cs:720-724`；`QuestNavigation.cs:8-58`）；无独立 opcode。内部按主线任务/同区域/结算状态分别走 `OpenNextQuestSelector`（开下一任务选择器）、请求任务继续或回城。S9A1 中 `1/72` 同由 `LocalDungeonSettlementModule` 处理（`LocalDungeonSettlementModule.cs:14-16`）。
- 建议前置状态：副本结算完成、已提交结算选项、当前主线任务/区域状态满足；客户点“下一任务”按钮（结算 `1/72` 选项 1,3）。
- 建议抓包方式：UI 被动抓包（通关结算页点“下一任务”/继续），观察 1/72 及后续选择器/进图包。
- 已有成功样本：无（72 不在基准成功 opcode 中）。
- 风险/阻塞：refServer100 分支复杂（同区域/跨区域/无主线/已提交选项 1/2）；与任务、进图、回城投影耦合；建议并入 `dungeonsettlement`（与 `quest` 联动），不单独抓包。

### S8-12 `shop`（别名-待合并 → `commerce`）
- 来源/代表文件：`参考源码/115CN服务端源码/src/115CN.Game/Services/ShopService.cs`；`.../115CN.Protocol/Official/ShopPacketsCn115.cs`；参考 `devtools-x/ref/Server100/.../CharacterService.Shop.cs`、`GameHandler.cs:764-773`。
- 请求/opcode：115CN 官方商店协议 CMD21 买入（24B：模板/数量/NPC/actor/category/reserved；ACK 240B）与 CMD22 卖出（`ShopPacketsCn115.cs:5-14`）；refServer100 对应 C2S `1/707` 购买次数、`1/21` 买入、`1/22` 卖出（`GameHandler.cs:764-773`）；S9A1 由 `commerce` 的 `1/21`、`1/22` 及 `1/18/23/26/64/95/96/134/160/217/305-308/393/510` 承载（`LocalCommerceModule.cs:73`）。**S9A1 没有独立 `707` 路由字面量**；已查 `LocalCommerceModule.cs` 与 `Serve100.Host` 路由，`707` 仅见 refServer100（S9A1 购买次数可能走其他投影，未确认，需实测/进一步检索）。
- 建议前置状态：城镇、NPC 商店可见（或点券商城）、金币/物品足够、背包可容纳。
- 建议抓包方式：UI 被动抓包（NPC 商店买入/卖出）；S9A1 已有 `22` 成功样本（commerce 基准），但商店买卖整体仍需按 100CN 实际字段补齐；115CN 字段布局（24B 买/240B ACK）**不能**直接套用到 100CN。
- 已有成功样本：**间接**：基准中 `22`（卖出）已在 commerce 下成功；`shop` 本身未按独立 opcode 验证。
- 风险/阻塞：跨版本字段布局差异大（115CN vs 100CN）；`1/707` 在 S9A1 未确认；需以成品服抓包为准；建议并入 `commerce`。

## 4. 跨分片发现

### 4.1 `1/507` 多动作共用路由（重要）
S9A1 的 `1/507` 不是单一功能，而是 19 字节 `slot/list/reserved/action/arg0/arg1` 的复合分发；`Program.cs:351-364` 按包装顺序叠加，各包装只处理自己的 Action，其余透传内层（`LocalQuestTicketModule.cs:30`、`LocalLevel100CapsuleModule.cs:20`、`LocalFatigueItemModule.cs:22`、`LocalAuraSkinModule.cs:27`、`LocalAvatarConversionModule.cs:27`）：

| Action | 功能键 | 处理模块 | 备注 |
|---:|---|---|---|
| 239 | `communicator` | `LocalCommunicatorModule`（最内层） | 通讯器任务道具 10312154/任务 12122 |
| 77/101/110/130 等 | `questticket` | `LocalQuestTicketModule`（507/1422） | 任务券动作；0/507 外还有 1422 预览 |
| 193 | `level100capsule` | `LocalLevel100CapsuleModule` | 100 级胶囊 |
| 58 | `fatigueitem` | `LocalFatigueItemModule` | 疲劳药/道具 |
| 230 | `auraskin` | `LocalAuraSkinModule.PetUseRoutes` | 宠物光环/皮肤券 |
| 65 | `avatarconversion` | `LocalAvatarConversionModule` | 装扮变更券 |

**分诊影响**：抓 `1/507` 的包必须记录 `Action` 并与上述模块对应；`communicator` 与 `avatarconversion` 的 `检查结果` 不能只看 507 回包，要看 Action 与回包/投影组合。`LocalCommunicatorPackets.Read` 只接受 Action=239 的精确字段（`:10-11`），其他 Action 由对应包装解析。

### 4.2 S9A1 未接的参考服 opcode
- `1/1417`（cinematic）：refServer100 仅记录不回复；S9A1 无路由（检索 Host/Protocol/Docs 无命中）。
- `1/1426`（clientevent 卡牌跳过）：refServer100 仅记录不回复；S9A1 无路由；S9A1 卡牌流程由 `LocalDungeonSettlementModule` 的 71/72/117 承载。
- `426`/`521`（精灵之诗 `InformNoticePackets` 第二次公告）：S9A1 无路由；S9A1 公告统一走 `0/488`（`LocalServerNoticePackets.Opcode`）。
- refServer100 `GameHandler.cs:779-783` 把 `1928/1270/1930/217` 列为“无本地回复的后台上报”；S9A1 中 `1270/1928/1930` 由 `GoldenReplay.cs:9,18` 作为心跳集合处理，`1930` 还出现在 `LocalFateRules.AuxiliaryReportOpcodes`；`217` 在 S9A1 是 `LocalEquipmentRepairPackets.ReadAll`（全修，`LocalCommerceModule.cs:73,90`）。**`217` 跨版本语义冲突**，抓 `repair`/全修时需确认成品服行为。

### 4.3 别名合并清单（44 项）
- shard-07（24）：`playerdeath→death`、`absoluteavatarcompound→absoluteavatar`、`accountcargoitem→accountcargo`、`blackcrowrun→blackcrow`、`characterrostercn115→entry`、`cosmofiendentry→cosmofiendwar`、`disassembly→disassemblyrecipe`、`equipmentcontract→equipment`、`exilerun→exile`、`fateboxe→fatebox`、`informnotice→servernotice`、`itemrowcn115→itemcore`、`medaldaphne→medal`、`oculusrun→oculu`、`premiumcontract→premium`、`questcollectiondrop→questdrop`、`questreward→quest`、`siroccochallengedungeon→siroccochallenge`、`skillpurchasecn115→skill`、`specialentry→entry`、`stormmaterial→stormlane`、`townparty→party`、`usage→giftboxe`、`pvfworld→world`。
- shard-08（20）：`clientevent→dungeonsettlement`、`questnavigation→dungeonsettlement`、`shop→commerce`、`characterrosterorder→entry`、`clonepetidentity→admin`、`dungeoncount→dungeonspecialrewardcount`（待评估）、`equipmentinstancefield→equipment`、`experienceprogression→progression`、`gift→giftboxe`（待确认）、`initialskillinfocn115→skill`、`jadeinventory→miang`、`preyentry→preyraid`、`questessence→quest`、`roleselectioncn115→entry`、`siroccochallengerun→siroccochallenge`、`storydrop→dungeondrop`、`townslayerentitycn115→actorprojection`、`dungeonreward→dungeondrop`（组）、`repair→equipmentrepair`、`petartifact→specialasset`。

其中属于“同一功能跨版本命名/拆分”的高置信合并：`absoluteavatarcompound`、`fateboxe`、`usage`、`accountcargoitem`、`shop`、`repair`、`storydrop`、`itemrowcn115`、`initialskillinfocn115`、`skillpurchasecn115`、`townslayerentitycn115`、`clonepetidentity→admin`、`playerdeath→death`。
属于“子文件/资源层拆分”的合并：`equipmentcontract`/`equipmentinstancefield`、`experienceprogression`、`questreward`/`questessence`、`jadeinventory`、`petartifact`、`disassembly`。

### 4.4 跨版本新增候选（10 项，检查结果=`新增-待归类`）
- shard-07：`cinematic`（refServer100 1417）、`awakeningcn115`（115CN 觉醒/成长位协议 2177）、`combat`（refServer100 战斗资源目录）。
- shard-08：`auctionhouse`（精灵之诗自建拍卖行/金币寄售，源码自注 opcode 未实测）、`awakeningdialogue`（觉醒对话任务 6420-6423）、`bladesong`（刃影之歌）、`cosmofiendwar`（超时空漩涡/之战团本）、`miang`（未央幻境/辟邪玉）、`raidinvite`（团本邀请）、`worldtreestory`（世界树剧情任务 9758/9759）。

这些键已在总账中（均为 `跨版本新增候选` 或 `生产独有` 相关），分诊结论是“相对 S9A1 确属新增、无同名主键可并”，建议集成者按新增功能组归类（`blackcrow*`、`cosmofiend*`、`sirocco*`、`prey*`、`bladesong*`、`miang`+`jadeinventory`、`awakening*`）。真正的总账缺失主键见 `agent-04-new-features.md`。

### 4.5 不适用（57 项）概览
- 测试/启动器/诊断：`adjustment`、`counter`、`dungeonpaidcardrewardcatalog`、`entryhost`、`diagnostictestaccess`、`backgroundstub`、`disconnectnotice`、`captureframeprojection`、`capturepacketdisplay`、`requestperformance`、`wiretrace`、`serverlog`、`clientlaunchpreparation`、`releasedatabaseseed`。
- 存储/持久化：`assetrow`、`battlepassprogress`、`oculusbinding`、`petbag`、`petconsumable`、`oculuslegacy`、`assettemplate`、`carrying`、`accountrepository`、`skillrepository`、`gamedatabase`、`sqlitemigration`。
- 协议/加密/传输/资源基础：`channelframe`、`channelserver`、`framedecodeexception`、`channelframesplitter`、`channelserverframe16`、`frameaccumulator`、`tcpserver`、`packet`、`itemcore`、`client100envelope`、`clientworlddata`、`xor32cipher`、`dfoblowfishcipher`、`xteabigendiancipher`、`pvfarchive`、`pvf115container`、`pvfcontentsource`、`pvflayout`、`pvfdecryptor`、`pvf115keymaterial`、`pvfctptable`、`pvfscriptdecoder`、`officialtemplate`。
- 配置/安全/内部服务：`appconfig`、`serverconfig`、`serveroption`、`contract`、`passwordhasher`、`gameservice`、`scene`、`partyudp`。

## 5. 阻塞与未确认

1. **无实际抓包**：全部 194 行均未进入成品服验证；`已抓成功opcode` 为空，`证据` 为空。任何“是否接收/回包”的结论都只是静态推断或参考服行为。
2. **成品服运行时模块命中未复核**：本轮按约束未连接成品服，`生产运行时命中=是` 的行（如 `avatarcompound`、`communicator`、`gm`、`containercoupon`、`equipmentcraft` 等）仅沿用总账标记，未独立确认。
3. **跨版本 opcode 冲突**：`217`（S9A1 全修 vs refServer100 后台上报无响应）需成品服实测；`1/507` 共用动作需按 Action 抓包；`1417`/`1426`/`426`/`521` 在 S9A1 无路由，是否为成品服实际所需待确认。
4. **`1/707` 购买次数**：S9A1 Host 路由中未定位到字面量 `707`（仅在 refServer100 出现），`shop` 的购买次数投影未确认，已如实标注。
5. **别名目标待集成者确认**：`playerdeath→death`、`dungeoncount→dungeonspecialrewardcount`、`gift→giftboxe`、`informnotice→servernotice`、`dungeonreward→dungeondrop`、`equipmentcontract/equipmentinstancefield→equipment` 为基于文件职责/调用关系的建议，最终以集成者核对为准。
6. **无法静态确认的客户端行为**：所有按钮/UI/动画/回包消费均为 `NOT_OBSERVED`；文档中已有的 REA/Ghidra 结论未在本轮重新分析。
7. **GM/DB/网络约束**：未运行任何游戏、成品服、GM、数据库或抓包命令；未运行 git；没有原始抓包/玩家库/密钥进入 Git。
