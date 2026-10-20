# 通用资产、容器与共同事务

普通物品、装备与原有武器复用同一资产快照和 `GameSession` owner。当前支持按模板类别放入背包、堆叠与拆分、普通授予/扣除、角色金币与复活币、账号 CERA，以及背包和个人仓库/账号仓库之间的移动。普通武器、护甲、首饰和辅助装备支持已证实原生槽的穿脱交换、资格检查、完整实例保存与外观投影。typed装扮、宠物和神器详情使用同一角色profile和prepared事务保存，专用业务和协议由特殊资产模块组织。强化/增幅/附魔等创建或打造规则尚未接入，不能从保存字段或协议投影推断这些玩法已完成。

入口：[资产领域](../../Server/src/Serve100.Game/LocalAssets.cs)、[通用规则](../../Server/src/Serve100.Game/LocalItemAssets.cs)、[完整计划校验](../../Server/src/Serve100.Game/LocalAssets.Validation.cs)、[SQLite共同事务](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalAssets.cs)、[行更新](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.AssetRows.cs)、[协议](../../Server/src/Serve100.Protocol/LocalAssetsPackets.cs)、[Host](../../Server/src/Serve100.Host/LocalAssetsModule.cs)。

普通装备在副本通关后可通过原C19在背包list0与穿戴list3之间穿脱、交换。仅当当前owner/run的通关事实已发布，角色存活，处于已加载且已清理的实际房间、没有场景恢复或剧情层切换时开放；复用通关后德利拉业务的房间资格核验。未通关、加载中、死亡和回城过渡仍拒绝，仓库及其他城镇业务不因此开放。职业、等级、技能、锁、期限、槽位和完整实例规则继续执行，原资产事务保存UID/core/detail及角色revision，不改通关、翻牌资格或奖励收据。包格式沿用ACK19、背包、穿戴和角色投影；武器同时刷新外观。`LocalDungeonSettlementTests`中Dungeon cleared equipment用例覆盖正式死亡/结算提交后的穿脱TCP、重复、SQL回滚、冷读取与旧owner拒绝；客户端通关后穿戴显示待用户验收。
## 神话装备变体

洞察Boss获取的100级神话另保存EQU有序词条的实际变体键，来源见[洞察奖励](Dungeon.md#洞察之眼资源与接入边界)。模板冻结词条来源hash及3／4个有效位置，typed实例保存完整五字节，Raw119的114～118与之严格一致；未知、丢失或冲突状态拒绝创建／读取，不丢弃词条冒充普通装备。新UID仍在原拾取事务内分配，移动、保存及重连保留完整状态。旧模板没有新字段时不重新解释或重算旧资产；本次只生成本版PVF声明的词条，不接入词条重洗功能。实际客户端显示仍待用户验收。

## 物品快捷栏与获取落位

list0 的 3～8 是六个原生物品快捷格，与装备页 9～64、消耗品页 65～120 共用真实实例。已支持且归属这两页的装备、武器和消耗品都可沿原 op19 移入快捷格，包括宝珠、任务券、礼盒、带期限道具及通讯器。资格按冻结模板的背包类别判断，不以礼盒或获取策略标记排除；材料、任务材料、宠物消耗品、活动收藏及账号共用背包不因此取得快捷格资格。移动保留 UID、数量、属性、核心和 detail；锁定与到期仍拒绝，物品使用继续由对应业务检查。

普通奖励 `PlanChange` 与邮件领取 `PlanMailTransfer` 共用获取顺序：先寻找全部已开放位置中的兼容堆叠（包括快捷格），保留目标 UID；剩余消耗品依次寻找 3～8 的空快捷格，再找消耗品页空格。装备只自动放入装备页，允许随后手动拖到快捷栏。其他类别按自身容器规则分配。堆叠要求完整模板、属性、核心和 detail 兼容，不能因同名或模板号相同而合并不同期限、绑定或资源版本。满堆余量按同一顺序分配，容量不足整笔拒绝。邮件仍保留附件转移/退休身份收据；随机礼盒的容量预检也计入空快捷格。

客户端可把空快捷格放在 source、背包物品放在 destination，以 count0 交换；两端都核对完整当前快照。显式自动移回背包仍寻找原类别页，不把“移出快捷栏”重新落回快捷栏。礼盒、随机盒、装扮盒及商城券请求允许真实快捷来源；各自的资源、锁、期限、消耗与事务合同不变。药剂最后一单位清槽见 [Potions](Potions.md)。

获取后由最外层 `LocalInventoryAcquisitionModule` 在同一请求中核对提交前后 owner、epoch、角色、revision 及跨容器物品总量。确有普通背包净新增时，将业务原有的当前完整 N13 背包投影转换为 N14 的钱包、变化行及删除行；同格更换实例先清除旧对象，再插入完整新实例。包序中的 ACK 和其他容器投影保留，不新建资产 owner 或跨请求缓存。纯移动、拆分、消耗、登录、失败及无新提交的重放不触发该转换。发送失败不重跑已提交业务。

原生 N14 新对象插入会设置新增标记并登记对应分类，背包 UI 对未选中的分类显示提示；N13 会清除该分类集合，因此不能在获取增量之后再做完整替换，也不能靠完整替换后补同装备增量制造提示。字节和消费者依据见 [协议](../Protocol.md#背包获取与原生分类提示)。客户端快捷栏本身及当前已选中分类的显示由原生逻辑决定，不增加自定义弹窗。

`ItemQuickSlotsTests` 覆盖六格、双向交换、拆分合并、错类/锁/关闭格拒绝、获取优先级、满容量、SQLite 回滚/重连、奖励合并、药水和真实邮件 TCP 增量。装备快捷格与兑换收据的数据库位置限制通过追加迁移放宽，不重写既有物品或历史奖励。实际客户端拖入、移回、快捷键使用、领取后标签提示与重选显示由用户验收，UI 为 `NOT_OBSERVED`。

## 普通背包丢弃

原生C18非空请求经Commerce串行owner处理，命运活动的原生9字节和参考16字节空上报继续由活动模块处理。当前支持城镇就绪时丢弃已有完整普通核心、PVF绑定方式为free或account的装备、消耗品和材料（含已接入的商城、礼包物品），整件装备数量必须为1，堆叠可指定正数量；批量最多64个不同来源格。客户端模板号只用于核对当前槽位，不能指定持久化UID。仅开放已预热且与存档冻结模板/资源摘要相符的删除许可；锁定、已到期、特殊详情、任务、账号共用材料、宠物专用容器、穿戴和仓库等不在范围，删除/掉落/任务/锁及未知生命周期标记仍保守拒绝。已完整解析且尚未到期的期限、账号绑定和礼包获取标记不等于禁止丢弃。礼包注册与普通预热都建立同一资源删除许可，不能因为Get已存在就漏掉权限；不改变存档的属性、期限或资源摘要。没有资源许可的旧实例保留原样，不以未知字段推定允许删除。

全部来源先预检，再通过既有资产prepared事务一次扣除；部分堆叠保留UID、属性和核心，整件移除，不创建地面掉落、不退金币、不改其他容器或成长。失败完整回滚；未知COMMIT沿共同存储合同退休owner，重连读取实际持久化结果。成功ACK18携带本次删除数量，随后N13投影绝对背包；业务拒绝发送消费者必需的完整失败外壳，保留连接。同连接即时相同序号/内容且revision未变化时只重放已提交结果；协议没有跨连接的稳定操作ID，不宣称帧序号提供永久幂等，也不自动重试已提交删除。

入口：[请求与回调](../../Server/src/Serve100.Protocol/LocalInventoryDiscardPackets.cs)、[规则](../../Server/src/Serve100.Game/LocalInventoryDiscard.cs)、[冻结PVF许可](../../Server/src/Serve100.Infrastructure/Resources/LocalPvfInventoryDiscard.cs)。字节依据见[丢弃协议](../Protocol.md#普通背包丢弃18)。`InventoryDiscardTests`覆盖独立字节、允许/拒绝、SQLite回滚和恢复、真实TCP及活动路由组合。2026-10-16用户确认“生锈的青铜护肩”已成功丢弃，重新选角后仍保持删除且没有断线；本次单件装备删除验收通过，堆叠指定数量及批量仍待游戏内验收，不能用发送成功代替画面及保存确认。

## 一份资产事实

普通消耗品模板除原有尾值0类别外，支持 `[stackable type]` 为 `[waste] 1/4`、`item group name` 缺省或为 `potion`、自由绑定且HP/MP恢复字段采用自身正值格式的普通药剂核心。配套PVF的1107、1113和1119属于恢复药剂范围，可通过已支持来源授予、堆叠、保存及投影到消耗品格65～120；未知子类、期限、特殊详情和权限仍拒绝。使用效果、扣除和冷却另由[普通恢复药剂](Potions.md)核对完整资源，取得模板不单独授予额外效果。

另仅允许精确资源hash及字段匹配的10312154 `[unlimited waste] 0`通讯器，以标准119字节核心和消耗品格65～120接受12121奖励；其真实使用、无限数量保留、冷却及传送事务由[主线通讯器](Quests.md#米娅通讯器与主线12122)独立拥有，不开放其他无限消耗品或通用物品使用。

任务3212奖励的10162711「艾丽丝的香料」按精确`[throw] 2`、`[trade]`、minimum0、unlimited waste1、冷却1500及int data `76328 0 0 450 0 100`接入普通消耗品65～120格。资源minimum0对所有可玩等级开放，普通模板表示为minimum1；保留原资源hash、标准核心及实例UID，以既有任务共同事务发放。未知字段、重复字段、期限、堆叠上限变化、其他ID和其他投掷物继续拒绝；不会把subtype2当作共享材料。该规则只接入领取、保存和投影，不授权投掷或后续剧情效果。

`LocalItemAsset`保存独立 Guid、冻结模板事实、数量、容器/槽、typed属性、完整119字节核心和detail。武器兼容 `LocalWeaponAsset`，`LocalItemRules.All`统一读取。客户端请求所谓instance字段是模板号，与持久 Guid分开。模板包括类别、背包格区间、堆叠上限、耐久、职业/等级条件和资源hash；客户端模板号不能指定实例身份。

| 位置 | 规则 |
| --- | --- |
| list0 | 使用冻结模板的背包格区间，格3～344；原有普通武器格9～64 |
| list0徽章289～360 | 已接入的20个达芙妮普通徽章，固定72格，普通扩容不改变容量；不执行镶嵌/合成 |
| list0固定363～374 | 六晶体及六灵魂的账号共享物品；独立于普通账号仓库容量，使用完整物品UID与共同事务 |
| 活动收藏44 | 命运活动账号容器，24格0～23；保存账号归属完整实例，需活动目录标记，不当作背包/仓库物品移动 |
| 账号共用背包45 | 命运活动准备目录允许的账号材料，50格0～49；跨角色共享并通过AccountRevision共同提交，不能从角色背包或普通账号仓库冒充 |
| list2 | 所选角色个人仓库，容量0～264，默认152 |
| list12 | 全账号共享仓库，容量0～256，默认0；容量未开通时拒绝移动 |
| list3 | 武器12、称号13、上衣14、肩15、下装16、鞋17、腰18、项链19、手镯20、戒指21、辅助22、魔法石23、耳环25、旗32；核对职业和等级 |

个人仓库和背包属于角色。账号仓库行有账号外键，`character_id=NULL`，所有角色读取同一实例集；取出时转为当前角色归属，不复制一份角色仓库。共享仓库/CERA/容量变化增加账号 `AssetRevision`，事务核对相同owner、epoch与旧账号revision，角色变化增加角色revision。兼容穿戴视图继续供角色外观读取。

晶体与灵魂使用`local_shared_material_assets`按账号/固定槽保存完整UID、模板、数量、属性、119字节核心和detail，同一账号选任意角色都并入同一资产快照。固定映射为3033/3034/3035/3036/3037/3262→363～368、10100115/10100116/10099773/10099774/10099775/10158124→369～374；不是95客户端的354～365槽，也不受list12容量或60级门槛限制。十二模板只按已匹配PVF分类准备，新授予及普通邮件领取直接合入固定槽，不占个人背包格和个人负重；有界数量仍按冻结模板检查，溢出整笔拒绝，不饱和截断。任务和商店材料支付沿同一list0资产来源足额扣除，费用、产物、永久奖励receipt与账号revision同事务。完整UID只属一个位置，没有额外复制一份角色余额。

共享堆叠兼容旧非武器模板的`WeaponQualification.Unknown`与当前解析出的`None`，仅允许该元数据差异，其余冻结模板字段、资源hash、完整属性、核心尾和detail仍须一致。比较不重写旧模板，合并保留原目标UID及完整核心；新奖励的数量与任务完成receipt一起提交。固定槽已占用且不能继续合并时，规划直接报目标栏位不足，不产生同格重复计划；任务领奖沿34错误4显示空间不足。`SharedMaterialSourcesTests`用任务3181的3037×30奖励验证旧633单位合并为663、原UID/模板保留及冷读取后永久重放，`SharedMaterialRulesTests`覆盖十二槽、真实模板差异与溢出整笔拒绝。玩家存档不需离线改写，游戏内领取及材料显示仍待用户验收。

选角首次TownLoading投影前执行显式`LocalSharedMaterialImportCommand`，将当前角色原背包/个人仓库及已开账号仓库中的十二类普通兼容实例归并到固定槽；单源保留UID，多源全合并时保存每个完整来源及目标UID到`Gameplay.SharedMaterialImports`，退休来源进入全局身份索引。导入、来源移除、账号版本与角色历史同事务，失败整体回滚；二次无来源导入只读。锁、期限、特殊属性、未知核心/detail、不兼容模板或无法容纳的旧实例保留原位置，不删数据或重算模板；其他角色的旧物品在该角色首次正常选入时迁入，之后全账号读取共享结果。schema升级只创建空表，不在启动DDL中聚合或删除旧UID、邮件和奖励receipt。

获取途径共用上述分流：GM物品命令、任务固定奖励、NPC/商城合法购买和分解产物走`PlanChange`；系统邮件及玩家邮件领取走`PlanMailTransfer`，同样使用固定槽并保留完整附件UID转移事实。GM永久重放接受本版固定槽与历史普通包格，核对原UID、模板及数量，不再次发放。生产怪物地面掉落及付费翻牌当前只生成已支持普通装备，材料产出池尚未接入；不能把共同发放能力声称为这些产出玩法已经开放，也不绕过锁、期限、资源资格或数量上限。

本版原生仓库UI使用主容器global RVA0A237050，通过03B22830(slot)和物品quantity读取：CubeContract刷新03548C50、SoulStorage刷新02A4E630。模板到槽映射03B18F70/03B217F0及硬编码十二项表已核原字节。NOTI13/14仍为list0及现有启动器适配的119字节行，slot/template/count偏移为0/2/6；不添加未经证明的NOTI563或借用旧123字节格式。依据映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，REA doctor因JDK/Node环境不可用，使用同哈希PE有界汇编核对。自动入库设置及取出按钮的独立网络请求未闭环，本轮新增默认获得归共享槽的服务端政策；不宣称设置按钮或客户端UI已验收。

位置变化以UPDATE保留行身份。交换时只在同一未提交事务内部使用location255暂存避开UNIQUE，提交前逐行重读并确认不存在该位置；失败完整回滚。只有实际消耗的UID删除，新增实例INSERT；不用REPLACE或删除重插模拟移动。存储检查跨武器/普通物品的UID唯一，以及账号共享格唯一。

普通Equipment模板只有 `WornSlotIsNative=true` 才能穿戴；已有未标记模板继续保留在背包/仓库，不把旧Serve100内部槽或第一阶段未核证槽静默解释为原生槽。type24尚无完整资源/旧业务映射，明确拒绝。`LocalCharacter.Worn`同事务读取全部普通穿戴行，武器旧字段保持兼容。穿脱不改变UID、质量、耐久、冻结属性、Raw119/detail，也不重新计算已保存基础Stats：来源InventoryMoves只保存Inventory/Equipment；CharacterStatCatalog只拥有职业/等级基础属性，没有已核证的装备战斗加成汇总规则。

任务3198的四种技能限制武器按配套PVF精确声明开放普通资产获取：101040193要求职业0/9的技能33或职业11的技能95；102030225要求职业1/7的技能34；106040148要求职业3/8/10的技能91；109040035要求职业6的技能83。初始任务3145的402030091、106040494、409040106分别沿用拳套技能34、扫把技能91、苦无技能83及对应职业限制。资源目录分别核对3198武器的25级、3145武器的5级，以及各自武器类型、耐久、自由交易及完整技能字段，只豁免这些已核对模板的技能标签，不放开其他特殊详情或任意带技能标签的物品。获取、背包及仓库移动不检查穿戴技能；移动进入穿戴位（包括交换的另一端）按当前保存技能等级大于0检查，并保留原有职业及等级限制。此为本服按PVF接入的穿戴政策，未新增客户端协议；不会因技能变化在读取时改写旧装备或重算属性。

## 规划与提交

`LocalAssetsRules.PlanGrant/Consume/PlanChange`是纯规则，支持批量授予、完整expected实例扣除、Gold/Coin/Cera增量与稳定 `LocalRewardReceipt`。金币/复活币在持久化uint32范围内，CERA在signed32范围内；余额不足或溢出拒绝。锁定和过期实例拒绝扣除/移动。堆叠只在模板、typed属性、Raw119 的10～118字节和detail完全一致时合并；前10字节是由typed槽位、模板号和数量投影的行头，不作为跨来源堆叠差异，合并仍保留目标完整原始核心；邮件通过完整转移收据自动合堆，保留目标UID及未合入余量的源UID，全部吸收的源UID退休，详见 [Mailbox](Mailbox.md)。

新普通资产禁止未知Raw119尾、detail以及强化、锻造、增幅、附魔、绑定、期限或锁定属性；保留存量的完整实例转移及堆叠拆分保留这些冻结事实。非空新增UID必须来自已提交的邮箱reserved实例，不能由调用者自造。新UID在规划阶段为Guid.Empty，只能由prepared实际事务分配，不预取序列，不把临时UID发送客户端。

唯一持久化入口为 `ILocalAssetsStore.PrepareGameplayChangeAsync(account,before,nextCharacter,nextAssets,token)`，供商店、邮件、技能、成长、任务和复活共用。它在一个SQLite事务中同时保存角色等级/stats/typed Gameplay、钱包、库存、邮箱附件与receipt；没有独立发奖owner或第二套事务。旧角色schema升级保留 `Gameplay.Empty/Initialized=false`，不重算资源属性、不补历史奖励。新角色模板可以保存完整初始profile，后续初始化policy由成长模块执行。

存储先核对完整已保存账号/所有角色/profile/资产与before，再检查计划没有修改无关角色事实、伪造UID或覆盖历史receipt。prepared对外只给实际UID的 `ProposedAccount/ProposedAssets`；模块在COMMIT前核对全部授权事实，确定COMMIT后一次发布。事务写完重读全部实际事实，可发现触发器偷偷改变资产、profile或无关角色字段并回滚。零变化只开只读事务重新核对租约，不增加revision或取得写锁。

永久reward receipt保存稳定业务key、完整原文Input、冻结Result、提交revision和实际授予结果 `Grants(UID/template/location/slot/quantity)`。重放要求Input和Result都与历史完全一致；相同key不同冻结结果拒绝，旧receipt的revision/实际UID结果不能覆盖。消息序号不是业务receipt。邮件投递在同事务给reserved附件分配真实UID；领取时把该UID完整移入背包，并同事务保存claimed状态与金币。

prepared取消、释放或确定prepare/commit失败均不发布资产。COMMIT5/6/19异常仅在实际ROLLBACK成功后转为已知失败；未知COMMIT保留异常并退休owner，重连读实际持久事实。提交后ACK发送失败不撤销、不重跑业务。详见[Storage](Storage.md)和[Framework](Framework.md)。

## 携带限制与背包容量

[LocalAssetCarryingRules](../../Server/src/Serve100.Game/LocalAssetCarrying.cs) 统一检查所有普通购买、拾取、奖励、仓库取出和邮件领取。金币基础携带上限来自匹配 PVF `etc/goldlimitbylevel.etc`，扩充后按角色已保存的阶段取原生上限；物品重量来自已准备的模板资源。资源在监听前读取，owner 与 SQLite writer 内仅读不可变事实。普通背包 list0 的数量乘重量累计为当前检查范围；不把未核实的特殊资产重量或穿戴重量声称为已实现。

金币扩充复用 [LocalGoldExpansionRules](../../Server/src/Serve100.Game/LocalGoldExpansion.cs) 与现有 commerce owner / prepared 资产事务。匹配PVF中60～100级基础上限均为4亿；60级起每次花费500万金币增加1亿，最多8次至12亿。`Gameplay.GoldExpansion` 保存0～8，旧JSON缺字段为0，不推断历史购买，不改PVF、存量余额或其他资产。扣款和阶段在同一次事务提交；只能请求当前阶段+1，旧目标不能再次扣款，立即同请求重放沿既有commerce回执返回已提交结果。失去owner、余额不足、阶段错误、SQL失败不发布成功；未知COMMIT仍停止owner。

通用携带检查、任务金币裁剪、礼盒容量预检和玩家邮件接收资格统一采用扩充后上限。存量超限金币保留且可消费，但不能继续增长。选角/重连发送实际阶段，包括0以清除客户端上一角色的全局值；原生按钮、请求及失败尾见[金币扩充协议](../Protocols/GoldExpansion.md)。原生提示同时提到拍卖额度，本功能不代表服务端拍卖交易已接入。游戏内按钮、提示和重新选角仍由用户验收。

已有超限金币/重量仍可读取、支付、减少和移出；禁止本次操作继续增加超限余额/重量。不同模板的换入换出按整笔最终重量比较，拒绝时不会先删来源或扣费。缺少权威重量元数据的新增携带请求明确拒绝。writer 使用实际存储快照再次检查，不能通过去掉计划中的临时 CarryLimits 绕过规则。

[任务金币](Quests.md)在调用统一资产写入前裁剪到可携带数量，超出部分按明确政策丢弃并记入完成回执；统一上限校验仍然生效，该政策不扩展到拾取、邮件或其他资产来源。

`BagExpansion` 持久化为 0/8/16/24，每类普通背包开放 `32+BagExpansion` 格，再与模板本身格区间取交集。旧 S9A1 已开放每类 56 格，schema7 将存量映射为24；新建角色为0。旧关格内的资产仍可读取、减少和移出，新增、增量合堆和移动目的格必须已开放。完整 NOTI13 发送实际扩展格数，选角/重连恢复同一状态。商城扩展券的购买与使用合同由 [Commerce](Commerce.md) 维护。

携带上限为当前保存的基础 `inventory_limit` 加 `BagExpansion/8 × 10000`，基础Stats不改，成长重新计算基础值后仍保留阶段附加值。存量三阶段采用本次统一的附加上限政策；这不表示迁移恢复了不存在的历史重量账本。原生附加奖励常数及基础尺度的已证/待验边界见商城说明。

特殊资产保持完整153字节核心、独立详情Guid以及宠物原生uint32序号。新实例与详情Guid在相同事务分配；schema6序号表通过事务内UPDATE RETURNING分配非零pet serial，释放或SQL故障同时回滚序号。读写核对所有角色、普通表、邮箱reserved的UID/detail唯一和宠物serial唯一。统一 `LocalAssetMutations.PlanSpecialGrant`只接受完整pending baseline详情，未知特殊字段拒绝新增，旧实例只允许完整移动。回城共同变更允许State保持原值或清0，坐标与其他身份事实仍冻结，钱包/profile/receipt在一次提交内保存。

新增礼盒普通消耗品及装备使用 `PvfGiftItem` 显式区分完整获取策略：保留原PVF模板哈希、类别、绝对期限及已解析相对期限，每日删除取下一个UTC+8 06:00，已确认周删除取对应星期的下一个06:00；同时存在多个期限时取最早值，冻结到typed属性与Core56，提交和重连不续期。普通武器经 `LocalWeaponAsset.FrozenTemplate` 保留完整获取模板，位置转换不丢失期限或封装策略。原来已支持且没有新增获取元数据的模板保持原值，不因礼盒预热改写存档。`InitialSealed` 仅用于明确标记的普通装备，本服新获取策略采用Binding/Core13为1、Core89为0；这是基于已证实封装字段的本服初始化政策，未声称观察到原服授予帧。其他未知核心和detail仍不允许新增。`AccountAfterFirstTrade` 仅用于已核证的一次交易后账号绑定资源，新获得时交易次数为0；不把交易上限1当作已交易次数。原生完整核心的交易次数位于offset120，在现有119兼容行之外；NOTI13/14原生初始化将其置0，适用于这些全新实例。非零交易状态的持久化和投影未因此实现，不能随意占用Raw119字节。具体获取与使用边界见 [Commerce](Commerce.md#pvf-固定礼盒与普通自选礼盒)。

## 请求与投影

请求19严格读取28字节：`sourceList U8 / sourceSlot U16 / sourceTemplate U32 / count U32 / destinationList U8 / destinationSlot U16 / destinationTemplate U32 / destinationStack U32 / actorIndex U32 / state0 U8 / state1 U8`。actorIndex须FFFFFFFF、两个state须0；两端模板、目标数量、类别/槽/容量必须匹配完整当前快照，空槽模板为0。count0整实例交换；普通穿脱count1也保留完整实例，原生卸下允许空list0包格在source、非空list3原生穿戴格在destination，回复仍为count1。该反向规则仅适用于普通穿戴装备，不把空背包/仓库来源当作堆叠扣除；其余count>0仍要求非空source，堆叠支持部分移动、拆分和容量内合并。目标槽FFFF自动选择当前容器首个空格，不代表允许模板FFFFFFFF。移动须TownReady，当前副本Loading/Ready拒绝。武器与其他普通装备统一核对完整实例、锁/期限、槽类别及职业/等级，不因背包是否含其他物品而选择不同权限规则。

成功ACK19为11字节：`01 / sourceList U8 / sourceSlot U16 / count U32 / destinationList U8 / destinationSlot U16`。失败为9字节：`00 / error U16(4) / sourceList U8 / destinationList U8 / opaque U32(0)`。源Serve100 handler的早期4字节失败体未复制。

成功普通移动按ACK19→完整背包13→涉及的仓库13→穿戴14→完整Mode1投影；源或目标为list3/slot12时，再发送同一已提交角色的Mode0外观摘要，修复城镇换武器后需重新选角才能更新外观的问题。立即重放保持相同投影，失败不追加；范围和用户待验边界见[装备](Equipment.md#字节与验证)。

首次选角库存投影前，在原账号owner内清理已到期的普通每日删除堆叠：仅限list0/2/12、完整普通实例、typed期限与保存核心一致、当前已准备PVF与保存模板相符。每个删除实例的完整原行和检查时间保存为永久退休收据，与移除同一SQLite事务提交；未过期、资源不匹配及未支持的特殊实例不清理，不重算或延长保存期限。重登不重复删除。该清理不发送频道N1，不能代表客户端剩余时间显示已修复。

首次选角的Selected→TownLoading转换追加一次完整bag/worn/CERA和已支持容量的仓库快照；入口120/143、重复同步和副本同步边界沿用原合同。`OrdinaryBag`发送Gold槽0、Coin槽1及所有普通list0资产；购买、奖励、领取和移动不得用仅武器列表覆盖完整库存。客户端gold checkout按signed32读余额，因此仅wire视图上限int.MaxValue，存储uint32金币不丢失。`GameplayPackets`在第一次发送前构造所有body，回城全部Encode后在投影门内逐帧连续发送；现有SendAsync接口只接受单帧。`ProjectGameplayAsync`发送同一完整集合。actor/技能/任务投影由所属模块组织。

119字节库存行clone Raw119，只覆盖已证实槽U16@0、模板U32@2、数量或质量U32@6。装备另覆盖强化byte10、耐久U16@11、绑定byte13、增幅类型byte19/值U16@20、锻造byte0x57，来自当前冻结typed事实；其余字节保留。Expiry/Enchantment尚无已证实wire字段，保存并用于规则，不能自行选择wire偏移。NOTI14完整普通wear发送14个原生槽，空槽FFFFFFFF清除旧对象。

Actor Mode1/3使用 `LocalEquipmentView` 与独立 `LocalEquipmentPackets.ActorRow`逐字段构造；普通空向量行56字节，非空记录/插槽/选中列/晚段blob产生可变长度。记录和DWORD向量最多2、索引列最多3，晚段blob上限4/8/5；装扮socket/color上限30/4，光环借用详情有独立条件。依据源NativeEquipmentFields100与匹配33EDC30消费者，不能将Raw119截断成56字节。Mode0保留固定0..13摘要，Roster与Mode1/3使用完整wear；宠物槽26由特殊专尾读取，不能放入一般装备行。

Cargo13使用来源已证实的list2 `U16(8)/count U16/rows/U8(0)`，list12 `U16(0)/U32(0)/count U16/rows`；容量用于服务端校验，不写入未知字段。配套启动器在NOTI13的34022A7及NOTI14的3418486应用ItemRaw119，原始未适配reader的153字节不能直接用于此处。ACK19消费者33B21E0、失败公共消费者3A4201E与33B397A、穿戴清槽341871F/341873E/3418768沿用既有核证。来源参考固定Serve100 `fd59e68`，本迁移不复制独立owner、JSON存档或旧发奖入口。

## 验证边界

已知验证缺口：`SharedMaterialStorageTests.Upgrade`仍断言升级后版本为8，而当前初始化会连续升级到13；需要单独整理该迁移级别测试，不能登记为自动验证通过。

[AssetsTests](../../Server/tests/Serve100.Tests/AssetsTests.cs)保留原有10项边界覆盖。[GameplayAssetsTests](../../Server/tests/Serve100.Tests/GameplayAssetsTests.cs)有6项共同资产验证。[EquipmentAssetsTests](../../Server/tests/Serve100.Tests/EquipmentAssetsTests.cs)追加全部普通槽允许/拒绝、独立98B条件actor向量、SQLite穿戴交换/恢复/切角、特殊身份和序号回滚、State回城原子恢复，以及真实TCP普通装备穿脱重放切角。[DatabaseMigrationTests](../../Server/tests/Serve100.Tests/DatabaseMigrationTests.cs)含历史v1～v5保留、schema5/6完整DDL故障回滚与辅助对象保留。

count1反向卸下覆盖全部普通槽、纯武器及混合背包的完整UID/typed属性/Raw119/detail保持，空来源数量、陈旧模板、未知位段、锁/过期、错误类别与非穿戴目标仍拒绝。独立SQLite夹具覆盖零变化prepare、放弃prepare、实际SQL失败回滚及新owner重读；真实TCP使用独立28B空包格→戒指21请求，核对11B ACK、9B拒绝、完整bag/wear/actor包序、立即重放与重新选角。请求诊断同时保留count、destinationStack和城镇/副本phase，区分字段拒绝与场景屏障。

以上只使用合成数据和隔离数据库。自动测试、真实资源/full回放和原生客户端UI分开记录；新增穿戴、堆叠、仓库、wallet及typed特殊字段效果的客户端UI均NOT_OBSERVED。装备战斗加成汇总、打造、交易/拍卖/公会与多人团本不能作为本资产层的已迁移能力交付。

普通新实例之外，统一 `SupportedNew` 接纳明确PVF礼盒装备的1～31升级值：typed属性必须与Raw119[10]一致，除该字节和字段外仍须通过原完整普通实例校验。禁止用此入口夹带附魔、增幅、锻造、不明detail或其他核心字节；已有实例仍受冻结身份与数量守恒校验。此合同服务于[装备升级礼盒](Commerce.md#装备升级礼盒)，不自动接入装备改造操作。
