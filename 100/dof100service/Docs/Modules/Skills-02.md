# 普通技能、快捷栏与成长（第 2/2 篇）

> 返回索引：[Skills.md](Skills.md)

## 事务、协议与组合投影

`PrepareGameplayChangeAsync`同时核对账号owner/epoch、角色及账号资产revision、完整profile和资产事实，在一个SQLite事务中保存变化。提交前验证实际 `ProposedAccount/ProposedAssets`，包括新UID、钱包、收据和特殊资产；确定COMMIT后一次发布。取消、Dispose及已知回滚不发布；未知COMMIT保留原因并退休owner，重连读取事实。技能学习不另开存储事务。[Assets](Assets.md)、[Storage](Storage.md)和[Framework](Framework.md)说明共同合同。

| 原生操作 | 当前边界与投影 |
| --- | --- |
| C2S29 | `3+4*n`或再加4字节未知尾；tree/count、ID/退还标志/等级增量、mode逐项校验；成功ACK含实际SP/TP及改变行，失败为0+U16错误码 |
| C2S483 | 正文恰好2字节：tree:U8、action:U8；成功ACK为`01 tree automatic:U8`，失败为`00 error:U16`；当前已初始化角色无论成功或业务失败均先发送NOTI19，再发送ACK483 |
| C2S28 | 完整12字节：context/source/destination各U8、contextIndex:I32、mode:U8、检查尾:U32；普通本人为index=-1/mode0；成功ACK为`01 context source destination`，失败为`00 error:U16`；保留检查尾，不以其授予其他业务权限 |
| NOTI19 | 长度前缀protobuf，完整等级、位置、SP/TP；当前频道对应的集合镜像到两个原生显示树，显示树索引不是存档选择器 |
| Actor Mode1 | 普通频道从实际Gameplay、决斗频道从DuelSkills构造投影，再由 `LocalSpecialAssetsModule.Decorate` 填已学集合，完整ID/等级镜像到两树；快捷位另由NOTI19提供，普通/特殊穿戴或回城重建保留该集合 |

城镇初始化后投影技能；任务完成升级后重发技能与actor，随后由资产模块投影完整库存、穿戴、仓库和钱包。回城恢复在真实城镇位置确认后构造完整actor/资产/技能包组，沿用原生拆场顺序。这里的发送和静态消费者核对不能证明实际技能窗口、快捷栏或施放已被客户端正确使用。

本版静态依据为SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`的分析输入：C2S28发送RVA `03F78E40`允许vector内的位置并对`<14`额外核资源属性；ACK28消费者`033A07C0`按4字节成功正文实际移动/交换。ACK换槽函数`03F754E0`校验vector边界后交换skill指针，不排除12/13；结合用户提供的Y/Ctrl两格，删除服务端对这两个位置的额外拒绝。捕获的`00080EFFFFFFFF00D4188AE0`明确表示快捷位8移到14，不能将该捕获写成Y/Ctrl操作样本。ACK29消费者`0339E760`中错误码21对应“不存在的技能”，217对应“无法学习指定Lv的该技能”；本服不存在的职业技能返回21，等级/分支上限拒绝返回217。静态分析输入与受保护运行EXE哈希不同，不把这份输入称作运行文件；具体对应与原始切片保存在私有研究材料。本次REA环境检查失败（Node版本和JDK不满足要求），已用核对原始PE字节的汇编继续分析，未声称获得新的Ghidra反编译或客户端UI通过。

同一分析输入的op29发送RVA `03F6DD1C`先调用购买准入`03F62F50`，主分支上限读取于`03F63085`、比较于`03F630E3`，达到主上限后才检查 `runtime+2A8+branch*24+(stage-1)*8` 副上限；通过后才构造学习请求。普通购买准入不按fitness集合成员拒绝，等级函数`03F5CBF3`计算`base+(rank-1)*interval`。18项觉醒上限parser `05877B71`按阶段外循环、分支内循环写入；旧12项parser为 `05877C2D`，loader `03F678F9`归入每分支三个副上限。折扣parser `05878049`读取任务ID和逐级折扣，loader `03F6C1F4`搬入运行时，购买准入 `03F632A5..03F6336A`核对任务完成并扣减成本。第三觉醒gate parser `058789A6`读取整数/布尔对，loader `03F6CFA0`建立运行时map；消费者缺口及本服策略见上文。

## 验证边界

同一SHA256分析输入的初始化发送RVA `0373E240`、ACK483消费者 `03722990` 与窗口tick `0373A7E1` 表明：ACK只设置显示树及自动学习标志，不返还SP；NOTI19尾部调用 `0373EF80` 解除等待，自动学习算法 `039D23F0` 随后构造mode1增量请求。ACK29消费者 `0339EECD` 识别mode1，尾部自行解除技能窗口等待；其附属C2S778的未知字段不作为技能购买成功依据。本版日志实际出现483正文`0001`被记录为UnsupportedOpcode且未回复，与该等待路径一致。以上是原始字节与汇编核对，原始输出留在仓库外，不代表客户端UI验收。

[重置规则测试](../../Server/tests/Serve100.Tests/LocalGameplayRulesTests.SkillReset.cs)覆盖免费等级、折扣、不可购买特殊技能/未消费TP保留、重复、未知技能、依赖与溢出拒绝；[自动加点TCP测试](../../Server/tests/Serve100.Tests/GameplayFullFlowTests.SkillAuto.cs)覆盖483→NOTI19→ACK483→29 mode1的实际帧顺序、保存失败回滚、重复不写、非法模式和重连存档。自动加点按钮及实际职业方案效果为NOT_OBSERVED，由游戏内验收确认。

[LocalGameplayRulesTests](../../Server/tests/Serve100.Tests/LocalGameplayRulesTests.cs)覆盖批次前置、退还免费等级、拒绝特殊模式、成长/疲劳边界、独立协议字节、严格PVF形状、一次性初始化和隔离SQLite重连。`f1f8f90`专项验证为Release零警告/错误、7项通过，并实际只读预热16职业的默认技能；这只证明相应代码身份的资源兼容。最终整包basic/full及组合流程以绑定候选提交、BuildId和DLL的交付报告为准。新增技能学习、快捷栏、升级数值及施放的原生客户端UI均为NOT_OBSERVED，Sent不作为PASS。

[转职觉醒技能测试](../../Server/tests/Serve100.Tests/LocalGameplayRulesTests.AdvancementSkills.cs)覆盖主副上限转置与OR、免费等级保留、累积授予、SP折扣/退款/溢出和三觉门槛前后状态；Full的既有实际PVF入口共享同一Provider，加载16职业并核对全部开放分支的一至三觉授予、幂等和实际剑魂折扣。原始PVF扫描、PE切片及未闭合消费者记录留在仓库外研究目录，不把自动验证或静态结果称为客户端窗口/施放验收。

Y/Ctrl槽修复复用上述同哈希汇编证据，扩展现有槽位规则、SQLite与TCP用例，验证12/13移入、移出、交换、被动技能拒绝、保存失败回滚、旧owner拒绝及重连NOTI19恢复。初始自动分配顺序不变，技能等级和SP/TP不因拖动改变；实际UI仍由用户验收。

[TP规则测试](../../Server/tests/Serve100.Tests/LocalGameplayRulesTests.TpSkills.cs)验证混合批次、独立余额、逐级退款、前置关系、免费等级、重置与职业更换、余额不足和溢出；[TP TCP测试](../../Server/tests/Serve100.Tests/GameplayFullFlowTests.TpSkills.cs)验证ACK实际SP/TP、保存失败回滚、重连和重复重置。实际PVF只读回归覆盖100级剑魂33技能自动方案，其中6个TP技能合计51点TP。静态证据复用上述同哈希EXE：自动分配RVA `039D2618`按资源字段选择点池，`039D9480`按索引读取余额；ACK29的 `0339F2EE..0339F2F8`把错误7映射到字符串 `0xB449`。实际失败请求与服务端拒绝日志对应，截图显示该字符串为决斗场限制；这不证明角色实际处于决斗场。代码与只读资源验证不代替客户端UI验收。

[独立加点规则测试](../../Server/tests/Serve100.Tests/LocalGameplayRulesTests.DuelBuilds.cs)覆盖旧JSON迁移、两套SP/TP与等级、升级增量、转职觉醒与任务退款；[决斗技能TCP测试](../../Server/tests/Serve100.Tests/GameplayFullFlowTests.DuelSkills.cs)覆盖一次复制失败回滚、自动重置与学习、快捷栏回滚、跨频道保存及重连的NOTI19/Actor投影。客户端UI为NOT_OBSERVED。

## 鬼剑士默认指令优先级

鬼剑士默认“三段斩：按住方向 + Z”和“上挑：Z”的重叠输入由[配套启动器](../../ClientTools/Launcher/README.md#启动边界)调整原生输入注册表的指令顺序。服务端 NOTI19 和锁定配置不为此新增字段，资源指令保持原样；实际输入匹配、技能资格与状态切换仍由原生流程负责，自定义指令保持原样。注册后和匹配前会复核默认指令顺序；本地已实测走路、跑步和单 Z 三种输入，其他流程不据此登记通过。

## 风云崛起道场技能

任务2672/2674使用[训练技能owner](../../Server/src/Serve100.Game/LocalDuelTrainingSkills.cs)，与[训练任务](Quests-01.md#风云崛起第35步)共享阶段提交。动作2/3分别为临时重置/重置后自动加点，成功先NOTI19再ACK483；自动方案仍由客户端读取skill/autoskill的PVP列表，不把etc/pvpskilltree的分段当作角色等级。原生C29 mode3沿共同SP/TP/技能行格式，末尾mode3在0339EF20额外触发任务第一阶段。仅该owner接受mode3，mode2不是已证C29道场请求。

训练N19沿现有field2两份style结构，投影当前临时技能及10770初始SP、0 TP，不增加未知protobuf字段。ACK29返回临时剩余点数和变更行；C28 mode2只允许当前style、无其他角色context的快捷栏互换。永久技能/SP/TP和快捷栏不改变，完成/放弃后以及其他场景恢复当前频道的永久配置投影，名单/换角/退出清空临时owner。单owner最多一份255行快照，查询不读PVF、无后台任务。

匹配AF映像原生039C513D..51AD分别取得下一级门槛和技能静态门槛；039C53E1调用02350460，039C53E8只将35/50与静态门槛比较，不能用35/50替换玩家实际等级压低所有技能rank。自动学习成功与任务第一阶段同事务，重连后已完成阶段保留但临时rank需重新自动加点。10770是本服临时训练预算，未将PVF点数表未知索引冒称为原服公式。游戏内按钮与连击操作仍为NOT_OBSERVED。
