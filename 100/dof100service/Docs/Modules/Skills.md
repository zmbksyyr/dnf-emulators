# 普通技能、快捷栏与成长

当前角色的已学技能、SP/TP、经验、职业分支、疲劳和HP/MP保存在同一个 `LocalCharacter.Gameplay`。技能请求经过已有 `GameSession` 串行owner，以共享资产事务保存；没有第二套技能存档或发奖owner。

入口：[技能规则](../../Server/src/Serve100.Game/LocalSkills.cs)、[初始化与执行器](../../Server/src/Serve100.Game/LocalGameplayExecution.cs)、[技能PVF目录](../../Server/src/Serve100.Infrastructure/Resources/LocalSkillCatalog.cs)、[成长规则](../../Server/src/Serve100.Game/LocalProgression.cs)、[成长PVF目录](../../Server/src/Serve100.Infrastructure/Resources/LocalProgressionCatalog.cs)、[Host](../../Server/src/Serve100.Host/LocalSkillsModule.cs)和[协议](../../Server/src/Serve100.Protocol/LocalSkillsPackets.cs)。

## 明确初始授予与旧角色政策

监听前按职业预热 `skill/skilllist.lst`、职业技能清单和character初始技能。初始授予来自 `[initial value]` 中完整的 `技能ID/等级/参数` 三元组；当前只接纳参数1，冲突等级、陌生类型、缺失技能或资源失败会阻止准备完成。主动技能按0、1、2、6、7、8、9、10、11、3、4、5顺序安排快捷位；其余从102起安排未绑定位置。不会把多余技能排到不存在的快捷位12以后。

Native100职业9的初始技能33（`skill/DemonicSwordman/EquipLightSword.skl`）明确授予一级，但技能文件没有 `required level`。仅当角色PVF明确授予该技能、且整个等级声明缺席时，目录允许缺省一级门槛；未授予的普通技能缺失门槛，以及空、零、多值门槛、缺失最大等级或消耗仍拒绝。失败诊断包含职业、技能ID、授予等级、character、职业清单、技能路径和具体原因。准备失败不会留下已准备标记。

新角色模板直接保存初始化profile。旧角色只在 `Initialized=false` 时、选角后的首次城镇同步前执行一次新增玩法字段初始化：缺失技能采用本职业一级默认技能，缺失SP取一级SP表，TP/经验/GrowType取0，疲劳及上限取156，HP/MP取已保存stats上限；stats中已有对应玩法值优先。保留原等级、stats、武器、库存和钱包，不补历史升级SP或物品。该政策是本服新增字段初始化，不称为恢复原PVF存档。标记与profile在同一事务保存，重连及第二次初始化不再授予。

## 学习、退还与快捷栏

普通SP技能支持一次批量学习或退还等级。请求允许tree0/1/255、mode0，技能ID在批次内唯一；三个context操作同一已保存普通集合，成功ACK回显请求context，NOTI19向两个显示context投影相同集合。客户端context1是实际显示状态，不是原生自动镜像；本服尚未提供两套独立build。TP、固定等级技能、特殊购买消耗及feature技能拒绝。TP字段持久化并投影，但没有迁移TP取得、消费或独立技能树。

每个普通技能按本职业PVF清单、角色等级、`required level range`、最大等级与分支上限核对资格；`skill fitness growtype`及`skill fitness second growtype`是分类数据，不能用集合Contains覆盖显式分支上限。`GrowType`低四位为分支、高四位为觉醒阶段；本模块不会因学习请求改变职业或分支。例如鬼连斩282要求15级、每2级增加一阶资格、首级20SP，资源明确给分支0和5各50级上限；fitness仅列5不能阻止未转职首学。邻近鬼步283的分支0上限为0，仍拒绝。逐级按 `purchase cost` 计价，短表最后一项沿用至后续等级。退还不能低于PVF免费授予等级，余额不足、SP溢出、槽耗尽或任一条非法均拒绝整个批次。

前置技能在最终完整集合上校验，允许同批学习前置及其依赖，也允许同批退还依赖及前置；只退前置而留下依赖会失败。新主动技能优先使用0～11空位，否则使用102～254；被动技能不占主动快捷位。拖动请求允许已学主动技能在0～11快捷位及14～254的普通未绑定位置间移动，支持与另一已学主动技能交换或移入空位；不会改变技能等级或SP/TP。位置12/13的原生辅助语义仍未闭合，当前业务拒绝；被动技能、空源、相同端点、255端点、未知context、其他玩家contextIndex及决斗mode也拒绝。完整但不合资格的op28返回失败ACK并保持连接，不作为格式错误断线。

学习包表达等级增量，没有永久业务收据。重复op29按当时已保存等级和余额再次执行资格检查，不能把帧sequence当成学习幂等键；快捷位移动重复也按当前端点检查。提交后发送失败不会撤销已经保存的等级或SP，重连投影当前存档。

## 经验与疲劳

当前经验来源是已接入的任务完成，以及显式本地委托模式下已校验、已提交的怪物死亡；副本来源和收据要求见[Dungeon](Dungeon.md)。经验为累计U32，按 `character/exptable.tbl` 连续升级，当前上限90；一次跨多级逐级累加 `etc/sptable.etc` 的SP，超过U16拒绝。升级按本职业、当前分支的character成长表更新成长字段，保留其余已保存字段；HP/MP上限加9800/10500是既有模板沿用的本服规则。

本服经验活动使用启动时冻结的 `Gameplay:ExperienceMultiplier`，默认1，支持1～100的整数；十倍活动设置10。两个实际经验来源先按原任务或怪物规则算出普通奖励（含等级惩罚、怪物类型、副本倍率及取整），再按活动倍率相乘，单笔饱和到U32上限。无经验任务、被动对象及Boss无归属清场仍为0；通关结算不额外授予第二份怪物经验。累计经验封顶、多级成长、SP、等级上限、疲劳、物品和金币规则不随活动改变。配置、关闭及重启入口见[Setup](../Setup.md#配置与数据库)。

首次奖励沿用原共享事务，实际经验保存到永久领取或死亡收据；重复请求核对冻结事实，不再次入账。断线重连及活动倍率变化后查询已领取任务，返回原领取经验，不补发或再次乘倍率。怪物死亡的精确重放仍要求输入来源hash和奖励资格相符，倍率不同会因来源冲突拒绝；服务端重启后不恢复原副本run。活动只影响生效后首次合法奖励，不按现有等级回补经验。怪物经验来源hash包含非1倍活动身份，普通1倍保持原来源hash；它不修改PVF或任务目标hash，也不改变原生协议格式。活动后的游戏内经验条、升级及任务提示仍需客户端实际验收。

疲劳采用UTC+8每日06:00日界，在实际扣除时刷新。普通入图扣1且零疲劳拒绝；第一次进入新的可访问房间再扣1，回访、同房间和加载重放不重复扣。非入场扣除最低为0，已经入场的角色不会仅因疲劳耗尽被强制回城。扣除与角色profile、共享资产版本和副本状态发布共同完成；服务器不会把客户端声明的击杀当作开门资格。

## 事务、协议与组合投影

`PrepareGameplayChangeAsync`同时核对账号owner/epoch、角色及账号资产revision、完整profile和资产事实，在一个SQLite事务中保存变化。提交前验证实际 `ProposedAccount/ProposedAssets`，包括新UID、钱包、收据和特殊资产；确定COMMIT后一次发布。取消、Dispose及已知回滚不发布；未知COMMIT保留原因并退休owner，重连读取事实。技能学习不另开存储事务。[Assets](Assets.md)、[Storage](Storage.md)和[Framework](Framework.md)说明共同合同。

| 原生操作 | 当前边界与投影 |
| --- | --- |
| C2S29 | `3+4*n`或再加4字节未知尾；tree/count、ID/退还标志/等级增量、mode逐项校验；成功ACK含实际SP/TP及改变行，失败为0+U16错误码 |
| C2S28 | 完整12字节：context/source/destination各U8、contextIndex:I32、mode:U8、检查尾:U32；普通本人为index=-1/mode0；成功ACK为`01 context source destination`，失败为`00 error:U16`；保留检查尾，不以其授予其他业务权限 |
| NOTI19 | 长度前缀protobuf，完整等级、位置、SP/TP；同一普通集合镜像到两个原生显示树，不提供两套独立存档 |
| Actor Mode1 | 统一 `LocalSpecialAssetsModule.Decorate` 从实际Gameplay填已学集合，完整ID/等级镜像到两树；快捷位另由NOTI19提供，普通/特殊穿戴或回城重建保留该集合 |

城镇初始化后投影技能；任务完成升级后重发技能与actor，随后由资产模块投影完整库存、穿戴、仓库和钱包。回城恢复在真实城镇位置确认后构造完整actor/资产/技能包组，沿用原生拆场顺序。这里的发送和静态消费者核对不能证明实际技能窗口、快捷栏或施放已被客户端正确使用。

本版静态依据为SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`的分析输入：C2S28发送RVA `03F78E40`允许vector内的位置并对`<14`额外核资源属性；ACK28消费者`033A07C0`按4字节成功正文实际移动/交换。捕获的`00080EFFFFFFFF00D4188AE0`明确表示快捷位8移到14。ACK29消费者`0339E760`中错误码21对应“不存在的技能”，217对应“无法学习指定Lv的该技能”；本服不存在的职业技能返回21，等级/分支上限拒绝返回217。静态分析输入与受保护运行EXE哈希不同，不把这份输入称作运行文件；具体对应与原始切片保存在私有研究材料。本次REA环境检查失败（Node版本和JDK不满足要求），已用核对原始PE字节的汇编继续分析，未声称获得新的Ghidra反编译或客户端UI通过。

同一分析输入的op29发送RVA `03F6DD1C`先调用购买准入`03F62F50`，主分支上限读取于`03F63085`、比较于`03F630E3`；通过后才构造学习请求。普通购买准入不按fitness集合成员拒绝，等级函数`03F5CBF3`计算`base+(rank-1)*interval`。本次仅修正有明确主分支上限的普通学习门槛；觉醒副上限的原生OR规则、每分支3项的物理布局与资源默认值仍待独立完整接入，现有副上限处理未由本次验证扩大支持范围。

## 验证边界

[LocalGameplayRulesTests](../../Server/tests/Serve100.Tests/LocalGameplayRulesTests.cs)覆盖批次前置、退还免费等级、拒绝特殊模式、成长/疲劳边界、独立协议字节、严格PVF形状、一次性初始化和隔离SQLite重连。`f1f8f90`专项验证为Release零警告/错误、7项通过，并实际只读预热16职业的默认技能；这只证明相应代码身份的资源兼容。最终整包basic/full及组合流程以绑定候选提交、BuildId和DLL的交付报告为准。新增技能学习、快捷栏、升级数值及施放的原生客户端UI均为NOT_OBSERVED，Sent不作为PASS。
