# 亡者峡谷·眩惑之塔首层与祭坛目录

本模块接管 worldmap100（`WorldMap/Towers.wdm`）中此前只接入无相冥渊的 gate100 目录，新增：

- 眩惑之塔 7601 的**静态首层**选择/进入许可，复用现有通用副本加载、战斗清房与回城流程。
- 无尽祭坛 11006、极限的祭坛 11007 的**只读目录条目**。二者可被服务端识别、列名并给出真实资源元数据，但仍不授予选择或进入许可。

灵魂之冢 337 见 [SpiritHeaven](SpiritHeaven.md)、悲叹之塔 5115 见 [GriefTower](GriefTower.md)、冥灵之塔 100002473 见 [GraveTower](GraveTower.md)；本模块只覆盖眩惑之塔与祭坛，不声称它们可用。

## 资源与静态策略

- `worldmap100 [dungeon]` 的 `id -1` 普通行是目录成员资格的唯一来源；缺失某个条目时只跳过该条目，不会为它猜造定义。
- 眩惑之塔参数来自只读 `etc/towerofdazzlement.etc`：`[max layer] 7`、`[base layer dungeon index] 7601`、`[dungeon list]` 三元组（变体 id、类型、权重）。服务端校验 7601 是唯一一条类型 0 的基础变体，且所有 `Map/TowerOfDazzlement/` 地图都通过 `[dungeon]` 反向绑定到一个列表变体。
- `Dungeon/Towers/TowerOfDazzlementNormal01.dgn` 的文本没有 `[map specification]`；真实房间由反向绑定的地图给出：基础变体 7601 使用 450001（`BB BB`，起点）与 450002（`EE EE`，Boss）。服务端只在内存中为这两个已核实地图补写两行 `[map specification]`，再交给现有 `ParseDefinition`，不修改 PVF。
- 本服确定性策略：按 dungeon id 升序取第一个类型 0、两张地图完整、可被通用解析器无改写构造的变体；当前 PVF 下即 7601。原生逐层随机变体、权重与类型 1/2 的后续层均未实现。
- 定义结果（实际 PVF）：2 房间、最低 95 级、`basis level` 95、`limit party count` 1、`[no fatigue]` 且 `enter without fatigue 1`；`EntryFatigueCost=0`、`RoomFatigueCost=0`；无任务连接、无可选难度（请求 difficulty 0 / challenge stage 0）。
- 目录中两个祭坛的元数据直接读真实 DGN/MAP：无尽祭坛最低 60、basis 60、地图 16351/16352/16353（`[blood monster]`）；极限的祭坛最低 65、basis 70、地图 17030（`[ultimate monster]`）。DGN 元数据或波次语法与预期不符时拒绝构建，不静默降级成可进入。

## 准入与通用流程

- `LocalValleyTowerRules.Gate = 100`；只有 7601 是 `Enterable`。`Allowed` 要求角色玩法已初始化且等级不低于 95；这只决定 gate100 的目录许可，实际进入仍由现有 `LocalDungeonExecutor` 复验城镇入口、角色 revision、资产与 owner。
- `LocalDungeonCatalog.AvailableForCharacter(100, character)` 只返回 7601（且只在 `Allowed` 成立时）；`GetForCharacter(100, 7601, …, 0, …, 0, …)` 返回静态定义；错误 gate、难度、挑战阶段或未初始化角色返回空。
- C1/15 选择 7601 后走原选择器；C1/16 进入走原 `LocalDungeonEnterCommand`：原入口匹配、原 owner/资产 prepared 事务、原加载回包与 actor 分配。没有新增协议 opcode、没有为亡者峡谷另写成功包或伪造字段。
- 角色、副本 run、actor 与结算仍只有现有 `LocalDungeonState`/资产 owner，不新增亡者峡谷持久状态、计时器、队列或后台任务。死亡、复活、C1/37 加载、移动、清房与 C1/46 结算沿用既有流程；正常回城仍走既有回城事务与城镇位置确认。
- 本切片未验证真实 TCP 帧或客户端表现。抓包只证明了 337/5115 的线上响应；7601/11006/11007 没有成品服成功样本，因此本模块属于**本服按 PVF 资源与既有通用流程推断的实现**，不能作为原生线上行为已证实的依据。

## 未闭合边界

- 眩惑之塔只进入固定的两房间首层；没有 7 层推进、逐层变体/权重、下一层入口、层间奖励或失败层数记录。进入后正常清完两房间会走普通副本结算（按现有 PVF 的普通经验/掉落/翻牌规则），不会发放眩惑之塔专属基础奖励材料 10307465、开槽钥匙 10307466 或七层宝库。
- 11006/11007 的 `[blood monster]` / `[blood phase time]` 与 `[ultimate monster]` / `[ultimate phase time]` 是独立波次生成与计时语法，现有通用解析器不读取。若直接加载，服务端不会生成波次怪物，玩家会被留在无法自清的空房；因此本切片明确不开放二者进入。`AvailableForCharacter` 不包含它们，`GetForCharacter` 返回空，直接 C1/15/16 会被既有流程拒绝（选择器打开可返回拒绝，不产生 Selector/Loading 状态或消耗）。
- 11006 的起点 `(0,0)` 在 DGN 的 `[map specification]` 中没有地图行，本身也不能用通用起点房规则表示。
- 目录目前只服务 gate100 的目录/准入查询（`LocalDungeonCatalog.ValleyTowerDirectory`），没有新增 GM 命令、目录协议或客户端 UI。

## 实现位置与验证

- 规则：`Server/src/Serve100.Game/LocalValleyTower.cs`
- 资源构建：`Server/src/Serve100.Infrastructure/Resources/LocalDungeonCatalog.ValleyTowers.cs`；`LocalDungeonCatalog` 只增加快照字段、目录访问器以及 gate100 的 `Get`/`AvailableForCharacter`/`GetForCharacter`/`PreparedDefinitions` 挂接。
- 测试：`Server/tests/Serve100.Tests/ValleyTowerTests.cs`（规则、实际 PVF 目录与拒绝向量）与 `LocalDungeonSettlementTests.ValleyTower.cs`（用现有 `LocalDungeonExecutor` 实际执行：选择 0→选择 7601→C1/16→加载→清首房→移动到 Boss 房→清 Boss 房并得到 `DungeonCleared`；祭坛选择/进入被拒且不改 run）。
- 验证口径：上述 `ValleyTowerTests` 为 `full` 套件用例（需要只读 `Server/Data/Pvf/Script.pvf`）；客户端 UI 与真实 TCP 为 `NOT_OBSERVED`，真实物品/经验/翻牌结果未逐项核对。
