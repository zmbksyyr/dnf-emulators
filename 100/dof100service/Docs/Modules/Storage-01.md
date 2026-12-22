# 存储与事务（第 1/2 篇）

> 返回索引：[Storage.md](Storage.md)

## 冒险团账号数据

[冒险团存取](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.Adventure.cs)沿用原生账号及名册映射。名称和累计经验取 native_adventure_account，成长胶囊取 native_adventure_growth_capsule。账号文档 adventure_expedition 提供名册选择、荣誉、骁勇和购买记录。旧版非 players 存储仅支持基础资料查询。

账号文档 adventure_arad 与成品服同名同结构，保存佣兵 `Roles`、重复转化胶囊、招募计数、编队 `Parties`、`Normal` 下的代币、登录日和进行中的战斗 `Run`，以及四个能力等级 `Traits`。FreeRecruit 为真表示已用。`Parties` 每行为 `{Slot,Members[4],Name}`，成员为佣兵号或 1000000+角色号，重存的队移到最后，初始化的队保留四个 0。`Normal.Run` 记区域、地下城、难度、阶级、开始时间、连接 `Lease`、发起角色 `Claimant`、成员和当日属性；同一连接已有战斗时拒绝再开，断线留下的旧记录由下一次开战直接替换。S9A1GoldWeek 记录本地周，S9A1RubyMonth 与 S9A1RubyPurchases 管理月限购，S9A1RubyBalance 只统计本服兑换后尚未消耗的宝石。首次接管时已有同店同模板次数计入限购，已知年月按月切换，未知年月保守计入首个本地周期。Day、Week、Gabriel 等本服不用的字段原样保留，不写入角色背包或列表 44。

早期本服把佣兵状态写在 adventure_mercenary。读档时在内存里[并入 adventure_arad](../../Server/src/Serve100.Infrastructure/Storage/AdventureDocument.cs)：佣兵取并集，其他同名字段以旧文档为准，能力点只认 adventure_arad。第一次写入时落库并加 `S9A1MercenaryMerged`，之后不再读旧文档；旧文档不删。回退到旧程序时会重新读旧文档，看不到合并之后的变化。没有数据库迁移。

能力操作只改 `Traits`，其他操作不改它；文档缺失或缺少 Traits 时按 `[0,0,0,0]` 读取。三份文档共用版本摘要，提交前发现变化按旧 owner/版本拒绝，存档写入成功后才发布 N1878 和 ACK。初始化已是全零时不写库。N1878 的剩余 SP 取当前冒险团等级减已用点数，下限为零，不单独存储。

远征文档 adventure_expedition 的骁勇结晶按冒险团累计经验折算：PVF `[exp to get shop point]` 每 1500 万经验 1 个，`[max shop point]` 上限 250。`CountedExperience` 是已折算到的累计经验，`ValorRemainder` 是余数；缺少 CountedExperience 的旧存档从 0 起算一次。读档时先折算再使用，登录和商店消费时写回。选角登录时还会更新 `LastLoginDay`、`ConsecutiveLoginDays`（隔天断开重新从 1 计）、`RotationDay` 和 `Rotation`，没有变化就不写，写入失败不影响进城。

账号文档 raid_squad 保存 C1718 的编成 `{"Kinds":{"种类":[四个位置]}}`，空位为 null，剧情角色只记 EventApcId；角色文档 raid_squad_write 记最近一次保存的连接和请求序号，两份文档在[同一事务](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.RaidSquad.cs)写入。

提交前复核账号租约、资产版本以及两份文档的内容摘要。抽取结果只计算一次，文档更新与金币扣除共用原生写事务。提交后才发布会话状态和协议通知。回退程序不会还原存档，更新前需单独备份。见[冒险团协议](../Protocols/AdventureRaid.md#冒险团与佣兵)。

## 原生存档与账号身份

默认入口 [OpenPlayers](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.Players.cs) 以一个 SQLite 文件承载成品服 v2 结构和本服扩展。新库使用[无数据的建表定义](../../Server/src/Serve100.Infrastructure/Storage/PlayersSchema.sql)，已有文件保留原版表名、列、触发器及 user_version。旧文件的首次建库见[初始化](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.PlayersSeed.cs)。

| 身份 | 原生列 | 本服用途 |
| --- | --- | --- |
| UID | `account.id` | 账号身份，`s9a1_accounts` 关联本地登录键。钱包、金库按此归属 |
| CID | `character.id` | 角色身份，由 `character.account_id` 关联 UID。用 `creation_id` 检测删除后重建 |
| 会话中的角色编号 | `s9a1_roster.local_id` | 既有协议使用 16 位编号。通过 `native_id` 映射实际 CID，不能按角色名、槽位或显示顺序推断 |

本服保留带 `s9a1_` 前缀的事务、回执、物品实例及会话所需的持久化数据。单机免登录采用 local 键，其他登录使用各自账号键。真实身份授权仍由各端登录系统负责。未绑定的外来账号禁止自动作为同名本服账号登录。

首次载入外来存档时在同一文件内建立本服扩展。之后由原生表的触发器记录待刷新位置，启动时按 UID、CID 和被改动的物品槽位刷新。S9A1 提交前使用连接内的临时触发器记录旧值，执行[增量写入](../../Server/src/Serve100.Infrastructure/Storage/NativeSaveDelta.cs)，原生行和本服扩展共用同一个事务。已有原生表变动还未刷新时拒绝继续写入。两个服务不得同时操作同一个文件。

## 旧库兼容与扩展结构

LocalEntry schema39 新增 `native_play_policy`、`native_event_center_config` 和 `native_skin_dynamic_template` 三张表。它们在旧库升级时为空，用于[单账号存档转换](../OfflineMaintenance.md#单账号存档转换)保留独立配置。当前游戏逻辑不使用这些配置。角色、钱包、物品和任务继续由本服原有表和事务管理。回退到旧程序时须使用升级前的完整数据库备份。

来源账号 ID、角色 ID 和建角标识保存在 `gameplay_json.NativeOriginV1`。导出按来源身份匹配，缺少来源时使用稳定建角标识。成品库副本中的 `s9a1_skill_points_v1` 辅助表记录本服剩余技能点，`local_extra_json` 记录决斗技能、任务券冷却、HP/MP 和幸运。附加记录仅供本服回读。回读时检查建角标识、职业、等级、经验、职业阶段、技能页和加成。匹配时恢复附加记录，HP/MP 受当前资源上限约束。记录失效时按本服资源重新折算技能点，忽略失效的附加值。详细实现见[新库导入](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.NativeSave.cs)和[导出到副本](../../Server/src/Serve100.Infrastructure/Storage/NativeSaveExport.cs)。

入口：[SqliteStateStore](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.cs)、[LocalEntry部分](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs)及Counter/Adjustment部分；业务接口在Game/Contracts、LocalEntry与示例模块中。

角色表维护账号、职业、等级、资源hash、属性、位置、revision及返回点；账号owner/epoch约束写入。五个return字段要么全空，要么完整有效。选角归位由Game根据只读城镇资源规划房间与地区出口；entry prepared事务允许同时保存房间位置与完整返回点，或在已处于38/1时仅规范返回点并保持房间内位置和状态。仅允许选角阶段、单次revision递增及位置/返回字段变化，其他角色事实保持一致；不增加schema或另开玩家库修复事务。账号接管时旧owner不能覆盖新会话数据。

已保存普通武器使用local_weapon_assets统一表，按character_id关联独立实例、资源校验事实、位置和119字节记录；local_equipped_weapons兼容视图投影穿戴list3/slot12的九个原字段，随角色在同一事务读取。普通位置保存不会覆盖武器资产，玩法范围见[装备](Equipment.md)。

新获取武器的完整冻结模板保存在既有attributes_json对象的可选FrozenWeaponTemplate成员，不增加schema版本。读取同时核对武器类别、模板号、包格、穿戴格、堆叠上限、耐久、等级、职业和资源hash与独立列一致；不匹配明确拒绝。旧JSON无此成员时仍使用原canonical模板，不查询PVF或重算旧属性。普通资产读取与选角穿戴读取采用同一合同，模板中的相对/绝对/每日/每周期限及封装初始化事实随完整实例保存。

## 提交与并发

schema35给账号追加`hotkeys` BLOB，默认空（未保存），长度小于1400且强制BLOB类型。升级仅加列，保留原账号、角色、游戏选项、资产与收据；正式198保存只接纳1～1399字节。它由原LocalEntry prepared事务写入并随账号快照读取，不另建owner或后台写入器。v34升级失败整体回滚，重开不清除已保存设置；旧程序不可直接打开v35库，回退须配套升级前一致备份。


schema29新增账号`character_slot_expansion`（0..68，旧账号默认0），将角色`storage_slot`约束从0..31扩到0..99。角色主表在同一事务按原名重建，原ID、完整列值、自增高水位、附属索引/触发器及外部视图保留；子表NO ACTION外键只在迁移中延迟，恢复后执行foreign_key_check。外部CASCADE/SET NULL等删除动作明确拒绝，避免重建引发数据变化。购买仍经账号服务专用proof重算全购物车，在同一事务扣费及保存新增数；普通玩法写入不能伪造扩容。迁移不消费旧背包扩展券、不补造历史购买。

LocalEntry schema14将角色金库的权威容量转到`personal_capacity_100`（0..264），从既有`personal_capacity`逐角色复制。旧列及其0..152约束作为历史数据保留，不再参与当前资产读写，不重建角色主表或改变角色ID、外键关系。武器表的角色金库位置范围同步扩为0..263，迁移保留rowid、UID、完整核心、附加列、索引、触发器与兼容视图；有外部表直接引用武器表时明确拒绝，不能静默破坏该owner。DDL、复制和版本推进同事务；失败/取消回滚，重启不会重新赋默认容量。该升级不扩账号金库。

schema15为既有Gameplay中缺失的`SpecialAssets.AvatarExpansion`补96，将本服旧210格权益向上保留为本版原生216格；这是一项明确的本地兼容政策，不表示历史上购买过扩容。新角色使用原生基础120格、extra0。已有合法extra和全部未知JSON字段、物品UID/core/detail、角色revision保持原值；错误JSON、非法阶段或会隐藏已有装扮的容量拒绝，整个升级事务回滚。迁移后再启动不会重新扩容。名称装饰卡另保存在角色Gameplay的可选`NameTag`事实中，无独立写入者，与扣费在同一prepared事务提交。

prepared write持有实际连接/事务，提供Proposed状态；GameSession在提交前核对有效性并构造发布状态，确定COMMIT后一次发布，再由Host发送。已提交而发送失败，重连读实际保存结果；未知COMMIT保留原异常、结束owner，不猜测结果后重放。

业务用例的共同不变量复用一个外层连接/事务，内层Infrastructure操作参与原事务，不另开写连接、不内部提交/回滚；Game不直接持SQLite对象。扣费、资产、进度及一次性资格属于同一业务时共同提交，不在成功回复后补写。只修改本业务字段，保留其他模块的持久化事实。

保存既有角色Gameplay时，[序列化边界](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.GameplayJson.cs)在已完成owner/epoch/revision核对的同一连接与事务内读取当前JSON。当前类型拥有的根字段按新快照整体替换，包括空字典及因null而省略的可选状态；未识别的顶层字段作为不透明JSON保留，支持对象、数组、字符串、布尔、null及大整数，不重新解释其业务含义。不能递归合并旧的已知对象，否则可能恢复已移除的任务条目或旧领取状态。此规则覆盖资产/奖励保存、到达范围推进、宠物退出冻结、更名及玩家邮件收件方保存；建角仍序列化新角色默认值。未知字段不进入第二套会话状态，也没有独立写事务。这里仅保留顶层扩展，已知对象内部继续按各模块既有typed合同保存，不表示任意未知玩法已受支持。

当前LocalEntry连接关闭连接池、开启外键；识别并升级合法数据库后启用 WAL，保留 FULL 同步提交，等待超时为2秒；这不是请求总延迟预算。读快照使用deferred事务，仍核对owner/epoch；`PrepareSaveAsync`会写账号行，当前没有全面的零变化免writer保证。新增纯读/零变化路径不得隐式建行、保存或申请无用writer，资格校验及模块回复保持有效。SQLite单writer、自锁、快照规划复验、发送隔离和测量要求见[并发、事务与响应延迟](../ConcurrencyAndLatency.md)。

## 永久回执的重复处理成本

资产存储仍在原事务中读取并校验实际 owner、epoch、revision 和完整资产。每个 `SqliteStateStore` 只保留一份不可变回执 JSON 备忘，最多保留 32 MiB UTF-8 字节及其解析结果；每次通过 SQLite 增量只读接口分块读取实际 `receipts_json`，逐字节完全相同才复用解析结果，避免把整份历史作为比较参数再次绑定。备忘最多 128 段，到达段数边界时重新压实；比较暂借 64 KiB 缓冲，尾部空白复用一份 64 KiB 只读字节。它不按角色版本猜测内容，也不代表已经提交；回滚、提交不明、换角和外部改写不能借缓存发布成功。超过预算走完整读写，不截断或删除历史；内容变化替换备忘，存储实例释放后随实例回收，没有后台任务。

永久回执以 LocalEntry schema32 的独立 `local_character_receipts` 行保存，不再随角色位置、玩法或背包状态重写大历史。仅新增时，只序列化及绑定新增后缀；长度不变且回执表没有额外触发器或显式索引时，在原 writer 事务内原位写入后缀，再执行与原 CHECK 相同的 SQLite JSON／TEXT 校验及完整字节回读。长度、段数、预算边界及辅助对象走普通 SQL 写入，保留触发器 OLD／NEW 与索引语义。任何后续角色／资产 SQL 失败、取消或 prepared 放弃均回滚后缀及资产，确定 COMMIT 后才发布。旧版紧凑 JSON、原始 UTF-8 Unicode 和合法空白均可读；64 KiB 对齐、32 MiB 备忘预算和 128 段压实规则不变。资产连接仍允许最多 64 MiB 的只读数据库页映射，随非池化连接关闭释放，不修改 SQLite 页缓存默认值或同步提交设置。

## 完整快照比较的分配成本

完整 Gameplay 比较仍对序列化后的全部字段做值比较，使用两个及时释放的只读 `JsonDocument`，避免为每个任务记录建立可变 JSON 节点树。对象成员顺序不参与相等性，数组顺序及精确数值继续参与比较，依据 [.NET 10 的 JsonElement.DeepEquals 合同](https://learn.microsoft.com/en-us/dotnet/api/system.text.json.jsonelement.deepequals?view=net-10.0)。没有跨请求缓存、忽略字段或按 revision 推断内容。资产比较在每次调用中仅各整合一次两侧不可变物品列表，继续逐一核对完整实例、模板、属性、core、detail 和永久回执。

`GameplayAssetsTests` 对冷读、乱序／缺失任务、最大整数、技能顺序及各可写标量的变化与原完整树比较交叉核对；资产变更仍必须拒绝不一致的 UID、数量、位置、模板、属性或字节。`DungeonDropIntegrationTests` 增加独立合成的 3349 条历史回执、2905 条已完成任务和 70 个资产，用真实 TCP 一次提交 40 个击杀，在等待每个完整 N38／N37 后核对冷读资产和全部历史。该夹具用于比较完整回复和分配开销，不能代表原生掉落概率、长期承载量或客户端卡顿已验收。

## 大历史下的掉落与拾取延迟

历史回执超过原先8 MiB备忘预算时，每次资产操作会退回完整解析和序列化，连续击杀／拾取容易积压。当前预算为每个存储实例32 MiB，仍逐字节核对数据库内容，超过预算仍完整读写，不删除回执或跳过校验。首次拾取仅用当前owner的已发布不可变快照规划，实际prepared事务继续复验完整持久资产和owner／epoch／revision；重复拾取、未知地面对象或失效快照仍先读取数据库，不提前回复成功。

2026-10-26独立合成对照固定3721条历史回执（9136557字节）、2905项已完成任务和70个金库物品，通过真实TCP分别一次发送14个死亡及14个拾取，统计到完整N38／N37和ACK43／N39／N14／N13。使用相同夹具DLL、Release、同一CPU亲和及JSONL日志，按旧／新／新／旧顺序各两轮：总耗时均值约9481 ms降至2227 ms，累计托管分配由约4.38 GB降至74 MB；冷读、全部历史、实际UID及重复领取同时核对。该短测不代表稳定P99、并发容量或客户端UI验收。公开回归另覆盖超过旧预算的外部改写／SQL触发器篡改、超过32 MiB的完整回退及等owner／revision但实际钱包变化时拒绝拾取。

## 当前结构与迁移边界

四个存储初始化入口复用[SqliteSchemaMigrations](../../Server/src/Serve100.Infrastructure/Storage/SqliteSchemaMigrations.cs)，Host在监听和READY前调用。公共元数据为next_schema_metadata，baseline为serve100-next、格式version为1，同时核对PRAGMA user_version=1；next_schema_modules独立登记foundation、counter、adjustment及local-entry的结构版本。它们与角色revision、账号epoch各自独立。仅初始化已启用模块，普通启动不创建计数或共同事务示例；adjustment需要已初始化的counter。

LocalEntry连续步骤为v1账号/角色、v2五个可空返回字段、v3独立武器表、v4统一武器资产与旧表兼容视图、v5通用资产/钱包与typed Gameplay聚合、v6特殊资产原生宠物序号分配器、v7角色背包扩展格数、v8账号共享晶体与灵魂完整资产表、v9商城账号限购周期记录、v10账号客户端游戏选项（空或372字节BLOB）、v11命运收藏与账号共用背包容器、v12武器职业技能资格、v13命运兑换永久回执、v14完整角色金库、v15装扮容量、v16宠物栏、v17宠物消耗品、v18账号契约、v19达人契约、v20更名保留、v21角色服务、v22探险记、v23圣者遗物箱宝物能量、v24洞察引导模式账号周绑定、v25武器快捷栏与兑换实际快捷格、v26资源声明的无耐久武器、v27神器装扮升级账号能量；其他模块当前为v1。首次接纳旧的无版本Next库时，只允许完整已知v1/v2/v3形态：基础账号角色、完整五个返回字段、以及返回字段齐全后的武器表；半套字段、缺列/缺键/错误外键、缺CHECK/AUTOINCREMENT、陌生表或非零未知user_version明确拒绝。无标记的统一资产表不被视作历史版本。登记前验证所有已有模块，不能用CREATE IF NOT EXISTS把未知结构当空库。基础初始化可以登记已有LocalEntry的历史版本，但不会提前执行其未启用的升级。

主线v26保留无耐久武器迁移，神器装扮能量追加为v27。此前未合入的装扮测试分支曾使用另一套v26结构；该分支测试库不属于可直接升级的主线历史，结构核验会拒绝混用，不得仅修改版本标记绕过。部署这批合并结果时，应使用独立新测试库或另行完成针对旧分支结构的显式迁移；本次rebase不改写正在使用的本地测试库。

v3升级到v4时保留旧武器实例ID、全部数值、资源hash与角色归属，不修改角色revision；旧穿戴实例复制到location=3/slot=12。旧表没有119字节记录，迁移只把已有证据的slot、template、quality、durability写入相应位置，其余字节置零，不能称为恢复了历史未知字段。统一表保护实例唯一、角色位置唯一、有效包格9..64/穿戴格12、外键和BLOB类型/119字节长度。兼容视图的INSERT/UPDATE/DELETE触发器延续原九字段离线维护与测试；UPDATE保留119字节记录，独立列是已保存事实，协议输出覆写已证实字段。迁移精确验收视图与三个兼容触发器；旧武器表若挂有额外自定义索引或触发器，明确拒绝并回滚，因为表改为视图后无法原样保留它们。其他受保护表上的辅助对象不受此限制。

建库、旧库登记、所选模块的连续DDL步骤、模块标记与最终结构验收在同一事务提交；失败或提交前取消整体回滚，原始错误保留，启动不宣告READY。检查使用已发布步骤重建的内存结构，包括列、键、外键及建表定义；接受空白、未引用关键字大小写和真实SQL注释差异，不声称支持任意等价重建。已登记Next库允许额外性能索引、辅助表/视图和故障注入触发器，但受保护表必须匹配登记版本，已知模块表不能缺少标记。仅实际LocalEntry初始化会在结构与外键验证后幂等补入缺失的空账号默认行；基础初始化不启用它，孤儿角色/武器明确拒绝。已有账号owner/epoch/cera/phase、角色资源事实、revision、位置及已保存武器不会被默认值覆盖。

v4升级到v5保留全部武器UID/Raw119、租约、角色revision/等级/stats和返回点；新增gold/coin为0、个人仓库容量152、账号仓库容量0、账号资产revision0，旧Gameplay保持未初始化，不重算现有角色或补历史奖励。新通用资产表保存完整模板、数量、typed属性、Raw119及detail；账号仓库使用账号外键与空character_id归属，所有角色读取同一资产集合。角色钱包、Gameplay与永久业务receipt在角色aggregate保存，CERA及共享仓库变化通过账号AssetRevision共同CAS。prepared接口与保留UID的UPDATE/事务内位置暂存见[Assets](Assets.md)。升级保留武器表辅助索引、触发器和依赖视图原SQL；外部表若以外键引用武器资产，需要显式迁移该owner，v5拒绝并完整回滚，避免重建表破坏引用。兼容视图UPDATE同时更新已经保存的typed quality/durability，完整Raw119/detail仍保留。

v7 只新增 `bag_expansion INTEGER NOT NULL DEFAULT 24 CHECK IN (0,8,16,24)`，存量原本56格映射24，不修改钱包、历史mail/claim ID、receipt、UID、revision或租约。新角色创建明确写0，不套存量兼容默认值。玩家邮件额度、领取转移收据继续保存于既有 typed Gameplay，无独立钱包/背包/UID登记表。寄信复用一个外层 prepared 连接/事务，对发送和接收双方做 revision CAS，写后重读共同事实。

v23增加账号`oculus_guide_bindings_json`，保存引导模式各周首次正式入场的角色及完整来源。升级仅从现存已验证的角色入场收据回填，按周／角色去重，保留旧超额绑定；不改UID、钱包、原收据、角色revision或账号AssetRevision。新绑定与正式入场在同一外层资产事务保存，并通过账号AssetRevision共同CAS；不因删除角色而删除账号绑定。旧程序不能直接运行升级后的库，回滚继续使用升级前完整备份。

后续真实schema变化按已发布模块步骤追加连续版本，不重排或修改旧步骤；同步目标结构验收并补兼容、整链失败回滚、数据保留和恢复验证，不能删库绕过。旧程序没有版本检查，不能安全地直接回退运行升级后库；回退须使用匹配程序和升级前完整备份。目前没有备份CLI。业务用例的共同不变量复用同一事务，不在成功回复后再补写资产。

后续结构扩展继续遵守以下合同，具体已实现版本与支持旧库以上述实现为准：

- 分开维护最新完整新库结构、初始化入口及追加式有序升级。新库直接建立最新结构；已有库只执行pending步骤，不能重放开发过程中的中间结构。完整结构、必需表/列检查、实际存储模型与升级结果保持一致。
- 只把明确的新建空库当作新库。已有库核对本项目稳定基线与支持版本；其他基线、版本过高或该版本必需表/列残缺明确拒绝，不覆盖原库、不自动降版本，也不把残缺库当作新库补齐。本项目已发布但未带通用标识的旧结构，须先定义可靠识别与接纳依据，验证代表数据后在同一升级事务登记基线；无法识别的无标识库拒绝，不能只因缺标识重建或丢弃现有存档。结构检查不代替读取资产时的合法性校验。
- 新建结构、基线和版本同一事务提交；已有库的全部pending升级、数据转换与最终版本也在同一个事务提交，每条SQL复用该连接/事务。任一步失败回滚整链，不留下半份升级；只允许清理本次明确创建的失败新库，不删除原有库。
- 迁移保留账号、角色ID、实例UID、完整资产属性、进度及已存在的审计/回执历史；重建表时保留适用的rowid、约束、索引和触发器，不重放业务副作用。不依据等级、条件值或缺省记录推断历史完成、资产来源或奖励资格，不补发奖励、重置账号或重算存档属性。
- 已发布步骤与基线不可重排或改写，不能改版本号跳过升级。共享schema变更在合入前协调唯一顺序与依赖；并行分支不得占用同一升级编号或假定另一分支已合入。后合入者按最终顺序更新完整结构与自身新增步骤，并复验合并后的升级链；不改已发布步骤解决冲突。

新增schema变更必须同时给出上述实现、旧数据转换依据及验证；不能删库绕过兼容，也不能以临时`ALTER TABLE`检查冒充完整迁移体系。

## 备份与恢复

Release 发布脚本调用 Host 的 `--root <新发布目录> --create-release-database`，以当前迁移在私有临时文件中建立 foundation/local-entry，预置 `local` 账号及1,000,000 CERA，角色数为0。余额与 `foundation_state` 中 `release-local-account/v1` 初始化记录在同一事务写入；关闭连接后重新核对完整性、外键和实际值，再以不覆盖的文件移动发布到 `runtime/data/next-local.db`。目标库或任一 SQLite 侧文件已经存在时拒绝，失败不替换目标；这只是新分发库生成，不是已有玩家库的离线维护或补发入口。常规初始化及已发布迁移保持原行为，不根据余额或缺失初始化记录补券。发布清单仅额外允许这一精确路径及本轮生成摘要，不放行其他本机数据库或 runtime 输出。

正式库默认 `Server/runtime/data/players.sqlite3`。测试使用独立临时库。升级或恢复前正常停止已核对身份的本实例，确认进程和写入工作结束，备份数据目录及存在的 SQLite 侧文件。在线备份需要经过验证的 SQLite Backup API 或等价一致快照流程。

本地统一启动可选接收 `StoppedDataBackup`，用于已有停服备份的部署复验。安装阶段及实际启动阶段都在同一实例生命周期锁内检查完整数据文件集合、大小与SHA256；启动在配置/构建后、Host首次打开库前再次复验来源摘要、默认数据库目标及备份。变化、缺失、额外文件或独占读取冲突明确失败，须重新停服备份，不能以旧备份继续升级。此参数不创建备份、不修改业务数据，也不提供可绕开统一启动入口的通用维护锁。

WAL模式下主库、`-wal`、`-shm`属于同一数据库；不能把在线主库单文件复制视为完整备份，也不能先后复制活动侧文件就声称获得一致快照。恢复前另存当前数据，核对备份完整性、程序/schema兼容及目标路径，在停止状态恢复并重开验证；旧程序不得强开较高版本库。运行库不能由多个实例共享写入，故障注入只用隔离测试库。运行数据、备份和个人配置不提交。

离线数据准备、修正与恢复的排他锁生命周期、一致备份/integrity、写前 intent、单次业务事务、提交后实际回读/result 和未知提交审计以[离线维护合同](../OfflineMaintenance.md)为准。当前没有通用维护 CLI、共同维护锁或维护 receipt；缺少 result 不能证明未提交，恢复不得覆盖原审计或重复发放。

后续权威副本事件按[副本事件合同](../DungeonEventRules.md)在同一事务保存稳定 event ID、完整载荷/来源、业务变化与 receipt，以当次 revision 做 CAS；内存去重不证明持久成功。当前已接入完整普通房间图、角色主动死亡/复活与返回屏障，但没有权威怪物 hit/death/drop/settlement 账本或相应通用恢复；客户端战斗报告不触发奖励，Counter 测试回执不代替正式业务实现。

