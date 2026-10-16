# 普通即时经验道具

入口为[44分派](../../Server/src/Serve100.Host/LocalExperienceItemModule.cs)、[经验规则与执行器](../../Server/src/Serve100.Game/LocalExperienceItems.cs)和[资源目录](../../Server/src/Serve100.Infrastructure/Resources/LocalExperienceItemResources.cs)。普通背包及快捷栏中的纯`[etc] 0`道具，按`increase status type`接入固定经验、百分比经验和等级分段经验；不按名称或某一个胶囊ID判定。

## 资源与经验计算

令`T(L)`为从等级L升到L+1的累计经验阈值，`T(0)=0`。公式读取角色当前等级及本服同一成长表。

| PVF效果 | 原生状态enum | 本次核对的登记模板数 | 奖励 |
| --- | --- | --- | --- |
| `[expUp] N` | 1 | 80 | N |
| `[expUpByPercent] P` | 2 | 20 | `floor((T(L)-T(L-1))*P/100)` |
| `[expUpByTable] lo hi N ...` | 5 | 11 | 当前等级落在含两端点的区间时取N |

百分比基数是本级所需经验，不是当前已获得经验或剩余升级经验。固定值和百分比各只有一个正I32参数；等级表须为完整三元组、正奖励、1～100范围且顺序不重叠。原生对重叠表取首个匹配，本服在冻结目录时拒绝这种歧义。没有当前等级对应行时拒绝使用。`maximum level`是使用资格，不把本次奖励强行截断到该字段所写等级。

本次PVF摘要为`6D3791116A6242C4BDDB39726650BE77AC95EE19EA7679FE7FBE28B1240CC60F`，共111个登记模板；该数量是资源验证基线，不是生产ID白名单或运行时固定摘要限制。定义通过现有获取/已有资产恢复/模板准备入口冻结，使用命令不重新读PVF。带额外未知效果、action、未知分类或未闭合/重复块的物品整体拒绝，不只执行其中的经验效果。

## 使用资格与购买元数据

最小/最大使用等级、16职业mask及`impossible jobs`来自实际字段。缺省最小等级1、最大等级99；满100级拒绝消耗。10012130禁止job11（at swordman）；10316571只允许fighter，10319771只允许at mage，490707265只允许mage。10313510说明文字写Lv1～99，实际字段为96～99，使用按字段校验。

111个模板均没有`action usable place`、`cool time`或`cooltime group`，因此不添加统一城镇限制或额外冷却。当前允许存活角色在已就绪城镇或当前已加载副本使用；加载、死亡、结算和等待回城确认时拒绝。若后续资源显式提供已支持的地点或冷却字段，仍按该定义执行；公共冷却组0有效，缺字段才按模板独立计时。

来源必须是list0的开放普通格或[快捷格3～8](Assets.md#消耗品快捷栏)，匹配槽、模板、完整实例及资源摘要，至少一个单位。锁定、仓库、未开放格、过期、生命周期缺失截止时间和非普通核心拒绝。22个模板有绝对期限，13个有相对天数，5个每日删除；期限在获取时由完整模板规则物化并保存，使用、重连不能重新计算相对期限。旧实例缺少应有截止时间时拒绝。

`need material`是购买费用。10315402、10316244、10316565、10318842、10002954、10320728这6个模板有购买材料；其中10002954没有限购，其余5份`purchase limit`为账号每周5或3次。目录校验这些块，但已持有道具使用时只扣胶囊，不再次扣材料或累计购买次数。购买入口仍须履行自己的费用及限购合同。

`item category`在本集合只有空块或`event`活动分类；event自身不构成普通使用门禁。`display exp up info=1`只控制预览UI，不能解释为结果等级上限。`impossible contents`中的hardcore mode用于硬核模式资格，当前服务器只有普通角色；charac cargo、ban redeemitem属于仓库/兑换操作限制，不把普通背包使用变成对应操作，也不据此开放仓库或兑换。`disible limit dungeon`等其它分类继续拒绝，不能由event推广。

## 协议与事务

复用[普通44包体](../../Server/src/Serve100.Protocol/LocalPotionPackets.cs)：C2S class1/op44共15B，依次为`slot U16 / list U8 / nativeReference U32 / template U32 / reserved U32(0)`。成功ACK为12B：`01 / slot U16 / list U8 / nativeReference U32 / template U32`。失败仍须完整12B：`00 / error U16 / list U8 / nativeReference U32 / template U32`，不能只发公共短失败。

本版客户端的纯etc经验成功消费者释放pending并消耗旧来源，不在ACK44中再次增加角色经验。因此服务端在同一个角色owner、串行命令和prepared资产事务中提交扣源、累计U64经验、等级成长、相应技能成长及冷却；普通消耗不写永久奖励领取账本。SQL失败、取消或丢弃prepared不扣源、不加经验；未知COMMIT保留原异常并退休owner，由重连读取持久化事实。

ACK44必须在完整背包13之前，使客户端仍能找到旧来源。当前城镇成功顺序为ACK44、已提交Actor Mode0/1、技能/任务及资产视图；副本成功顺序为ACK44、已加载角色成长37、背包13。两种顺序都是按本版消费者设计的本服同步方案，未声称来自原服完整流程抓包。

同连接、场景、完整请求和提交后版本均相同的即时重放不再扣源或加经验，回复失败ACK并同步已提交快照。不同请求按当前源数量和资格重新处理；帧序号不是永久业务身份。提交后的发送失败不撤销或重跑已提交成长。

## 本版静态证据

目标客户端SHA256为`AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，ImageBase=`0x140000000`；下表地址均为RVA，VA=ImageBase+RVA。函数切片由REA6.5.0/Ghidra12.1.4分析，并对回原始PE汇编和字节。原始客户端、PVF文本、切片及逐项清单留在仓库外。

| 结论 | 原始调用/字节锚点 |
| --- | --- |
| etc为kind0x0B | `052F2905: 0F85F6130000`跳`052F3D01`，`41C78424BC0700000B000000`写resource+7BC=0B；工厂039E8561～039E8575进入03B038E0 |
| expUp状态1 | literal0533686A之前的`05336864: 0F854F090000`跳`053371B9: B801000000` |
| expUpByPercent状态2 | literal05336991之前的`0533698B: 0F8521080000`跳`053371B2: B802000000` |
| expUpByTable状态5 | literal05336CED之前的`05336CE7: 0F85B0040000`跳`0533719D: B805000000` |
| 参数与公式 | 052F1C44～052F1CBF写状态+8F8和参数向量+908；0532BE20中固定0532C0B4～0532C0CE，百分比0532C037～0532C0A1，等级表0532BF26～0532BFB3 |
| 普通44发送 | 库存03B31F29调用vtable+318，03B324E5～03B324F3进入03B33930；03B34836～03B34935写44及15B参数 |
| 成功不在本地加经验 | ACK033CA7C0→033CAB43→03B38080；kind0B跳过本地效果vtable+310分支，03B387BF～03B3885F扣源；纯三族没有+1408附加动作 |
| 购买材料 | 052F10FB～052F1175解析resource+78；03B082FA～03B08321复制到实例；购买UI04A9B672～04A9B723读取，04A9B6E8作价格修正、04A9B6ED乘购买数量；普通44使用链不读此费用向量 |
| event与预览 | event前支05331715→053320DC返回8；03B088FA～03B08907复制分类bit8；display exp up info解析052F1C10～052F1C37写resource+170D，04B2BBB3用于预览 |

标签静态map的literal必须对应其**前面的ready快捷分支**。早期研究中曾误把etc记作kind0C、level up ticket记作action35，均已按原字节撤销；正确分别为0B和39。三类直接EXP状态1/2/5已独立重核，未受相邻标签偏移影响。

`[jumping lv]`action193属于既有[直升胶囊](Commerce.md#赛丽亚dpl商品与直升100胶囊)的507合同；`[level up ticket]`action39、无action的`levelUpByTable`状态6、`expPercentUp`经验倍率状态、动态CrackOfDimension及宠物/荣誉/公会/通行证经验仍分别处理。已证计算公式不能代替尚未闭合的发送和成功消费者。

## 验证

[ExperienceItemResourceTests](../../Server/tests/Serve100.Tests/ExperienceItemResourceTests.cs)的合成用例覆盖三种参数、完整获取身份、16职业、期限、购买字段及未知效果/畸形块拒绝；full用例通过当前配置PVF逐一读取111个登记模板，核对80/20/11、职业、期限、购买字段和代表性完整表值。

```powershell
.\Tool\Commands\TEST.bat --group ExperienceItemResourceTests
.\Tool\Commands\TEST.bat --suite full --group ExperienceItemResourceTests
```

测试只证明其实际执行的代码与资源范围，运行结果以绑定源码和程序集身份的测试报告为准。客户端UI为**NOT_OBSERVED**。用户验收背包双击、快捷栏、经验条及跨级成长、最后一个单位、职业和等级边界、到期拒绝、城镇/副本、重连及重启后数量与经验；资源解析或合成TCP不能代替这些结果。
