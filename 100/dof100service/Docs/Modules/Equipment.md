# 普通装备与专用穿戴投影

当前范围包括普通武器、护甲、首饰、辅助装备的完整实例与已证实原生槽，以及[时装、宠物与宠物装备](SpecialAssets.md)的专用详情。数据库、角色列表、Mode0/1/3、首轮城镇与回城投影读取同一个角色快照。城镇请求19接入背包/仓库/穿戴移动与交换，详细合同见[Assets](Assets.md)。[商店和任务](../GameplayMigration.md)经共同事务授予普通物品；不默认发装备，不提供强化/增幅/附魔、耐久消耗或装备战斗加成汇总。

入口：[LocalEquippedWeapon](../../Server/src/Serve100.Game/LocalEquippedWeapon.cs)、[角色存储](../../Server/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs)、[Host角色适配](../../Server/src/Serve100.Host/LocalEntryModule.cs)、[装备字节](../../Server/src/Serve100.Protocol/LocalEntryPackets.cs)。

## 保存与读取

`local_weapon_assets`统一保存包内和穿戴武器的独立instance_id、template_id、quality_seed、耐久上限/当前耐久、最低等级、职业mask、物品脚本hash和原始119字节行。原生Actor武器槽为12；不能把旧服务端内部槽11直接当作线上槽。旧九列`local_equipped_weapons`为list3/slot12的兼容视图，既有LocalCharacter读取继续得到同一武器事实，不维护第二份武器实例。

初始化由角色schema显式迁移v4统一资产表，保留原角色、返回点和历史武器实例。角色与穿戴武器在同一读取事务中成为一个不可变LocalCharacter，由既有账号owner、epoch和revision管理。读取拒绝不合职业/等级的穿戴存档；城镇穿脱由既有串行owner在同一prepared事务移动实例并增加角色revision。位置保存继续保留资产；替换登录、断线或正常重启后读回实例的实际包格或穿戴位置。

普通创建只经已验证商店、任务或系统邮件的共同业务入口，没有任意模板的客户端授予接口。维护存档须正常停服、确认账号owner已释放、备份完整数据，再核对资源及实际事务规则；不得在线直接改表。模板目录在监听前准备，存量属性保持冻结，不随资源更换默认重算。

## 魔法封印解除

城镇金币模式的393请求经现有Commerce owner执行，入口为[规则与临时抽取策略](../../Server/src/Serve100.Game/LocalMagicSeal.cs)、[PVF预热](../../Server/src/Serve100.Infrastructure/Resources/LocalPvfMagicSealCatalog.cs)和[协议](../../Server/src/Serve100.Protocol/LocalMagicSealPackets.cs)。支持PVF明确标记`[random option] 1`且费用、稀有度、等级、分类与三档词条参数齐全的普通装备。截图模板101010374的20级稀有装备金币费用为150。卷轴模式、已有词条、锁定、期限、强化等改造或不明核心/detail拒绝，不扣金币。

礼盒依赖注册普通装备时同步预热其魔法封印参数，避免后续普通模板预热因已注册而跳过解封目录；已持有装备启动恢复和GM物品预热共用此路径。实际PVF回归覆盖太刀101010374与轻甲下装100120178“密制鱼骨绑腿”，后者20级稀有，解封费用同为150金币；重复注册保留同一解封定义。

费用、词条池、档次权重、数量范围及品质区间来自PVF；以下组合方式为用户授权的**临时服务端策略1**，不宣称还原原版：按非负权重归一化选择档次，在该档允许的数量区间内按数量权重选词条数；逐条按组及组内权重抽取，排除已经选中的词条编号；两个品质比例各自选择加权品质区间，在区间均匀取值后映射到该档`different weight`上下限，四舍五入并限制在区间内。seed独立取0～255。以后可以替换生成策略，已保存实例不随PVF或算法变更重抽。

结果保存为`LocalItemAttributes.MagicSeal`中的最多三个词条及两个品质比例、seed、实付金币、模板资源hash和策略版本，复用现有attributes_json，无数据库结构迁移。一次prepared事务只允许一个原背包UID从无词条变为有效typed状态，同时扣除对应金币；原品质、耐久、核心、detail、其他物品和角色事实全部保持。重复的同场景/版本/请求走既有有界重放；其他再次请求因已经解封而拒绝，不重扣、不重抽。SQL失败完整回滚，未知COMMIT沿既有owner退休合同处理。

背包、仓库、穿戴及Actor投影由Protocol将已保存语义覆盖到随机词条字节，原始核心保留；恢复读取实际结果。`MagicSealResourceTests`、`MagicSealProtocolTests`与`CommerceIntegrationTests`的Magic seal用例覆盖资源、独立字段向量、真实SQLite失败/恢复及TCP393。客户端词条窗口、装备显示和实际属性效果为NOT_OBSERVED，由用户游戏内验收；本功能不表示服务端装备战斗加成汇总已经实现。

普通武器支持已验证的 `[required job skill]` 职业与技能映射。普通礼盒奖励沿用同一原始类型 token 校验并完整保存映射；缺失、损坏或用于非武器的资格字段不能经礼物兼容解析绕过。新穿戴及交换中的新穿戴要求当前职业对应技能实际已学且等级大于零；卸下不要求满足该资格。映射随实例完整保存，参与冻结比较。旧存档缺字段时保持未知资格，只能由已准备目录中模板编号、资源摘要及完整元数据都匹配的定义恢复；没有证据的旧武器仍可展示和卸下，不能据缺字段授权新穿戴。规则、真实 SQLite 领取与恢复覆盖见 `WeaponQualificationTests`，本次新增光剑的客户端穿戴画面尚未观察。

## NPC装备修理

城镇原生23由 [修理规则](../../Server/src/Serve100.Game/LocalEquipmentRepair.cs) 通过既有Commerce owner处理。支持可见、有item shop资源绑定的NPC，修理普通背包单件、普通穿戴单件或两者全部损坏装备。核对当前owner、城镇就绪、原实例UID/完整字段、开放格位和冻结资源；仓库、时装/宠物、锁定、期限及强化/增幅/锻造/附魔或未知detail不在本轮范围。NPC身份与剧情可见性在规划和SQLite写入前分别核查，不能用同名NPC或旧回复授权别处修理。

普通费用取装备的`grade`、`repair price`、`durability`和`equipment/pricetable.tbl`的`repair cost`。本轮沿用匹配客户端基础倍率1、非快捷模式的计算顺序：先对`repairPrice × (grade + 5) / 10`作整数除法，再以单精度依次乘修理系数、除最大耐久、乘缺失耐久，最后加0.5并截断；逐件计算后相加。例：生锈的武士刀27601，grade3、repair price1680、最大45、系数0.08415，0耐久修满113金币、10耐久修满88金币。缺失/变更资源或溢出拒绝，不以客户端报价扣款。VIP、自动/快捷修理、特殊费用倍率及耐久消耗尚未接入，不能将此基础公式宣称为全部装备和契约的完整原生计算。

扣金币、恢复耐久和完整修理receipt同一prepared事务保存，不改变UID、品质、绑定、其他资产或成长。独立的`PrepareEquipmentRepairAsync`复用原SQLite连接/事务并重验目录报价；通用资产写入不能仅附一份自造receipt就修改冻结耐久。全部修理预检整组，任一来源或余额失败均不部分提交。无损坏时不扣款、不保存、不增加revision；同连接即时重放只投影已提交事实，换序号再次修理已满耐久也不重复扣款。未知COMMIT及旧owner继续沿原终止/恢复合同处理，不凭缺少ACK补扣费用。

确定提交后ACK23携带绝对金币和完整原生字段，再发送普通背包和穿戴绝对更新。失败回复完整错误外壳并保留连接；具体拒绝原因写诊断，不声称所有原生提示文本已逐项匹配。字节和来源见[23协议](../Protocol.md#npc装备修理23)。`EquipmentRepairTests`覆盖独立字节、费用、实际SQLite回滚/恢复和TCP；游戏内NPC菜单、报价、耐久显示与重连由用户验收。

## 后续改造规则

完整背包、穿脱、获取、改造及特殊 detail 的统一规则见[资产功能接入约束](../AssetRules.md)。这些规则约束当前及后续资产业务；角色投影不是资产写入或奖励发放入口。后续获取调用统一的实际资产能力，实例 UID、完整核心/detail、角色金币、账号点券与领取资格/receipt 在所属业务同一事务维护；移动和存取保留原实例，不能只凭模板再造物品或用 SQL `REPLACE` 改变 UID。

强化、增幅、附魔等特殊数值、成功/失败规则及字段必须确认匹配 100 客户端和本版 PVF，不能直接套用 95 的阈值、概率或字节。读取、位置保存、登录和迁移继续保留既有武器身份与属性，不默认重算或推断补发奖励。临时占用、批量规划和提交后投影的 owner/epoch/revision 边界见[并发、事务与响应延迟](../ConcurrencyAndLatency.md)及[Storage](Storage.md)；按实际功能接入，不预建空平台。

## 字节与验证

角色列表与Mode0使用已核证的摘要行，Mode1完整形式及Mode3使用独立条件装备语法。匹配100客户端33EDC30的普通全空条件向量为56字节，实际存量可有变长条件尾；不能将op13/op14的119核心截断或用零尾代替完整详情。普通穿戴槽、清空通知与Raw119字段依据详见[Assets](Assets.md)和[Protocol](../Protocol.md)。

实现入口为LocalEntryPackets及LocalEquipmentPackets；独立条件消费者与旧武器向量见LocalEntryTests/LocalWeaponTests，完整普通槽与真实SQLite/TCP穿脱见EquipmentAssetsTests。特殊详情另有SpecialAssetsTests及IntegrationTests。合成物品和TCP通过不能证明客户端画面。

城镇普通武器槽12发生穿上、替换或卸下时，在既有ACK19→完整背包13→穿戴14→完整Mode1之后追加Mode0外观摘要，复用装扮移动已使用的外观刷新路径。摘要取本次已提交角色，卸下时槽12明确发送FFFFFFFF；立即重放再次投影同一结果，不重复提交。背包/仓库整理及其他普通穿戴槽不追加此通知，失败不发布新外观。用户已确认旧路径换装后仍显示旧武器、重新选角后恢复正确；本修复的在线刷新画面仍待用户验收，TCP测试覆盖通知顺序、实际武器编号、卸下清空、重放和保存失败。

2026-10-11匹配客户端已观察物品27601“生锈的武士刀”和27712“屠戮之刃”的穿戴及物攻面板。前者最低3级、耐久45，物品脚本为`equipment/character/swordman/weapon/katana/kat_worn.equ`；后者最低55级、耐久45。对应测试角色的面板物攻分别为30和1504，这些数值仅适用于当次等级、基础属性和资源组合，不能作为任意角色的固定预期。

测试角色的等级与武器通过维护者授权的离线存档操作准备，不是在线发放、升级、经验或职业成长功能。本仓库不包含这些玩家存档；正常新建角色仍为1级且没有武器。特殊出血、条件增伤及全部物品效果没有完整验收，不能由武器显示成功推导其全部属性已实现。首房间普通攻击和伤害压缩的观察范围见[Combat](Combat.md)。实际存档、资源探查和运行诊断保留在私有目录。

本次Assets普通武器背包与穿脱是后续实现，尚未实际运行客户端画面验收。op19、op13清包格和op14清穿戴格已追到匹配原生消费者；新增自动用例与目标UI须分别记录结果，不能把以上旧穿戴截图、Sent日志或合成TCP测试当作本次拖动、双击与失败提示已通过。
