# 普通商店与邮件

本模块接入当前五层源码和已有 `GameSession` 串行 owner。入口为 [Game 业务](../../Server/src/Serve100.Game/LocalCommerceExecutor.cs)、[只读目录](../../Server/src/Serve100.Infrastructure/Resources/LocalCommerceCatalog.cs)、[普通模板](../../Server/src/Serve100.Infrastructure/Resources/LocalPvfItemTemplates.cs)、[协议](../../Server/src/Serve100.Protocol/LocalCommercePackets.cs)与 [Host 路由](../../Server/src/Serve100.Host/LocalCommerceModule.cs)。所有资产、钱包、邮件与领取状态复用 `PrepareGameplayChangeAsync` 的同一 SQLite 事务，没有另一套账号 owner 或发奖数据库。

## 实际范围

NPC 购买证明当前 town38 已支持区域的 NPC 放置、NPC 的 item-shop role、shop 的 NPC 绑定、当前基础职业分类和普通金币货品白名单；价格来自物品 PVF。装备数量 0/1 均表示一件，堆叠数量必须为 1..65535。区域条件、阶段、特殊货币、交换、期限、限购和陌生目录语法拒绝。目录在监听前 `Prepare`，已保存输入与额外奖励模板通过 `PreheatItem` 预热；请求内不重新解析 PVF，也不在持有 writer 时读资源。`LocalPvfItemTemplates.Prepare(ids)` 只解析普通武器、普通装备与确认类别的堆叠模板，`Get` 仅读取已准备的不可变事实。

副本德利拉使用独立的已通关交易资格：当前 owner/epoch/角色、Ready run、存活且已初始化角色、已加载并清空的当前声明房间、完整副本通关事实必须共同成立。房间的无条件 `[NPC]` 放置、NPC1000 的 `[simple shop]`1000、`[visible on dungeon clear]`1 与商店 NPC 绑定在资源准备阶段核对；未知放置条件不授予交易权限。角色保存的城镇坐标是返回点，不能证明当前处于城镇。购买和出售只修改同一资产事务，不清除或改写副本、actor-space、死亡收据与结算状态；其他资产操作仍遵守原有城镇资格。

德利拉商品2600655（勇士之吼秘药）每份扣除普通背包内3037（无色小晶块）20个，材料数量按购买数量相乘。材料可跨栈扣除，锁定、过期、仓库和穿戴来源不可支付；材料不足、金币不足或目标容量不足整笔拒绝。缺省金币价格为0不表示免费：材料、金币和商品授予在一次 SQLite 事务内提交，失败共同回滚。材料购买仅接入这一个已核对原生费用的商品，其他材料商品、特殊币种和条件仍拒绝。

3037 的匹配资源为 `[material]` subtype2、`[free]`、`cube stuff`。原生资源将标签种类1与后随整数2分别写+0x7BC/+0x7C0，39E8050分派种类1到39E8575的普通stackable构造3B038E0，再由30CAC60初始化共同物品核心。普通模板解析只为这个明确身份补入材料背包121..176和普通核心；其他 subtype2 继续拒绝。本次接入材料取得、存储与商店支付，没有因此接入晶之契约或技能材料消耗。

购买、销售、普通 NPC 装备分解都预检完整批量、余额和目标分类容量。分解仅接受 list0、tool FFFF、普通无强化/锻造/增幅的独立装备；禁止分解、trade-delete、event/independent recipe 和未确认扩展输出池在删来源前拒绝。配方预先编译，随机结果在本次规则计划中冻结，再一次提交来源删除与全部材料。无色数量沿用 Serve100 采用的 DNF90 兼容公式 `max(1,floor(value*rarityMultiplier/base))`；这是明示服务端规则，原生消费者不能证明其等于 100 官方奖励数量。

商城每次请求只接一个普通 recoveryitem商品、CERA 支付0、无期限/券/赠送/限购/赠品/账号服务的实物药剂。完整目录按九字段记录解析一次，不依赖商品之间有换行。账号 CERA 与角色库存同事务扣费授予；资格证、礼包、契约、服装、批量、代币券等继续拒绝。物品获取不表示该物品的全部使用效果已接入。

## 启动资源预算验证

本地匹配Script.pvf为300635816字节，SHA256 `C54B5AE9845E068D6AB9F5EC03CF2B6D5984DABC3539ACF9231384CEF8DB8348`；Git不提供该文件，按[Setup](../Setup.md)自行补齐并校验。其中`etc/(r)cerashop.etc`原生1327125字节、解码1094923字符，原始SHA256 `501BB35EFBEA35629BE9D36BA1D96F291E8180F65BD8754C7A62CA7EE7EF5C74`；`list/equipment.lst`原生2124850字节、原始SHA256 `2FABE43CCE9DB87902C877F1502051D6B5178847E25033BC64F6A3D6BF723BA6`。商城表限定2MiB/2Mi字符、装备索引限定4MiB的内部启动入口和缓存上限见[Resources](Resources.md)，公共读取仍限定1MiB。预算、损坏与读取失败不会被商品不支持的业务拒绝捕获。

在独立Work目录导出根2b4ede6并替换本次资源适配后，Release冷预热实际通过：16职业、3区域、7普通副本、3647技能定义、2905任务描述中999符合已实现规则、119奖励模板、3126商店/商城报价、458普通模板、保存武器27712及源SelfTests证实的7种特殊模板。17条recovery记录位于同一解码行，14条普通商品进入目录、3条特殊flag商品拒绝；第二条100036的数量200实际可查询。最末测量17827ms，仅为一次冷启动探针，不代表通用性能结论。大商城缓存实际1条/1094923字符，加载1次、命中1次；探针不读取玩家数据库、不启动监听。

## 字节与回复顺序

字节依据固定为 Serve100 `fd59e68` 对匹配 100 客户端的发送器/消费者分析；这里没有追加运行补丁。协议向量和网络业务夹具使用合成实例，以下 RVA 是来源说明中的静态依据，不能代替本候选客户端交互观察。

| 操作 | 请求/成功回应 | 消费者依据 |
| --- | --- | --- |
| NPC op21 | 完整17B：item U32/count U32/shop U32/NPC U32/kind0；成功171B：1+四余额U32+153B物品+tail0 | 4A9D250/4A9D6CC；339CD70/339CE43/339CE4C |
| 销售 op22 | 9+11*n；成功9+7*n | 4AA999B/4AA9B61；33C1610 |
| 分解 op26 | 8+2*n；成功6+2*n+10*m | 3B35A49；33A5C50；配方5B00EB0 |
| 商城 op64 | 19B普通单行；成功24B/失败24B | 4CFB700；339BFC0 |
| 邮件95/134 | U32 count+U64 IDs，134再接U16 state；成功95为5+20*n，134为5+10*n | 来源 MailStateRequest/原生4FB40F0 |
| 邮箱97 | 独立153B普通物品核心、U64 claim与mail IDs | 342C370/4FB40F0 |

NPC ACK 的 count 为本次堆叠增量；装备该字段是冻结品质种子。原生 ACK21 的读取点要求153B，现有背包119兼容 hook 不覆盖它；普通新行尾34B清零。第一授予行放在 ACK，额外跨栈行 NOTI14 使用最终绝对数量，然后完整 NOTI13。购买余额依次为金币、持久化 template2 的胜利证明余额、普通条件计数0、账号 CERA。金币 wire 视图钳制到 signed32 最大值，持久化余额仍为 U32 范围。普通失败为 `00+U16 error4`。

商城成功按 ACK64→钱包53→完整库存13；错误11表示 CERA不足、4表示空间不足、20表示不能购买。销售与分解先完整 ACK，再完整库存。邮件96打开后回复97/99；95领取后先 ACK，再完整普通库存、邮箱97与未读报警99；134改状态先 ACK，再97/99。未知提交不发可重试业务失败，退出原 owner 后由重连恢复实际持久化事实。

## 邮件完整资产与持久收据

[LocalMailboxState](../../Server/src/Serve100.Game/LocalCommerce.cs) 是同一个 `LocalCharacter.Gameplay` 的字段，保存不可变邮件、逐附件领取标志、金币领取标志和永久投递收据。系统投递 key 作用域为收件角色，稳定 SHA256 内容指纹包括发送人、标题、正文、金币和有序完整附件；生成时间不参与指纹。缺省 raw119 规范成119个零、缺省 detail 规范成空，语义相同的重试保持相同指纹。同 key 同内容返回原 mail ID且不增加 revision；同 key不同内容拒绝。claim/mail 的稳定正63bit ID均检查碰撞，不覆盖既有信件。

投递的完整附件在所属 SQLite 事务内分配真正 UID并保存于 mailbox；领取使用该 UID转入空包格，保留完整模板、属性、核心与 detail。身份保留的邮件转入不合并到另一 UID的堆叠。所有附件与金币共同规划，容量不足或任一输入失败则整批保留。金币按首个未领附件/单独金币条目领取；重复 claim拒绝。邮件读/收藏/删除状态为2/3/0；未领取金币或附件时不能删除。删除后保留历史邮件与 delivery receipt，重启或再次投递不会复活邮件。

普通网络购买没有永久业务身份。只对同连接最近成功命令保存一次 ImmediateReplay：完整相同请求（含 sequence）、相同角色 post-commit revision 和账号资产版本时重发已有结果；其他 revision、换角、重连或重启使其失效。新的合法购买请求会重新扣费，帧序号没有被当作永久业务 receipt。系统投递依靠 delivery key；邮件领取依靠实际领取标志，各自遵守自己的重复规则。

ImmediateReplay 还绑定当前场景；副本作用域包含 run、maze、房间、地图及资源摘要，城镇作用域包含区域。命中缓存前复核当前商人资格，旧缓存不能授权另一个房间或 run。

德利拉的材料费用依据同一匹配100客户端的静态消费者链：PVF `[price]` 写原始对象+0x18，`[need material]` 写+0x78；资源工厂4FBD412经52B1250、52B2230到构造器52C0AD0，52C0B4B清零+0x18，本商品没有价格覆盖标签。stackable 初始化3B07EB0将两者复制到实例+0xAC与+0x358，虚表+0x60的30D6C20返回实例+0x10。购买UI4A9B2A0实际读取金币 itemInfo+0x9C、材料 begin/end +0x350/+0x358并核对背包；op21仍是17B，费用由服务端资源决定。10F57F0的事件材料修正名单不含2600655，所以本商品按原始20个支付。这是原始字节与PVF交叉核对的静态结论；REA/Ghidra因本机缺少JDK21等运行依赖未完成分析，不能当作客户端交互验收。

## 未接入范围与验收

本模块的普通商店与邮件授予仍拒绝头像、宠物及宠物装备，不把它们降为普通119B实例。第二阶段的独立完整模型、原生容器移动与专用投影见[特殊资产](SpecialAssets.md)，它们同样复用已有角色 owner 与实际共享事务；本模块未因此扩展成全商城或玩家交易。普通非武器新模板现使用已证实的100原生槽并显式标记 `WornSlotIsNative`；历史冻结的旧槽不自动映射，具体穿戴与统一集成验收由装备模块维护。

[DungeonCommerceTests](../../Server/tests/Serve100.Tests/DungeonCommerceTests.cs) 使用合成资源、真实 combat/结算资格与独立 SQLite，覆盖副本商人资格拒绝、场景缓存隔离、买卖资产与 run/结算事实保留、SQL回滚和材料购买；full 的 GranForest 资源用例复用已打开的真实 PVF，核对地图76146、德利拉商店绑定及商品费用。公共合成数据不读取玩家库，原生UI结果仍需游戏内验收。

[CommerceTests](../../Server/tests/Serve100.Tests/CommerceTests.cs) 及 [CommerceIntegrationTests](../../Server/tests/Serve100.Tests/CommerceIntegrationTests.cs) 包含8项公共用例：独立字节向量、闭合目录条件、真实文件 SQLite 金币/CERA跨栈与回滚、装备分解来源/产物共同回滚、邮件UID/金币/标志/删除后收据及重启、真实TCP17→171与额外14/完整13、商城53，以及邮箱153/claim95/state134完整包序。这些公共用例不读取实际 PVF或玩家库。最新独立 Release harness商务8项加缓存8项共16/16通过，额外覆盖公共预算不放宽、明确路径原始/解码上限、同一行多条商品、坏语法及缓存生命周期；受影响项目构建0warning/0error。统一集成检查由主任务绑定最终提交与 BuildId，不能套用本检出的报告。实际资源预热已按上段执行；原始兼容回放为NOT_RUN，原生UI与购买/领取/提示文字均NOT_OBSERVED。
