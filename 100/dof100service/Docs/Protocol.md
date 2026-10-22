# 协议与证据

## 升级券410

普通`[level up ticket]`确认使用为class1/C2S410，正文`slot U16 / list U8`共3B；成功回复12B为`01 / slot U16 / list U8 / EXP增量U32 / SP增量U16 / TP增量U16`，失败仅`00 / error U16`。原生成功回调消费旧来源并增加经验/技能点，必须先于完整角色及库存替换；不能改用507或通用单字节成功。来源、失败/重放、事务、原始消费者地址及本服投影顺序见[升级券](Modules/LevelTickets.md)。

## 技能类型切换260与角色资格投影

本节依据AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E客户端，ImageBase `0x140000000`，以下均RVA。C2S/Game/class1/opcode260正文为当前页U8（0/1）及公共校验尾U32，共5B；不是目标页。发送入口 `03D93A40`，写当前页在 `03D93B35..03D93B3C`。S2C同class/opcode成功 `01 + 目标页U8`，失败 `00 + error U16LE`；`0339FB60` 消费者中1表示需要购买扩展，19表示地区不允许，235为无双决斗场限制，不能把235用于所有场景。成功仅在持久提交后发送，之前N19分别投影两个技能树及各自SP/TP。

N2模式0在 `03747FD2 -> 0374F240 -> 03750B55 -> 0374AC00` 读取技能类型。`0374AC26 -> 05078B10` 恰读1B；`0374ADA2`符号扩展、`0374ADA7`比较AL与FF。非FF调用 `03D9D050(1)` 设置actor+8DEC，并可在 `03D9D072`显示B418“可以使用技能类型2”。FF仅选页0，不清解锁位。当前无额外条件尾的单人物编码中，该字节位于正文长度减6处，前为U16、后为U8和U32。

真正模式1/3实体读取分别为 `0374DA70` / `03752010`，不是上述 `0374AC00` 的调用者；模式1在 `0374DE4E`内联读取，模式3在 `037524A4 -> 0374D6E0`读取。三种模式均从同一存档投影0/1/FF；未开通为FF。现场模式0曾发00、后续1/3发FF，足以产生误开通提示。保留包长、其余字段、现有启动器适配及PVF。该证据不定义首次购买第二页的内容。

821的购买复用C64及既有购买应答，不生成普通物品实例。提交完成后沿购物车回复ACK64、钱包及背包投影，再发N2模式1及模式0、N19提供两套完整技能与SP/TP；此通知组合依据各客户端消费者接入，尚无原服完整购买包序样本，用户已于2026-10-21确认购买及切换通过。首次额度依据用户明确的两套总预算1:1行为，业务规则见[技能模块](Modules/Skills.md)。模式1在0374DF8C/0374DF8F检测本地角色并跳过style应用，不能单独完成本地开通；模式0在0374ADDE/0374ADE0调用03D9D050，后者03D9D059写actor+8DEC。重复购买等技能业务拒绝在C64域映射已有商城错误20，不把C260错误19交给商城回复编码器。

N19不能通过空第二页请求客户端自动生成点数：tree默认构造`001556A0/00155715`把SP/TP清零，解析器`0015A990`将field1/2写入相应标量，消费者`03416503..03416511`无条件调用`03F7A780/03F7A3A0`写入。省略整个第二页会跳过它的setter，也不构成初始化。服务端须提供两套实际保存的点数和技能行。


## 装扮期限字段

AF044客户端038EEBB5读取装扮Core+6，经03AEA0C9保存到对象+1258。03ACAD80以非零判断有期限，03ABC830按有符号剩余秒倒计时；永久为0。N2 Mode1/3的Actor行第二U32经033EDD48/033EE334还原到同一Core+6。N13、N14与Actor均按保存的ExpiresAt投影剩余秒，不能发送装备QualitySeed；宠物仍使用独立期限字段和永久-1。读取器、UI条件和已到期投影选择见[装扮剩余期限](Modules/SpecialAssets.md#装扮剩余期限)。REA6.5.0/Ghidra12.1.4反编译已与原字节、虚表和Actor调用者核对，UI未观察。

## 背包获取与原生分类提示

S2C/Game/class0/op14 的普通背包正文为 `list U8=0 / count U16 / rows`；沿配套启动器现有 119 字节行适配，槽 U16@0、模板 U32@2、数量或品质 U32@6。数量为提交后的绝对值；模板 `FFFFFFFF` 清除此槽。金币/复活币仍为槽0/1钱包行。同格替换实例先清旧槽再插入新行，不能把两个相同槽放进一个差量正文。没有新增提示字段或 opcode。

匹配映像 SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、ImageBase `0x140000000`，以下地址均为 RVA，VA=基址+RVA。N14 `0341930A C644242001` 将新增标记参数置1，`03419318` 调 `03B37500`；后者 `03B37776` 调 `030E0E10`，`030E0E71 C683EC06000001` 设置 item+6EC，`030E0E86` 经 `03B37200` 登记分类集合（容器+F8），`030E0F82` 通知 `03990EE0`。背包 `0397A5F0` 在 `0397A6B9..0397A744` 通过 `03B23F10` 查询分类，给非当前选中分类的控件设置提示。

N13 `034028C7 C644242000` 用参数0插入物品；初始化经 `03B24980` 到 `03B34E50`，`03B34E64..03B34E9A` 清空同一分类集合。因此获取后不得用完整 N13 覆盖增量提示。N14 的现存普通堆叠分支 `03418D91..03418DB2` 调 `030E0B30`（数量严格增加）和 `030E0A80`（数量相等也可提示）；装备构造 `03AB2C77 C7410802000000` 设置 kind=2，`030DD4D0` 的 mask1 判定不成立，转 `03418EEF..0341927F` 属性刷新分支，不产生新增提示。完整 N13 后补同装备 N14 不能替代真实插入。

Host 在同请求的提交前后资产之间确认净新增，将当前完整普通背包投影转换为 N14 钱包/变化/删除行，保留原 ACK 及其他容器包序；首次装载、移动、消耗、失败、重放保持原投影。独立字节与真实邮件 TCP 验证由 `ItemQuickSlotsTests` 覆盖，实际标签闪烁为 `NOT_OBSERVED`。本次复用同摘要切片并用 Capstone 5.0.7 核对有界函数原字节；REA doctor 因 Node 版本及 JDK 环境不满足而不可用，没有声称新增 Ghidra 结果。原始切片留在仓库外研究目录。

## 任务领取34失败提示

S2C/Game/class1/opcode34失败正文仍为`flag U8=0 + error U16 little-endian`，总长3字节，无成功尾。奖励模板未准备或不支持时返回本服扩展错误`0x7F01`（正文`00 01 7F`）；这不是已证实的官方错误码，需配套启动器。启动器显示“任务奖励配置异常，暂时无法领取”。原错误7（`00 07 00`）增加通用“任务领取失败，请确认任务条件和当前状态后重试。”提示，其他原生错误分类和成功ACK保持不变。只反馈已确认的业务拒绝，不把未知COMMIT转换成可重试错误。

依据同版AF044客户端、ImageBase0x140000000的ACK34消费者033AA100：原生033AC1FC的`66 41 83 F8 08 75 21`判断error8，其他未识别错误跳033AC224而不显示文本。本地入口仅为R8W=7/0x7F01提供UTF-16文字，以EDX=0x503、R8=文字跳转033AC215复用原生弹窗调用；error8继续033AC203，其他未识别错误继续033AC224。更早的error4等分支不变。安装与任务入口一同核对原字节、活动ACK栈、全部写入及失败回滚；机器码自测验证分支、完整中文及UI参数，真实TCP验证错误正文和拒绝不改变状态。客户端UI为NOT_OBSERVED。

## 技能操作指令锁定439/376

C2S/Game/class1/opcode439与S2C/Game/class0/opcode376均为`U32 length=512 + 512字节配置`，完整正文516字节，不额外添加检查尾。C439接收严格核对完整长度及前缀；配置原样保存，不解释未知位或当作业务授权。没有已核实的ACK439消费者，服务端保存后不追加通用成功ACK。

配置后256字节是两组各64个I16技能ID，FF FF为结束标记；前256字节包含其它原生配置，不能清零或只重建锁列表。缺省采用本版manager初始化的整块FF，并将U16索引0x5D（偏移186/187）置零。服务端首次选角同步在N19前发送N376，普通与决斗频道读取各自已保存配置。N376立即恢复配置，N19重建技能后再次应用已有配置。N19技能行的附加int列表及ACK29行尾标记属于定制操作指令，不能当成锁定位。

同号旧场景初始化376只有3字节正文，需要启动器映射到native362。启动器仅对完整19字节帧执行该映射，原生技能配置376（完整532字节帧）直接交376消费者。必须配套新启动器，否则旧的无条件映射会丢失锁定恢复；两种帧由独立向量及生成机器码模拟验证。原始线上编号与客户端分派视图分别保留。

静态依据为SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、映像基址`0x140000000`，以下均为RVA：UI切换`037365E4..03736607`读取`03F65680`并调用`03F6FF20`；`036C65C0`收集两个style的锁定技能，`036CCE30`发送439；`04FB25E0`明确先写U32长度再写payload。N376注册`033E88A3..033E88B2`指向`033D2F80`，再调用`036CAEE0`核对512并读取配置；其`036C8560`恢复锁定，N19在`03416881`也调用该恢复函数。初始化`036C5FC0`调用`052519C0`填FF，再经`05251A80`清除索引0x5D。原始汇编与字节证据留在仓库外；静态消费者与合成TCP测试不代表客户端UI验收。

## 瞬间移动药剂237

`LocalTeleportPackets`读取Game/class1/op237：旧入口完整16B解码体为`slot U16 / itemId U32 / list U8 / town U32 / area U8 / x U16 / y U16`；当前药剂选点入口完整17B，在上述字段后追加`nativeMode U8=1`。只接受这两种完整长度，保留尾字段到Game命令及诊断，不截掉未知尾；非空且非1的模式由业务拒绝，不当作药剂使用。当前接list0、由PVF`[teleport potion] 0`及已支持属性准备的真实快捷栏或消耗品来源；目标town限U8范围、坐标限有符号I16非负范围。`7FFF/7FFF`是默认位置选择，按已准备PVF落点解析，不能当普通坐标直接落库。其他道具或未知目标不获得通用成功。

ACK237仅共同成功字节`01`，失败`00 0000`；提交成功后按既有23→24切场景，并由真实C35恢复角色、库存和任务。即时重放不重复扣除。具体本服传送资格及事务合同见[药剂](Modules/Potions.md#瞬间移动药剂)。

依据绑定客户端SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址0x140000000。SoloTeleportConfirm发送RVA038D2997..038D2A10依次写七字段；02455DD3..02455E55另一个生产者使用同一字段顺序并写成对7FFF。药剂类型解析052F3316→052F3A9D写入native kind42；039E8412→040A6D50构造对应实例，040A71C0打开确认界面，03963383..0396341A发送17B，在03963413/03963415以U8写常量1。相邻无物品来源的分支写2/3，本服未接入其权限和费用，不解释为药剂。2026-10-22实际C237的17B包体与此生产者匹配，旧解析器因尾字节抛出`Unexpected field tail`；原始帧、异常及定向字节证据保留在仓库外研究目录。ACK237注册033CD61E..033CD626指向033C4660，该回调没有读取附加尾。REA/Ghidra环境检查因Node22.17与无有效完整JDK21未通过，没有新Ghidra结果。静态消费者与合成TCP不证明修复后的加载、落点和画面行为，仍为NOT_OBSERVED。

## 无色技能耗材18

与下节普通丢弃共用C18封套，但副本技能扣材由独立命令处理，不开放普通丢弃权限。实测正文`1000000010001A0A080210EF0218DD172001200001`为list0/context0、单条operation2、共享材料槽367、模板3037、数量1、尾字节1；数量2样本仅将条目count改为2。成功ACK保留operation2，数量1对应`010D0000000800120708EF02100118021800`，随后N13发送提交后的绝对库存。失败仍使用下节完整11字节ACK。

同一AF044客户端、基址0x140000000，RVA03DC38D0 `IRDCharacter::useSkill`每次创建材料列表，03DC4636调用03D27CC0检查技能所需物品；03DC46BC按来源选择03DC4708或03DC47DC调用03B28BE0，两个发送分支互斥，不是跨技能汇总。3037路径经0337A570设置`SAFE_MODE_SKIP_MOOCU_SKILL`，发送者03B291F2..03B2920D读取并清除，因此尾1不表示“在副本”。ACK消费者033A4C48读取slot/count、033A4CA1选择容器、033A4ED2调用03B1F110；后者内部混淆体未完整恢复。REA6.5.0/Ghidra12.1.4对03D27CC0定向分析成功，关键分支另与原始汇编核对。上述证据只授权已匹配的单条3037请求，不扩展其它operation2来源。

## 普通背包丢弃18

class1/C2S18为`U32 L / protobuf L字节 / state U8`，总长`5+L`，没有原生应用填充。protobuf field2(varint)为容器，field3为重复条目，field4(varint)为上下文；每条field1/2/3/4依次为operation/slot/template/count。必须完整、字段不重复、无未知字段，限制64条、总包体4096字节。当前服务端只准入list0/context0/state0及operation1；0/2/3/4/5等其他操作不能借用此路径删除资产。

2026-10-16实际城镇丢弃“生锈的青铜护肩”捕获23字节：`1200000010001A0C0801102B18CFD5E9BE012001200000`，表示普通背包43格、模板400190159、数量1、operation1。此前活动处理器强制按空16字节视图读取，导致长度异常断线。现非空完整条目交普通Commerce owner，原9字节/参考16字节空活动请求保持原合同；超范围业务拒绝保留连接。

ACK18成功为`flag1 / U32 L / RETURN`：RETURN field1=list0、repeated field2为slot/count/operation三标量条目、field3=0。上述护肩向量为`010C00000008001206082B100118011800`。count是本次删除量，之后N13完整背包使用实际绝对数量。失败为`flag0 / U16 error0 / U32 L4 / 08001800`共11字节；消费者先读protobuf再检查成功flag，不能仅发三字节通用失败。错误0仅是已核完整默认失败路径，不代表所有具体业务提示文本均已匹配。

客户端依据为SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址0x140000000：C18 sender RVA03B28BE0、条目赋值03B28FA6..03B2916D、serializer00151AB0；ACK18注册→033A49B0，RETURN serializer00151BF0、条目serializer00151C90、条目读取033A4BE0..033A4C8E及删除计划调用033A4ECA。参考服务端DLL951DED…的DeleteItemBodyBuilder及独立测试向量用于交叉核对字段映射，参考finalized32/16零尾不是本次原生请求填充。复用既有同哈希定向证据；本轮REA doctor没有生成有效诊断结果，没有获得新的Ghidra结果。原始材料留在仓库外，自动字节/SQL/TCP与客户端UI验收分开记录。

原生金币扩充请求972、状态938与完整成功/失败尾见[金币扩充](Protocols/GoldExpansion.md)，基础4亿、八阶段最高12亿的资源与客户端证据由该页维护。

## 直升100胶囊507/action193

`[jumping lv]`目标等级胶囊使用class1/C2S507，19B为`slot U16 / list U8 / reserved U32 / action U32 / argument0 U32 / argument1 U32`，action193，list/reserved/argument1均0。已转职及职业9/10直接argument0=0；普通未转职角色经原生UI318 kind5选择分支后仍发507，argument0为选择的grow1～5，不经过1880/494。仅允许资源确认的有效职业分支。目标等级由真实源槽的冻结资源决定，当前85/95/96/100级家族范围见[目标等级胶囊](Modules/LevelCapsules.md)。

ACK507成功8B为`01 / slot U16 / list U8 / action U32`，失败10B为`00 / error U16(0) / slot U16 / list U8 / action U32`，193无附加尾。客户端成功回调扣旧源一个，故ACK先于完整库存13；之后同步角色Mode0/Mode1（U64经验）、技能19、任务及资产。与任务券共用字节解析器，独立业务owner命令处理193，其余action透传既有模块。即时重放发送完整失败ACK并同步已提交快照，避免再次触发原生扣源。

证据绑定客户端SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，映像基址0x140000000：标签RVA0536ED66→05370989、注册039F22C7/039F22DA→039FCBA0，直接发送039FCCD7..039FCD62；UI表01F58EA8[kind5]→01F58A5C、01F58B48读取grow；ACK回调表00032F00无193回调，39EC600[193-64]重映射26→039EB00E。16段原字节/1065条指令复核，复用同哈希分析，未获得新的REA/Ghidra结果或游戏内UI验收。

## 疲劳恢复507/action58

`[add fatigue]`使用C2S/Game/class1/op507，完整19B：`slot U16 / list U8 / reserved U32 / action U32 / argument0 U32 / argument1 U32`，action58，list和三个其余U32均0。请求不携带模板、恢复量或native reference，服务端从源槽查冻结资源。复用`LocalQuestTicketPackets`公共19B解析器，由`LocalFatigueItemModule`只截取58，其余action透传原处理器；list非0关闭本次协议会话，不回显未知库存索引。

成功ACK8B：`01 / slot U16 / list U8 / action U32`；失败ACK10B：`00 / error U16(0) / slot U16 / list U8 / action U32`。action58没有额外尾。确定提交后先ACK，再N36的`used U16 / limit U16 / 0 U16 / 0 U16 / 0 U16`，最后完整库存13。立即重放用失败ACK及同样N36/13，防止再次触发成功扣源。恢复量保存在剩余疲劳，N36投影used=limit-remaining；不重建整套actor。独立样本slot65请求为`410000000000003A0000000000000000000000`，成功`014100003A000000`，失败`0000004100003A000000`。

本轮匹配AF044678…4507E、ImageBase140000000：发送03A04279～03A042FF，ACK039EA3D0/039EA42B～444读取公共字段；action58无符号低于switch起点0x40，走039EB00E无额外payload。N36消费者033FD128/132读取used/limit，033FD418更新used，033FD426～473更新limit。REA6.5.0/Ghidra12.1.4原字节切片成功，逐字段汇编核对；无action58专用尾不等于共享使用虚函数无本地副效，完整界限及资源覆盖见[疲劳道具](Modules/FatigueItems.md)。游戏内NOT_OBSERVED，未记录原服成功帧。

## 任务完成券507与预检1422

[LocalQuestTicketPackets](../Server/src/Serve100.Protocol/LocalQuestTicketPackets.cs)接入C2S/Game/class1/op507，解码体严格19B：`slot U16 / list U8 / reserved U32 / action U32 / argument0 U32 / argument1 U32`。当前只接受list0、reserved和两个argument均0，来源资源与action须匹配。已证动作119一觉、122二觉、241三觉、130指定任务、77外传、99成就、101全部、137辅助、181主线、183侧线、171GM券。`use action packet=0`不代表无需请求；130有独立确认回调，仍发送同一507。239通讯器继续交原处理器。

S2C/class1/op507成功恰8B：`01 / slot U16 / list U8 / action U32`；失败采用安全error0的10B：`00 / error U16(0) / slot U16 / list U8 / action U32`。以上11动作无额外成功尾。客户端成功回调先在旧槽删除或减一，故服务端先ACK，再发角色Mode0/Mode1、技能19、完成标志356、活动/可接受任务及权威完整库存；所有帧先构造后发送，不添加普通34奖励尾。

77和101先通过1422发送源模板ID U32；成功只回`01`，失败`00 00 00`，预检不扣券、不写任务。客户端成功后按模板找到源槽，再发送507；1422目标0仍沿免费过去任务预检，1449合同不变。171客户端先发送176文本`//lvclear 90`，随后507；本服不因此授予GM权限，仅处理经过持券校验的507。

130的使用前回调RVA039F6090在039F6277/039F62B4调用03019380/030193E0，按资源参数查活动vector与候选vector；没有命中便不进入确认发送链。21 handler033EF8D0经033EFB1E→02FFBE10把field4 ID加入owner+A0候选vector，正是030193E0的读取集合。故装备栏任务即使只有完成券执行能力，也须在符合展示资格时进入21；不得用伪造561活动项或356完成位替代。以上复用同SHA256的原字节证据，未改507字节格式，未观察客户端UI。

证据绑定客户端SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、映像基址0x140000000。发送RVA03A04274..03A04304、130回调03A032F0..03A03386，ACK消费者039EA3D0/039EA521/039EA535，1422预检0302C600、回调03007800，GM文字039FBAB0。44个有界范围、12786条指令及5个虚表指针已逐字节复核；REA/Ghidra因Node/JDK环境不满足未完成，使用同哈希原字节分析。该证据证明字段与包序，不证明原服完整批量筛选算法；具体本服规则及不确定券范围见[任务模块](Modules/Quests.md#任务完成券)，客户端UI保持NOT_OBSERVED。

普通NPC交易 op21 的 body+12、op22 的 body+0 是商店资源 [NPC] 的网络身份，可与地图放置NPC不同；shop编号仍是 .shp 资源ID。共用商店按当前可见地图NPC的role引用反查资格，原始发送链与资源证据见[普通商店合同](Modules/Commerce.md)。本项没有改变包体长度或成功/失败格式。

商城整单64的已接入类型、装扮属性Core11、完整外箱期限Core56、宠物栏13/详情105与账号限购851统一见[商城购买合同](Modules/Commerce.md)。851为完整替换快照，不可把单条增量伪装为全表；购买与开箱是独立事务；固定金秋佳期礼盒510开箱见同一合同，其他礼包使用或宠物孵化不由购买成功推导。

C64券购买仍为`payment U8 / gift U8 / count U8 / hasCoupon U8`后接每行15B：`avatar U8 / ability U8 / model U8 / commodity U32 / detailCount0 U8 / detailCount1 U8 / couponTemplate U32 / couponSlot U16`。当前payment/gift及两组detailCount均0，hasCoupon必须等于全单是否存在用券行；券槽只接受实际普通消耗栏槽位，FFFF不能作为来源。AF044映像RVA04CFB9D2→02BD0750→02BD0950生成hasCoupon，02BD0510替换目的SKU，04CFBBB5→03B20610查真实来源槽；035210B0按库存数量和可用购物行生成逐单位选券项。ACK64/0339BFC0不承担扣券，提交后沿已有ACK、钱包53及完整库存13投影。kind45券来源经039E8050进入03B038E0普通构造，无新增detail。完整REA切片、原字节和合成19B向量保存在外部研究目录；未观察原服成功抓包及本机客户端UI。

C64首字节0同时适用于普通CERA及普通金币报价；1由商城`mileage`页4生成，不是金币枚举。RVA02BF4F30→02BDF5CB→04CFB8C9确认页模式，04CED39C与03A6E390读取row+34金币费用；每行费用从已冻结服务端报价取得，不信任客户端另报金额。金币购买仍使用普通24B ACK64，随后钱包53和完整背包13，实际金币由背包头投影；这是本服已验证包序，非原服抓包声明。

851也包括账号月period102及角色永久period0：月截止取北京时间下月1日06:00；永久行使用客户端识别的0x7FFF53F0无重置标记，已购剩余0。账号周period101为周一06:00；旧周四桶的有限兼容与角色永久拥有检查见商城合同。日/周/月/永久均按同一次权威快照完整输出，不能把永久额度计算成次日恢复。

851沿用`count U32 / (restriction U32, nextReset U32, remaining U32) × count`，现在同时合并已批准的账号周限制及当前角色日限制141/142/226。原生02BED22C识别period1，02BED23B按scope选同版dstr986A（当前角色今天）/9868（每个帐号今天）；scope0必须取当前角色保存计数，不读账号周表。首次入城即使该角色无购买记录也发送完整额度，避免沿用上一角色的零额度；购买、恢复及完整资产刷新都使用同一合并投影。普通C64请求与成功/失败回执格式不变，flag1=1只绘制`cs_eventtag_cn.img`，不添加请求字段。

每个协议用例记录transport、方向、class/opcode、字段偏移/宽度、长度和条件尾、回复及通知顺序，并链接实际Protocol实现。

## 礼盒使用160与510

[LocalCommercePackets](../Server/src/Serve100.Protocol/LocalCommercePackets.cs) 的 `ReadGiftBoxUse` 接入C2S/Game/class1/opcode160的两个原生形状。普通 `[booster]`0/1与`[booster random]`0请求恰为 `slot U16 / openCount U32(1)`，共6B；原生40954E0在4095503创建160，4095513写U16槽，4095525写U32常数1，409552A立即发送，没有类别或选择尾。资源kind分别为10hex/11hex，共用4093680派生工厂和40940C0使用路径；不能因名称random另造opcode，也不能将任意批量openCount当作已证请求。

自选形状为 `slot U16 / openCount U32(1) / category U8 / subcategory U8 / selectedId U32 × N / attributeRowCount U8(M) / (template U32, ability U8) × M / extraCount U8(0)`，解码体长10+4×N+5×M，N=1..255、M=0..N。ID向量前没有数量字段，N由资源类别及完整尾共同确定。Protocol保留结构合法的候选解码，Game以当前来源资源确定唯一有效选择；类别坐标、不同ID、属性行身份、能力资格和完整尾均需匹配，不能截断属性行按普通请求执行。`[booster selection]`0/6同kind27hex进入选择窗口；尾值6本身不改变网络形状。带额外非零选择尾的其他变体仍不由本合同开放。

成功ACK160（S2C/Game/class1）为 `01 / hint U8(0) / boxId U32 / sourceSlot U16 / opaqueCount U32(1) / displayMode U32(0) / rewardCount U16 / rewards`，固定头18B，每奖励10B：`itemId U32 / core6Equivalent U32 / usedTradeCount U8(0) / attachType U8`。第二U32沿完整核心Core6的同一字段：普通堆叠取本次已提交增量，装备与宠物装备取已提交QualitySeed，宠物取事务物化后的非零NativeSerial；装扮沿专门合同取1。金币ID0、复活币ID1为钱包授予数量，ID2是胜利的证明而非CERA。不能用后续库存刷新掩盖错误的quality/serial。两个末字节不是稀有度。opaqueCount/displayMode保留未知命名，1/0是本服单次开盒及普通结果窗口政策，不宣称来自官方成功抓包。失败为 `00 / error U16`，3B，无成功尾。提交后先ACK160，再完整普通/对应特殊NOTI13及需要的宠物105；消费者仍需读取旧来源槽，这一通知顺序是匹配消费者的本服方案。

attach已证原生枚举为：0=默认/`[free]`，1=`[trade]`，2=`[trade delete]`，3=`[sealing]`，4=`[sealing trade]`，5=`[account]`，stackable另有7=`[trade limit]`、8=`[trade limit account]`。按资源及实例状态保留，不能把英文trade直接等同自由交易，也不能把所有装扮结果写0。装备tag到4由52CEB74的独立attach解析证实：字符串8809340、tokenED9，经52CEDFD到52CEF26写resource+C=4；stackable分派52F458F不能代替装备分派。`[avatar trade]`经52CEECE/tokenEF3到52CEF07设置模板+6C8=1，再由52CEF10写attach1，不能将这个模板资格flag伪装成自由交易或实例绑定。stackable的7/8分别由52F490B/52F4900写入。`[trade limit max]`独立保存到resource+13E0（52E9529），max0是原生合法的不可交易配置；不能与独立交易条款+638或Core120已交易次数混同。Core13是attach3/4使用的封装状态flag，不是账号绑定枚举；40A32FC/40A3326按attach选择是否采用该flag，30DD602/30DD60B区分attach3的非零/零状态。ACK160预览强制flag1并不能单独证明原服所有新奖励的默认实例值；本服具体新建策略与交易限制仍由[资产](Modules/Assets.md)维护。Core89的特殊attach改写与魔法封印词条独立，不因attach3就生成魔封详情。

510请求原生为 `slot U16 / selectionCount U8 / (itemId U32 / option U8) × selectionCount`；当前 `[usable cera package]`0固定包只允许selectionCount=0，共3B，自选资源不接受510替代。成功ACK510为 `01 / sourceSlot U16`，失败为`00 / error U16`，均3B。35914B5/35914D7会在成功回调删除旧箱或扣1，所以必须先ACK510再完整NOTI13，避免先刷新时误扣复用原槽的新奖励。`[cera package]`0与`[cera booster]`0/1不是usable包别名；尚未闭合其统一普通库存开启入口，不能根据资源语法直接套160/510。开盒的资产原子性与实际支持范围见 [Commerce](Modules/Commerce.md#pvf-固定礼盒与普通自选礼盒)。

源物品的 `[usable period]` 经52F04FD..52F053F保存resource+2B0。匹配PVF490700693明确“获得后的10天后删除”且值10；客户端3B0BB73读取实例绝对期限、3B0BB85减同步时钟，3B0BB97..3B0BBD5依次按3600秒/小时、24小时/天显示。新取得物品可将资源N天物化为取得时刻+N×86400的Core56绝对Unix秒，保存后以实例实际期限为准；源礼盒TTL不继承给所有奖励，各奖励独立读取期限。绝对与相对期限取较早值是本服规则。`package data include usable period`第三列经52F01CF存entry+8，再经35954B0原样进入UI行+28，目前未闭合为天数或创建档；不能把少数装扮条目的值3直接当3天。

依据为映像基址0x140000000、SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E` 的客户端原始字节及SHA256 `8D305CF207B2372A4E73FD308F3964ECCFCDCD65F7A2F097B22C42C70EF3A465` 的匹配PVF。普通自选发送RVA38B9AFD..38B9CDF、装扮属性尾38B912A..38B9415，ACK注册33CD863..33CD872→33C8060；38EFC00将第二U32写临时字段，与38EEBB5..38EEBFD读取Core6后的字段相同，再经38F4010/30DED39进入实例，特殊Core6投影沿[特殊资产](Modules/SpecialAssets.md)。新实例交易次数0的初始化链为3402299→398D70→398E05/09→52539D0，14对应3418432/39。REA/Ghidra因Node22.17低于工具要求及缺可用完整JDK21未完成，本轮复用同哈希结果并有界反汇编复核；原始函数、指令字节、工具版本与哈希保存在仓库外研究目录。静态分析、算术复核和合成TCP均不代表客户端UI验收，未观察行为保持NOT_OBSERVED。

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

普通装备协议使用[资产说明](Modules/Assets.md)中的已证实原生槽。NOTI13/14由配套启动器在34022A7/3418486读取完整119字节核心；普通穿戴通知14包含14个槽及FFFFFFFF清空行。Actor Mode1/3的33EDC30装备创建行是独立条件语法：[LocalEquipmentPackets](../Server/src/Serve100.Protocol/LocalEquipmentPackets.cs)逐字段构造记录向量、DWORD向量、索引列及有界晚段blob，空普通行56字节，非空行可变长度；禁止截取库存核心替代。源Serve100 fd59e68的NativeEquipmentSlots100/NativeEquipmentFields100核证原生槽和读取器；本仓库[EquipmentAssetsTests](../Server/tests/Serve100.Tests/EquipmentAssetsTests.cs)使用独立98字节条件向量和槽9借用摘要向量，属于合成协议验证，客户端UI为NOT_OBSERVED。原先混用宠物模板/serial的八字节Actor专尾已按匹配消费者更正为名称装饰模板/期限，详情见下段；宠物105和城镇宠物显示保持独立，装扮仍有socket/color条件块。完整Mode1/Mode3另包含slot26宠物创建行：PVF type26在放大字段后、记录向量前读取额外I32剩余秒数（033EDEBF），永久为-1，空条件行60字节；N13/14宠物核心0x16读取相同剩余秒数（038F3340），编号仍位于核心offset6/Actor行offset5。N14无法初始化空穿戴槽（034185BF），必须先由Actor创建。详见[特殊资产](Modules/SpecialAssets.md#宠物穿戴创建与刷新)。

N2 Mode0十四摘要行后，以及Mode1/3装备绑定后的专尾，均为`U32名称装饰模板 + U32绝对到期秒`。AF044映像RVA0374B1C0/0374B208读取Raw8，0374B2CC比较期限，0374B42D创建装备type30；038F0AA7写CreateData+88，与038EEE4E从Core56读取的期限同址。零模板清除slot30显示；不能发宠物serial，也不能将其塞入十四个普通摘要行。NameTag单品C64为0/FF/FF，ACK仍用普通category=-1。N13角色金库list2和账号金库list12头U16为实际容量；装扮list1头U16为extra，每档8、容量120+extra。购买/重连投影及迁移边界见[特殊资产](Modules/SpecialAssets.md#装扮栏扩容与名称装饰卡)和[商城](Modules/Commerce.md#角色金库商城扩容)。

## 普通物品使用20的拒绝回复

普通恢复药剂的实际消耗由下面的**44**协议处理。20保留既有protobuf拒绝合同，Parameter3/4未被推断为药剂槽位/模板。

C2S/Game/class1/opcode20使用U32小端长度加protobuf。当前只识别原生发送器按序写出的三个varint字段：2为物品栏类别（仅0普通栏），3、4保留为Parameter3/Parameter4，不据数值推断或执行使用效果；长度必须完整匹配，未知类别、字段、截断和UInt32溢出走协议错误并关闭连接，不向原生指针查询回显未经核对的类别。现场解码包体`06 00 00 00 10 00 18 01 20 00`此前因UnsupportedOpcode没有回复。

有效请求明确失败且不提交资产命令，S2C/class1/20为`00 00 00 04 00 00 00 08 00 10 00`：公共U8失败、U16错误0，再U32长度4、protobuf字段1=普通栏0、字段2=错误0。不能只发公共三字节失败前缀：专用消费者失败时也无条件读长度和protobuf，并按字段1取得库存对象，弹出一次pending use。重复请求每次回复失败，不扣物品或钱包。字段2=0进入无特殊消息的通用失败分支，未冒充成功或已实现药水效果。

依据为下节同SHA256、基址的匹配客户端原始字节：RVA03B2D870发送器、00152B80序列化字段2/3/4、03B2DAF3发送20、03B2DB02将9加入库存pending；分解入口03B2A605..03B2A71B检查pending并显示dstr1659“正在使用物品栏”。033CD036..033CD044注册ACK20到033C4310，033C43BC读取U32长度、033C43FA解析protobuf；001503C0将字段1/2写对象+20/+24，033C456F..033C457E失败仍按类别调用03B1F420，03B1F430..03B1F43D弹出pending。公共解析仍由03A41FD2/03A4201E消费失败前缀。原始字节、有界Capstone分析和dstr定向解码留仓库外；REA doctor因Node22.17不满足版本要求、缺完整JDK21失败，未取得新的Ghidra结果。自动TCP验证拒绝后继续393解封及26分解，不代表客户端UI已验收，UI为NOT_OBSERVED。

## 普通恢复药剂44

C2S/Game/class1/op44为完整15B：`slot U16 / list U8 / nativeReference U32 / template U32 / reserved U32`。普通药水仅接受list0、非零引用、正signed32模板及reserved0。nativeReference用于原生回调绑定，按不透明引用回显，不作为服务端UID或发放资格；来源身份由owner按实际槽、模板、实例及资源重新校验。未知库存类别或损坏结构走协议错误，不向原生库存指针查询回显危险类别。

成功ACK44为12B：`01 / slot U16 / list U8 / nativeReference U32 / template U32`。失败也是12B，但无slot：`00 / error U16(0) / list U8 / nativeReference U32 / template U32`，不能只发公共三字节。提交后先发成功回调，让客户端完成依赖旧来源的使用回调，再发完整普通NOTI13。立即重放发送失败尾与已提交背包，避免原生成功回调重复扣源或执行效果；规则见[药水](Modules/Potions.md)。

静态依据为SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址`0x140000000`的匹配研究映像。发送RVA03B34836..03B34935写44及上述15B；033CD1F5..033CD203将44注册至033CA7C0。成功消费者033CA7E3..033CA818读取slot/list/两个U32，033CAB43..033CAB98执行库存使用；失败033CABE3..033CAC22无条件读取list和两个U32。固定生命单位与既有Serve100 ItemUseService及CharacterService的hpTenths/mpTenths一致。该轮REA/Ghidra环境检查通过Node与引擎检查，但缺java.exe，未取得Ghidra反编译；使用同哈希原始PE字节的有界反汇编补证。原始字节和工具输出保存在仓库外，不宣称存在原服成功抓包或游戏内验收。

同一44入口也承载 `[etc] 0` 的固定、百分比及等级表直接经验道具，字节和完整失败尾不变。匹配原生kind为0B：资源052F2905→052F3D01，工厂039E8050默认构造03B038E0，资格03B0BE00，经03B34836..03B34935发送44。ACK033CAB43→03B38080对该kind仅释放pending并在03B387BF..03B3885F扣除旧来源，不执行本地加经验。因此服务端必须共同提交扣源与成长，再ACK44；城镇沿已提交Actor2 Mode0/Mode1、技能19、任务和库存投影，副本沿37等级/U64经验/SP/TP及库存13，避免战斗中重建actor。即时重放使用失败尾加已提交投影，不能再次触发原生扣源。本服包序依据消费者设计，未声称原服整链抓包；已证字节、三类公式与待验边界见[经验道具](Modules/ExperienceItems.md)。本轮复用上述同SHA256研究映像，REA6.5.0/Ghidra12.1.4成功分析了与原字节一致的定向合成切片，保留VA/RVA和缺失外部上下文说明；UI仍为NOT_OBSERVED。

## 装备打造80、430与272

[打造包体](../Server/src/Serve100.Protocol/LocalEquipmentCraftPackets.cs)使用匹配100客户端的解码应用层包体；字符串为U32字节长度+GBK，编码错误、NUL、超512字节和多余尾均拒绝。线上加密对齐不是应用字段，不能照参考服务端的分发视图补零。

| C2S Game/class1 | 完整字段 | 长度 |
| --- | --- | --- |
| 80 | method U8,list U8,slot U16,itemId U32,material I16,protection I16,name DSTR,npc I16,npcMaterial I16 | 20+nameBytes |
| 430 | list U8,slot U16,itemId U32,material I16,name DSTR,mode U8 | 14+nameBytes |
| 272 | sourceList U8,sourceSlot U16,targetList U8,targetSlot U16,selection I32 | 10 |

80本轮接method0标准强化、1标准增幅；430接普通mode0；升级券、保护券、NPC额外材料和高级模式须由自己的资格规则接入，不能只改method让其成功。272本轮接确定单颗宝珠，selection=-1/0；593原生13B是附魔师店铺的owner U16/recipe U32/count U8/equipmentList U8/equipmentSlot U16/cardList U8/cardSlot U16，不等于普通卡片直接使用，本轮不挂该店铺路由。

80成功ACK为`01,method U8,materialSlot I16,materialRemaining I32,protectionSlot I16,consumableKind U8,old U8,result U8,new U8,list U8,slot U16,extraSlot I16,[destroyRewards],npcMaterialSlot I16,npcMaterialRemaining I32,extra0 U8,extra1 U8`。固定27B；仅result3追加`count U8`及每条`slot I16,itemId U32,count I32`10B，因此损坏形式28+10×N。其他result没有这个count。未使用的extraSlot/npcMaterialSlot默认FFFF，末两字节保留0；不将未知字段命名成已证实业务。普通模式consumableKind0，未消费保护券时FFFF；余额取已提交的实际来源槽，不回显客户端自报数量。

430成功ACK共13B：`01,materialSlot I16,remaining I32,old U8,result U8,new U8,list U8,slot U16`，result0成功、1保留等级的概率失败。272成功ACK共4B：`01,targetList U8,targetSlot U16`。三条失败均使用公共`00,error U16`，没有成功尾。本服普通拒绝默认error19，详细原因写诊断；未逐项宣称原生提示文本匹配。80/430消费者读旧材料和旧目标，故先ACK；80随后只发已提交前后快照中变化的普通槽NOTI14及绝对金币，穿戴目标额外发该穿戴单槽14和Actor2，武器保留Mode0外观刷新。不得为80重发全量背包13或无关穿戴槽：原生03402231→03B24980→03B34E50会析构、清除并重建普通物品对象，使仍打开的强化窗口持有失效目标；同版实际反馈为下一次请求切到另一件装备。NOTI14普通清槽为119B行：slot U16@0、FFFFFFFF U32@2，其余零，消费者03418CE6..03418CF9只删除该槽。材料多栈耗尽逐槽清除，损坏返还复用原槽时发送该槽当前新行；即时重放复用同一快照差异，不再次扣费。430暂沿用原背包13、穿戴14和Actor2投影，未完成游戏内验证；272先绝对更新再ACK。

研究映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址0x140000000。请求发送RVA03B2F07D..03B2F1CE（80）、03B2AC12..03B2ACE2（430）、040924F6..0409256E（272）；80消费033C6B40，430静态注册0003248C/00032496到03955DB0并在03955E76..03955ED0读字段，272注册033CD6D6到033A79D0。核心读取038EEC0E和038EEC5A分别读取卡片14..17与升级数18，030DEE44..030DEE99及030DED49..030DED9E写入实例；参考服务端私有99B核心的13/17偏移不属于线上119核心。REA本次doctor仍缺java.exe，以上为匹配原字节的有界Capstone与参考托管IL交叉核对，原始材料不进入Git。独立向量和合成TCP不替代客户端操作验收；业务范围见[装备打造](Modules/Equipment.md#标准装备打造)。

## NPC装备修理23

Game/class1/C2S23是完整8字节：`list:U8, slot:U16, repairItemSource:U16, mode:U16, quick:U8`。第三字段是维修券／维修道具的库存槽，历史DTO和receipt保留属性名`Npc`以兼容旧JSON，不代表NPC身份。普通ItemShop菜单先清除道具上下文并发送FFFF；正值不能按NPC编号或截断后的NPC编号授权。普通NPC模式为mode0/quick0；list0为普通背包、list3为普通穿戴，list0/slotFFFF修理两者全部损坏装备。已观察穿戴单件`030C00FFFF000000`和背包单件`000B00FFFF000000`。FFFF仍须核对当前区域可见修理商人，或洞察当前正式救援现场，不能授权任意场景。7字节自动服务、正道具来源、非零mode/quick及特殊容器继续拒绝。

S2C/class1/23成功体为10字节：`flag1:U8, gold:U32, list:U8, slot:U16, parameter0:U16`。参数0令原生消费者将目标耐久恢复到资源上限；失败为`flag0:U8,error:U16`，本轮使用通用error0，保留具体内部原因。完整成功ACK之后发布普通背包13与穿戴14绝对快照；重复成功投影不叠加耐久或重复扣款。

匹配研究映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址0x140000000。原生菜单发送器RVA04AA37B5..04AA382E分别写opcode23与上述字段；全局0A08A40C由维修券039FFBA0／维修道具039FFC20写入03B20610查询所得库存槽，ItemShop菜单02FCF5E7／02FD2117清为FFFFFFFF，发送时截成U16 FFFF。033CD08F..033CD09D注册ACK23到033B7200，033B7252/033B725F/033B7268/033B7272读U32/U8/U16/U16，033B7296按slotFFFF分流全修，033B752E按list0/3分流单件。基础费用最终计算位于0532AE90..0532AF14，末尾常量为0.5、逐件使用单精度，不能替换成逐耐久进位。原字节、PE映射、Capstone结果与实际PVF保存在私有研究目录；没有新的Ghidra结果。费用和当前范围见[装备合同](Modules/Equipment.md#npc装备修理)，游戏内验收另行记录。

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

## 装扮属性自选礼盒160

匹配客户端及哈希同上，以下为RVA。发送038B912A..038B9415经04FB2AA0/U16、04FB26C0/U32和04FB2680/U8写入本页160自选形状：ID数量由PVF类别决定，属性行独立带M计数。本服通用parser按N/M及资源完整校验，九件套专门适配器[LocalAvatarBoxPackets](../Server/src/Serve100.Protocol/LocalAvatarBoxPackets.cs)仍仅接受N=M=9、每个属性ID与所选模板对应、extraCount0的91B向量。2026-10-15两次实际请求与该九件形状一致；泛化其它N/M的原生依据是变长发送循环，不能称所有资源均已实机触发。

class1/160回调033C8060的读取语法与普通/随机盒共用，不另造装扮ACK。九件实例结果仍为18+9×10=108B，装扮每项core6Equivalent1、usedTradeCount0，attach按各奖励PVF及已证实例状态发送，不再固定0。warning0、opaqueCount1、displayMode0是本服构包政策；属性、期限、socket/color由完整特殊NOTI13和detail保存/投影，ACK结果列表不负责发奖。033C8972失败只使用公共U16 error，本路径通用拒绝为`00 00 00`；没有原服成功ACK抓包。

M孔原生token0xD34在05324350跳表到05324910，再经05324917到05324B85返回FFEF；同进程只读符号表核对`[M socket]`到该token。05692700明确30B的五组(U16类型,I32徽章)布局；30B容量与库存suffix消费者沿用特殊资产协议依据。REA doctor因Node版本与JDK环境不足未取得新Ghidra结果，结论使用匹配映像原始字节、有界反汇编及有限只读运行时表，原始材料留仓库外。UI为NOT_OBSERVED。

### 礼盒装备升级字段依据

同哈希分析输入 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址0x140000000：PVF类别parser RVA `052EED50`读取booster equipment upgrade，`052EF1AE..052EF1CF`写奖励row+0x10；预览 `038B17A1..038B1803`把该字节写临时核心+8。完整核心读取 `038EEC02..038EEC09`将wire+0x0A送入 `038F5850`，后者以低五位写临时核心+8、右移5写另一字段。公共实例初始化 `030DED3F..030DED4D`经 `038F41A0`读临时核心+8到instance+0x5F8。上述链确认普通装备升级使用既有Raw119[10]低五位，本次不改160响应形状；结果等级由后续完整库存投影恢复。REA/Ghidra因既存Node/JDK环境缺口未运行；本次为匹配原始PE字节的有界Capstone分析，不宣称获得Ghidra结果或客户端UI通过。原始切片与地址映射保存在仓库外研究目录。


## 装扮染色490

匹配客户端EXE SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，ImageBase `0x140000000`。发送函数RVA`03883060`从来源染色剂与目标装扮实例取得各自容器索引，经`03883130/03883152/03883162`写C2S class1/op490，包体仅U16普通来源槽、U16装扮槽，共4B。来源槽的实际开放状态由Game冻结资产核对，协议层不把普通消耗品基础区间错误用作快捷栏限制。

`00031260`注册ACK490到`03880F80`。公共读取先给success U8，失败0没有额外错误码尾；成功读取U16装扮槽、U32长度、4B颜色RawBlock，共11B。`04FB40B0`校验并读取RawBlock，`03AE8440`完整写目标颜色并刷新；必须在替换装扮背包之前执行。独立向量：来源65/目标0请求`41000000`；颜色7成功`0100000400000007000000`；失败`00`。

成功后发送ACK490、N13普通背包、N13装扮背包。即时重放使用失败envelope及完整权威背包，不重复成功回调或业务消耗。所有body在首帧发送前构造，发送失败不回滚已提交事实。REA6.5.0/Ghidra12.1.4函数切片的伪代码已与同哈希原字节和完整调用方核对，切片是分析容器，不能代替客户端运行验收。颜色定义与业务范围见[特殊资产](Modules/SpecialAssets.md#装扮染色)。

## 宠物孵化102

AF044客户端base140000000，UI确认04AA3D70通过03A6EAD0和03B20AD0取得真实list/slot，04AA3E19调03B2B410；该入口跳保护包装，未宣称解出其完整代码。实测C102为`07 64 00`、`07 65 00`，解析为U8 list/U16 slot且必须正好3B。ACK消费者033AF680先无条件清list7 pending，成功仅U8=1，没有模板或数量尾；失败为公共U8=0/U16 error。当前拒绝用error0，04D6C980对其返回无额外对话框；详细原因写业务日志，不冒充某个已确认错误提示码。

孵化成功提交后发送ACK102、N13/list7完整核心、N105完整宠物详情；重复请求发失败ACK并恢复同一权威快照，不重放成功UI回调。N13使用原槽和serial更新资源模板，完整事务与资源条件见[特殊资产](Modules/SpecialAssets.md#宠物蛋孵化102)。UI效果为NOT_OBSERVED。

## 探险记商城已购状态

探险记商城已购状态由独立N68恢复，不把PVF `[buy restrict code]` 当N851限购组。AF044注册0343636C～0343637D绑定034245B0：包体`reset U8,count U16LE,buyCode U32LE×count`，无尾。mode0追加代码并经02BF9FC0刷新商城；02BF8B40读取同一列表，商品row+10匹配后按原生规则隐藏或标已购。购买即时路径02BDD4F9也调用02BDE410写相同列表。服务端首次owner/epoch投影从已保存本赛季资格恢复豪华BuyCode及高级资格BuyCode+1；资格变化只追加新增代码，普通进度刷新不重复追加。mode0保留其他商品状态，不以mode1清空全表；N851保持原完整额度快照。代码来自PVF，购买资格仍由原账号事务校验，不另建购买计数。

### 空宠物胶囊购买历史 N68

SKU102237/来源2683241的PVF末列代码70052复用上述原生N68消费者034245B0、成员检查02BF8B40及购买即时追加02BDE410。追加包体为`00 0100 A4110100`（7字节）。该商品原生UI明示每账号一次，服务端仅对已核实族建立账号永久记录；N68不带周期/数量，代码不写入N851。`LocalCommerceModule.WithCatalog`仅在当前owner、epoch和已选角色资产吻合且进入城镇加载/就绪后投影，发送完成后记住本连接已发代码；发送失败不推进投影、重连重新读取持久记录，追加不清空探险记等其他购买状态。购买、原子回滚、跨角色和冷重连由`CashPetCapsulePurchaseTests`验证，用户于2026-10-19确认本项实测通过。

### 古代遗物解封 C1122 与活动2554

PVF的490708133使用条件要求活动2554。N108在原有4171、2520之后增加2554，仍仅在全部活动记录之后写一次extras尾；2554不附带探险记期限。匹配客户端038428A0读取usable event并经037B8E50查询同一活动表。

C1122 mode0包体15字节：mode U8、来源槽U16、来源ID U32、咒书槽U16、咒书ID U32、次数U16（1～100）。成功ACK包含成功/零模式标志、次数、两个来源槽及奖励列表；每项为完整119字节物品核心加34字节零尾，最后两个U16为零。03390F00先消费来源再显示奖励，因此成功ACK先于权威N13；结果数量为本次增加量，不能将合并后的整堆数量当作本次所得。失败为00与error U16。业务事务见商城模块。

### 圣者遗物箱 C1829 / C1830 / N1987

同版AF044研究映像、image base 0x140000000：C1829发送RVA00652CBD/00654DA5，包体24字节。前13字节为原生栈结构的不透明前缀，实抓含非零值，不作身份或零填充验证；随后mode U8（0单开、1十连）、来源槽U16、来源ID U32、双倍格I32（十连0～9，单开0）。保留精确长度及合法来源/选择检查。

ACK1829消费者RVA00659430：成功标志U8后固定193字节，依次mode U8、error I32、selected I32、gauge I32，随后固定10行，每行type U8、grade U8、普通ID U32、普通数量U32、限定ID U32、限定数量U32。type和grade均1～4；单开九个未用行全零，总体194字节。00658F33/00659077直接使用服务器数量，不再由客户端翻倍。00658D1E会查询背包剩余来源数量，因此先N13权威库存，后ACK。

C1830发送RVA00652ED0/00655655，只含13字节不透明前缀；ACK消费者006593C0成功只读通用成功标志，不承载第二轮发奖。N1987消费者00659780读取I32后查UI2066，存在才更新0064FD10，没有全局缓存。现复用已验证C1715心跳后投影N1987；未建窗时丢弃为原生行为，不添加登录时钟包或客户端补丁。

ACK失败为00+error U16。210在本版是安全模式提示，禁止当背包不足使用。当前真实失败0另附已接入N488公告；局部消费者未见失败0停止动画分支，是否由外围分发解除等待须游戏内验收。原字节、REA/Ghidra切片与实抓帧保存在本机圣者遗物箱证据目录，不纳入Git。业务与本地明确规则见[商城](Modules/Commerce.md)。

### 账号金库开通305与资源扩容306

AF044映像、ImageBase0x140000000：C305发送04C70EC5..04C70EDA、C306发送04C710DD..04C710F2仅写opcode并flush，包体为空。命令注册033CDC4F/033CDC66分别绑定033A4260/033C5B20，消费者只使用共享U8成功标记及失败U16错误，不读取业务payload；成功ACK为01。305成功从05B13FA0取得PVF第一档并调用04C768C0设置容量；306成功从当前容量调用05B14010选择下一档，再设置容量。因此ACK先于N13/list12，后者U16为已保存绝对格数。未实现的存取金币或其他仓库命令不得套用该ACK。

原始字节映射及局部REA/Ghidra结果保存在仓库外研究目录。局部合成PE缺少外部callee和全局上下文，消费者结论同时与原始汇编、现有PVF表解析及实际C305空请求日志交叉核对。自动测试不替代用户客户端验收。

## 变身书44、形态211与取消212

490708126沿既有C44的15B请求/12B成功或失败尾。原生工厂039E7C10在039E7DA7匹配kind31，039E7E9A构造04091060，虚表0802EDC8的+310为040918C0。其成功使用回调先调用0408F640，再按int数组长度除2抽取索引；模板/秒数为同一二元组，字符串`npc`映射类别1、`monster`映射类别2、`creature`映射类别3；对应加密字符串RVA 07E56B18 / 073F8588 / 0772D4E0，经原始字符串解码与04091AAA / 04091AE7 / 04091B23赋值交叉核对。实际C211 `02020000009E9C3F1D`等五次请求也确认怪物类别为2，服务端白名单按2建立。04091B2B..04091B94发送C211：`kind U8 / formTemplate U32 / sourceTemplate U32`，恰9B。取消发送器02422080在02422115先清本地形态，0242211F..34发送空C212；本服不发送未经证实的211/212成功ACK。

N2 Mode0解析0374B690的栈中临时profile起点为rsp+70；rbp与它相差90。0374BD8E/98分别读取U8/U32，0374BDA2/AC写临时profile+4A8/+4AC。03F895F0将目的container偏移50后调用00AC03A0，03F83DB0返回同一profile；03C36360/03C37B30读取profile+4A8/+4AC更新形态。对空宠物、14空装备摘要、名称Actor的独立合成71B profile向量，现有兼容入口的形态类别位于body417，模板位于418..421。0374AA1E在配套SceneCompatSites中使用Absent16，不消费U16；形态后0374BDC9/BDE3/BDF9/BE08仍依次消费U32/U16/U32/8B，不能把该U16移到形态之前。原版未补丁读取顺序不能直接当作当前兼容入口的包体布局。默认零形态投影逐字节保持既有包体。

本服选择复用该已证N2 profile消费者同步外观，未声称这是原服C211回复抓包或原服包序。原生抽取、effect63城镇移速附加及本地到期计时保留在客户端；服务端只提交扣源、校验后续目标和投影。普通城镇资格沿现有scene8排除，未授权形态和跨owner凭据不会生成成功投影。

证据绑定AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E、ImageBase140000000及匹配PVF6D3791116A6242C4BDDB39726650BE77AC95EE19EA7679FE7FBE28B1240CC60F。REA6.5.0/Ghidra12.1.4已成功分析040918C0原字节合成切片，关键分派及发送/读取再核汇编。052DCA20整段解析尝试超出分析预算后已结束其所属工具进程，未获得该大函数伪代码；不能以它代替实际成功的窄函数分析。原字节、地址映射和工具输出保存在仓库外；本次提交保留已验收的Legacy71入口；用户于2026-10-20实测确认变身成功。Profile140兼容框架不属于本次提交。
