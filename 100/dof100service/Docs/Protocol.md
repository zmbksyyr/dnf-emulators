# 协议与证据

普通NPC交易 op21 的 body+12、op22 的 body+0 是商店资源 [NPC] 的网络身份，可与地图放置NPC不同；shop编号仍是 .shp 资源ID。共用商店按当前可见地图NPC的role引用反查资格，原始发送链与资源证据见[普通商店合同](Modules/Commerce.md)。本项没有改变包体长度或成功/失败格式。

商城整单64的已接入类型、装扮属性Core11、完整外箱期限Core56、宠物栏13/详情105与账号限购851统一见[商城购买合同](Modules/Commerce.md)。851为完整替换快照，不可把单条增量伪装为全表；购买与开箱是独立事务；固定金秋佳期礼盒510开箱见同一合同，其他礼包使用或宠物孵化不由购买成功推导。

每个协议用例记录transport、方向、class/opcode、字段偏移/宽度、长度和条件尾、回复及通知顺序，并链接实际Protocol实现。

## 礼盒使用160与510

[LocalCommercePackets](../Server/src/Serve100.Protocol/LocalCommercePackets.cs) 接入C2S/Game/class1/opcode160的普通自选分支：`slot U16 / openCount U32(1) / category U8 / subcategory U8 / selectedId U32 × N / attributeRowCount U8(0) / tail U8(0)`。解码体长为10+4×N（N=1..255），选择ID前没有单独数量字段；两个类别坐标、完整长度、不同有效ID和零属性尾均严格校验。带属性行的变体未接入，不能截断后按普通请求执行。

成功ACK160（S2C/Game/class1）为 `01 / hint U8(0) / boxId U32 / sourceSlot U16 / opaqueCount U32(1) / displayMode U32(0) / rewardCount U16 / rewards`，固定头18B，每奖励10B：`itemId U32 / quantityOrSeed U32 / usedTradeCount U8(0) / attachType U8`。数量使用实际已提交的堆叠增量，普通装备使用已提交QualitySeed；账号绑定attach=5，自由交易attach=0。两个末字节不是稀有度。opaqueCount/displayMode字段保留未知命名，1/0是本服普通单次开盒呈现政策，不宣称来自官方抓包。失败为 `00 / error U16`。先ACK160，再完整NOTI13，消费者仍需读取旧来源槽。

510固定包请求为 `slot U16 / selectionCount U8 / (itemId U32 / option U8) × selectionCount`；当前固定包只允许selectionCount=0，自选资源不接受510替代。成功ACK510为 `01 / sourceSlot U16`，然后完整NOTI13；失败同为00+U16错误。两种开盒的资产原子性与支持范围见 [Commerce](Modules/Commerce.md#pvf-固定礼盒与普通自选礼盒)。

依据为映像基址0x140000000、SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E` 的客户端原始字节：160发送RVA38B9AFD..38B9CDF，ACK注册33CD863..33CD872→33C8060；38EFC00将第二U32写临时字段，与38EEBB5..38EEBFD读取Core6后的字段相同，再经38F4010/30DED39进入实例，证明quantity/seed语义。新实例交易次数0的初始化链为3402299→398D70→398E05/09→52539D0，14对应3418432/39。REA/Ghidra因本机运行依赖不足未完成，使用同哈希PE有界反汇编复核；36份必要输出、11998条指令与原始字节一致。静态分析和合成TCP通过不代表客户端UI已验收。

## 证据边界

区分线上原始帧、解压/解密后的包体和启动器适配后的原生分发视图。未知字段保留，不按名称猜用途。重复请求是否重放、拒绝或再次执行，由具体玩法定义。

| 依据 | 可以证明的范围 |
| --- | --- |
| 原始抓包/完整帧 | 实际线上字节与具体操作对应 |
| 原生发送/读取代码和运行时观察 | 字段、分支和实际消费路径 |
| 资源与脚本 | 已解析且有来源的资源事实 |
| 明确项目设计 | 自定义规则，不能冒称原生事实 |
| 独立合成测试向量 | 编解码和边界验证，不能证明客户端已触发 |

当前PublicSamples全部为独立合成；历史原始验证保持显式外部读取。公开样本逐项声明来源与公开范围。原始、脱敏推导和合成不得混标；生产writer输出不能作为自身reader正确性的唯一独立证据。

外部原始证据留在本地，通过显式路径验证。保留严格的原清单指纹和失败行为，不默默回退合成样本。Git纳入的三个配套资源及运行必需的本地PVF以[交付说明](BundledResources.md)为准；Script.pvf由用户自行提供并校验，不加入Git。其他profile、完整抓包、转储和密钥不进入仓库，解码配置内容不进入错误输出。

客户端已有功能的回复格式可由原生读取逻辑分析，然后用实际界面和状态验证；暂时没有旧服务器实现不构成必须放弃的条件。

同账号玩家邮件接入94/315/324，邮箱管理95/96/97/99/134保持完整63bit身份；字段、原生发送/消费地址、分页、独立153字节预览和依据限制统一见 [Mailbox](Modules/Mailbox.md)。96未加载数量与324回应沿用来源服务端合同，不能称为当前客户端抓包观察。完整NOTI13头U16为扩展格数，原生3401D83读取后右移3得到阶段，再交398E960/398DE40更新库存；发送实际0/8/16/24，不能一直写0。商城三阶段扩容仍使用64/53/13，通用实物扩容券的422路径没有因此接入。

普通装备协议使用[资产说明](Modules/Assets.md)中的已证实原生槽。NOTI13/14由配套启动器在34022A7/3418486读取完整119字节核心；普通穿戴通知14包含14个槽及FFFFFFFF清空行。Actor Mode1/3的33EDC30装备创建行是独立条件语法：[LocalEquipmentPackets](../Server/src/Serve100.Protocol/LocalEquipmentPackets.cs)逐字段构造记录向量、DWORD向量、索引列及有界晚段blob，空普通行56字节，非空行可变长度；禁止截取库存核心替代。源Serve100 fd59e68的NativeEquipmentSlots100/NativeEquipmentFields100核证原生槽和读取器；本仓库[EquipmentAssetsTests](../Server/tests/Serve100.Tests/EquipmentAssetsTests.cs)使用独立98字节条件向量和槽9借用摘要向量，属于合成协议验证，客户端UI为NOT_OBSERVED。宠物槽26使用专用尾字段，装扮还需socket/color条件块，由特殊资产模块维护。

## 魔法封印393

C2S/Game/class1/opcode393包体恰为4字节：equipmentSlot:U16、scrollSlot:U16；金币模式scrollSlot=FFFF。原生发送03B2CF28..03B2CF61和本地失败帧`20 00 FF FF`分别确认编号、字段与槽32；旧服务端记录UnsupportedOpcode，之前未接入。地址为RVA，研究映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，映像基址0x140000000。依据为同哈希原字节/有界反汇编；REA环境检查缺JDK21且Node版本不足，没有成功Ghidra反编译结果。

原生032D5130读取库存核心偏移47的数量，48～4A三个词条编号，4B～4D第一比例，4E～50第二比例，51种子，52改造索引，53标记及54～56改造词条。两个比例为百分比输入，03B40950取两者均值，03B42600选择属性对应比例，03B41F30插值实际属性；032D5AC0设置生成显示数值用的种子。首次解封设置索引FF，不伪造已经改造的词条。Actor条件语法仍由LocalEquipmentPackets单独编码。

本服确定提交后先NOTI14绝对更新金币与目标119字节行，再发class1/393成功体`01`；拒绝使用公共结果/错误前缀`00 00 00`，不扣费。03A41FD2/03A4201E确认公共U8结果与失败U16错误；匹配运行时393没有专用class1回调，结果窗口03253740从库存取装备。该通知顺序是依据消费者设计的本服方案，没有冒充原版成功抓包；客户端UI仍NOT_OBSERVED。抽取参数与临时策略边界见[装备](Modules/Equipment.md#魔法封印解除)。

## 米娅通讯器507

仅接入米娅通讯器10312154的原生action239。[LocalCommunicatorPackets](../Server/src/Serve100.Protocol/LocalCommunicatorPackets.cs)解析C2S/Game/class1/opcode507的19字节解码包体：slot:U16、list:U8、reserved:U32、action:U32、argument0:U32、argument1:U32，偏移依次为0、2、3、7、11、15。list/reserved/argument0/argument1必须0、action必须239；无command echo，不接受44或510作为别名，也不按此格式开放其他507 action。

S2C/Game/class1/opcode507成功体8字节：result=1:U8、slot:U16、list=0:U8、action=239:U32。拒绝体10字节：result=0:U8、error=0:U16、slot:U16、list=0:U8、action=239:U32。error0是已追明的通用拒绝分支，无条件尾；不借未核实错误码输出成功或未知尾字段。成功提交后发送ACK507、NOTI23、NOTI24，资产/技能/任务完整重建复用真实C35恢复屏障；同一次未完成转场的重试只重发这些通知，不重做业务。

匹配研究映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、image base `0x140000000`。本段地址均为RVA。`use action packet`从052F1D6E..94写resource+891，真实使用入口03A03820在03A03EB5检查此字段并到03A04090；action239进入03A04274，03A04299/2BF/2CE/2E1/2F0/2FF依次写上述六字段。04FB0330只构建13字节帧头，不能将头中opcode算作包体echo。507消费者039EA3D0在公共result/error前缀后按slot/list/action读入；00032F00注册的回调表不包含239，成功switch经039EC6AF/039EC5FC到039EB00E且无239尾读取，失败error0经039EC487通用分支返回。依据是同哈希原始字节及有界汇编；本轮REA环境检查因Node/JDK版本不足未取得新Ghidra结果。

任务原生kind72由0597F046写quest+480=0x48。507成功在039EA4E3派发item-use event9，03026EA7..03026F04校验kind72及item后走0302BB50，发送显式C33 trigger0x10；NPC event4经03025F10，在030260D4..03026162核对kind72、最后intData项NPC和已用物品计数后发送trigger0x20。两者沿现有7字节33语法，增量和零尾均为0。初始/已用待会面/已会面Remaining投影为513/512/0。`unlimited waste`在052F3C79映射类型18，039EA4EC..4FB跳过物品扣除。

507→23→24→真实35是复用匹配消费者及既有恢复屏障的服务端方案，未取得原版服务器的完整通讯器抓包。独立协议向量和Host用例见[MainlineCommunicatorTests](../Server/tests/Serve100.Tests/MainlineCommunicatorTests.cs)；客户端UI为NOT_OBSERVED，实际使用及会面由用户验收。

## 九件装扮自选礼盒160

匹配客户端SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，image base `0x140000000`，以下为RVA。发送038B912A..038B9415经04FB2AA0/U16、04FB26C0/U32和04FB2680/U8写包：slot:U16、openCount:U32=1、category:U8、color:U8、九个template:U32、abilityCount:U8=9、九组(template:U32, ability:U8)、extraCount:U8=0，共91B。2026-10-15两次点击的实际请求与此形状一致；无ID数组前置计数，数量由PVF分类决定。其他形状不进入九件套领取。

运行中class1/160回调表指向033C8060；公共结果前缀后，成功在033C8105..033C813E读取warning:U8、sourceTemplate:U32、sourceSlot:U16、openCount:U32、windowMode:U32、rewardCount:U16，033C8365..033C838D按每项读取template:U32、quantity:U32、flags:U8、attachType:U8。当前九件装扮结果为warning0、openCount1、mode0、count9，各项quantity1/flags0/attach0，完整体108B。033C8972失败只使用公共U16 error，不读取成功尾；本路径通用拒绝为`00 00 00`。通知13提供真实完整实例，结果列表不负责发奖。没有原服成功抓包，不将此实现构包声明为原服样本。

M孔原生token0xD34在05324350跳表到05324910，再经05324917到05324B85返回FFEF；同进程只读符号表核对`[M socket]`到该token。05692700明确30B的五组(U16类型,I32徽章)布局；30B容量与库存suffix消费者沿用特殊资产协议依据。REA doctor因Node版本与JDK环境不足未取得新Ghidra结果，结论使用匹配映像原始字节、有界反汇编及有限只读运行时表，原始材料留仓库外。UI为NOT_OBSERVED。
