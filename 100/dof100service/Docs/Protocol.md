# 协议与证据

[冒险团、佣兵和攻坚队准备区](Protocols/AdventureRaid.md)记录资料、招募、兑换、建团和离队的请求及回包顺序。

## 每日签到·再次相逢2586

C2S/Game/class1/opcode1877 的已证第一天领取为恰 24B：前 8B 与尾 12B 均为 0，偏移 8 的 U32LE 为 13，即 `00000000000000000D000000000000000000000000000000`。Protocol 严格拒绝其他长度或字段，不将未知动作当成功。确定提交后先发 S1/1877 8B `0100000000000000`，再发 S0/2047 48B；重复合法领取只回 ACK 与当前状态，不再提交事务。

S0/2047 以抓包初始状态 `605B246B00000000`＋40B 零为基线；第一天已领时偏移 8..11、12..15 两个 U32LE 状态字为 1，其余保持抓包字节。前缀和两个状态字的未证语义不展开，不做时钟改写，也不扩展成 28 天位图。登录/重登 bootstrap 在 S0/36 前推送该状态；没有资产快照时先经同一 GameSession 读取已提交角色资产。收据、持久化范围与重登规则见[每日签到·再次相逢](Modules/DailyAttendance.md)。

抓包领取后的 S0/99 `0100000000000000` 对应本服邮箱 U16 未读计数 1，归邮箱状态/通知 owner；成功链没有物品或钱包通知，未取得奖励/邮件附件证据。本实现不发送 S0/99，不凭空发奖或造邮件，也不假定未抓到的失败或重放回包格式。客户端 UI 为 `NOT_OBSERVED`。

## 徽章合成256

C2S class1/op256包体为U8材料数（2～5），随后逐项U32模板、U16普通徽章背包槽（289～360），完整长度为1+6×材料数，不接受尾部。重复槽表示从同一叠中各取一个，服务端按槽聚合核对数量及完整实例。ACK256成功为`01/U8结果种类数/(U32模板,U32数量)*`，失败为`00/U16错误`，本服使用中性0，不伪造尚未核实的业务错误号。

确定提交后先ACK256，再发普通背包权威N13。原生成功处理会逐个扣除界面所选材料，因此不能先N13再触发成功回调。奖励取冻结抽取结果，不能用库存净增加量代替：产物与材料同编号时库存可能净减少，仍须显示真实奖励。立即同序号、同顺序材料及同角色/账号revision重放拒绝成功回调并同步库存；帧序号不提供跨连接永久幂等。

依据绑定DNF.exe磁盘SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`、ImageBase `0x140000000`及已核对路径/创建时刻的运行进程。以下均为RVA：发送03FECA50在03FECA72选op256，03FECA84..03FECB13写数量及五个可选槽的模板/索引；033CD7B0..033CD7BF注册ACK256消费者033A1F20；033A1FB8读U8数量，033A1FD8/033A1FE1读两个U32并构造模板→数量映射。成功管理器03FED650在03FED700..03FED750逐个扣源，03FED993..03FED9C7以映射的模板及数量创建结果窗口对象。原始字节、代码区摘要和Capstone5.0.7有界汇编保留于仓库外研究材料。配置的REA工具不可用，本轮没有新REA/Ghidra结果；客户端UI为NOT_OBSERVED。

## 升级券410

普通`[level up ticket]`确认使用为class1/C2S410，正文`slot U16 / list U8`共3B；成功回复12B为`01 / slot U16 / list U8 / EXP增量U32 / SP增量U16 / TP增量U16`，失败仅`00 / error U16`。原生成功回调消费旧来源并增加经验/技能点，必须先于完整角色及库存替换；不能改用507或通用单字节成功。来源、失败/重放、事务、原始消费者地址及本服投影顺序见[升级券](Modules/LevelTickets.md)。

## 技能类型切换260与角色资格投影

本节依据AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E客户端，ImageBase `0x140000000`，以下均RVA。C2S/Game/class1/opcode260正文为当前页U8（0/1）及公共校验尾U32，共5B；不是目标页。发送入口 `03D93A40`，写当前页在 `03D93B35..03D93B3C`。S2C同class/opcode成功 `01 + 目标页U8`，失败 `00 + error U16LE`；`0339FB60` 消费者中1表示需要购买扩展，19表示地区不允许，235为无双决斗场限制，不能把235用于所有场景。成功仅在持久提交后发送，之前N19分别投影两个技能树及各自SP/TP。

N2模式0在 `03747FD2 -> 0374F240 -> 03750B55 -> 0374AC00` 读取技能类型。`0374AC26 -> 05078B10` 恰读1B；`0374ADA2`符号扩展、`0374ADA7`比较AL与FF。非FF调用 `03D9D050(1)` 设置actor+8DEC，并可在 `03D9D072`显示B418“可以使用技能类型2”。FF仅选页0，不清解锁位。当前无额外条件尾的单人物编码中，该字节位于正文长度减6处，前为U16、后为U8和U32。

真正模式1/3实体读取分别为 `0374DA70` / `03752010`，不是上述 `0374AC00` 的调用者；模式1在 `0374DE4E`内联读取，模式3在 `037524A4 -> 0374D6E0`读取。三种模式均从同一存档投影0/1/FF；未开通为FF。现场模式0曾发00、后续1/3发FF，足以产生误开通提示。保留包长、其余字段、现有启动器适配及PVF。该证据不定义首次购买第二页的内容。

821的购买复用C64及既有购买应答，不生成普通物品实例。提交完成后沿购物车回复ACK64、钱包及背包投影，再发N2模式1及模式0、N19提供两套完整技能与SP/TP；此通知组合依据各客户端消费者接入，尚无原服完整购买包序样本，用户已于2026-10-21确认购买及切换通过。首次额度依据用户明确的两套总预算1:1行为，业务规则见[技能模块](Modules/Skills.md)。模式1在0374DF8C/0374DF8F检测本地角色并跳过style应用，不能单独完成本地开通；模式0在0374ADDE/0374ADE0调用03D9D050，后者03D9D059写actor+8DEC。重复购买等技能业务拒绝在C64域映射已有商城错误20，不把C260错误19交给商城回复编码器。

N19不能通过空第二页请求客户端自动生成点数：tree默认构造`001556A0/00155715`把SP/TP清零，解析器`0015A990`将field1/2写入相应标量，消费者`03416503..03416511`无条件调用`03F7A780/03F7A3A0`写入。省略整个第二页会跳过它的setter，也不构成初始化。服务端须提供两套实际保存的点数和技能行。


## 角色栏容量

AF044客户端（SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，ImageBase `0x140000000`）N66消费者RVA033F33C0读取U16 subtype；跳表033F3B38第8项指向033F391F，该分支读取U8总容量并调用00AEDD00。购买成功沿现有ACK64、钱包和背包投影后追加N66：`08 00 / total U8`，total=32+已购新增数，范围32..100；没有新增客户端字段或opcode。

N2 Mode2角色列表头的两个U16由0374811D/03748127读取，0374813F调用00AEDF00(first,first-second)。第一个是总容量，差值存入A1E7C98，仅被00AC84C0一次性提示后清零。这里保持既有无额外变化提示的差值0，两个字段均填已保存总容量；不把第二字段解释为角色数。实际角色行数仍在各自原字段中发送，基础容量未购买时仍为32。原始字节、跳表及相关调用者已交叉核对，REA6.5.0/Ghidra12.1.4切片缺完整外部上下文，不能视作客户端UI验收。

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

## 攻击类型转换恢复

C439／N376仍为U32长度512及原样512B配置，不增加协议字段或ACK。配置偏移0、2各一个I16为两个显示style的攻击类型，0普通、1物理、2魔法，FF FF表示原生未指定。实际切换抓包分别出现`00020000 / 01000000 ...`、`00020000 / 02000000 ...`、`00020000 / 00000000 ...`；重选前保存1且初始N376回发1，随后N2模式3覆盖为0。

本次复用匹配当前DNF.exe SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B` 的2026-10-24只读text快照，ImageBase 0x140000000，以下均RVA。036C674E..036C6770写两个配置word，036C8672..036C86CA读取并仅应用0／1／2；036C8750识别技能197，经036C878A→03F6EEE0写skill+13A4。N376的036CAEE0先读完整配置并在036CAF35应用。模式3在0375207C..0375209B先清13B临时头，配套兼容stub只读取8B，原生037527C5／037527D1却从头偏移11／12读取两个攻击类型，037527DD再次写技能197。因此不能将已缩短的头直接加长，也不能只在N19前恢复设置。

最终TownReady／DuelReady／OculusReady的角色同步后，存在明确物理／魔法word时追加同一已提交配置N376；0或未知／FF不制造额外偏好。当前主线的ready同步使用完整Mode1，保留该行为，不为恢复攻击类型重新发送会打开个人信息面板的Mode3。上面的Mode3覆盖现象属于原问题的复现依据。现有N19前的恢复及所有包长不变，无新成功应答。REA入口所在E盘不可用，采用已有快照与Capstone5.0.7有界汇编、兼容stub源码及实际帧交叉核对，未取得新的Ghidra结果；原始切片存于仓库外研究目录。Sent不表示客户端验收。

## 技能操作指令331

C2S/Game/class1/opcode331保存自定义操作指令的**完整列表**：`U8条目数 + 每条 U16技能ID/U8键数/键码`，最多64条、每键最多8字节，尾字节与条目数严格一致。

- 空列表（U8=0）表示**清空全部**自定义指令；有键序列的行表示设置该技能，键数0的行在规范化时被删除。
- 同一请求内重复技能ID是业务拒绝：服务端不落库，以单字节`0x00`应答，客户端可修正后重试（不断线、不改存档revision）。
- 成功应答为S2C/Game/class1/opcode331 `0x01 + 规范化后的已提交完整列表`（按技能ID排序；无自定义指令时为`0x01 0x00`）。ACK、角色JSON存档与登录N19投影三者使用同一份规范化列表。

已提交列表在城镇/大厅同步（class0/opcode120或143）N19技能投影时作为技能行附加int列表（field4）下发到两个技能页，重登不再回退默认指令；没有自定义指令的角色保持三字段原布局。依据2026-10-25/26实测与用户游戏内验收（I-0043）；客户端UI生效状态NOT_OBSERVED。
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

C22出售请求的list0除原有3～344槽外，还允许主容器的晶块／灵魂仓库固定363～374槽；345～362的空隙、375以上及其他list仍拒绝。2026-10-25实际20字节正文`020000000F000000010070010A000000F5020000`为NPC2、shop15、单行list0/slot368/count10/checksum757；校验值为`2×(list+slot+count)`或该值加1，按既有U32环绕规则核对。旧解析器的344上界在业务层之前误拒绝该合法请求。长度、非零数量、重复端点与校验码检查不变；成功仍回原C22格式再N13绝对背包，来源、售价及共同事务见商店合同。

商城整单64的已接入类型、装扮属性Core11、完整外箱期限Core56、宠物栏13/详情105与账号限购851统一见[商城购买合同](Modules/Commerce.md)。851为完整替换快照，不可把单条增量伪装为全表；购买与开箱是独立事务；固定金秋佳期礼盒510开箱见同一合同，其他礼包使用或宠物孵化不由购买成功推导。

C64券购买仍为`payment U8 / gift U8 / count U8 / hasCoupon U8`后接每行15B：`avatar U8 / ability U8 / model U8 / commodity U32 / detailCount0 U8 / detailCount1 U8 / couponTemplate U32 / couponSlot U16`。当前payment/gift及两组detailCount均0，hasCoupon必须等于全单是否存在用券行；券槽只接受实际普通消耗栏槽位，FFFF不能作为来源。AF044映像RVA04CFB9D2→02BD0750→02BD0950生成hasCoupon，02BD0510替换目的SKU，04CFBBB5→03B20610查真实来源槽；035210B0按库存数量和可用购物行生成逐单位选券项。ACK64/0339BFC0不承担扣券，提交后沿已有ACK、钱包53及完整库存13投影。kind45券来源经039E8050进入03B038E0普通构造，无新增detail。完整REA切片、原字节和合成19B向量保存在外部研究目录；未观察原服成功抓包及本机客户端UI。

C64首字节0同时适用于普通CERA及普通金币报价；1由商城`mileage`页4生成，不是金币枚举。RVA02BF4F30→02BDF5CB→04CFB8C9确认页模式，04CED39C与03A6E390读取row+34金币费用；每行费用从已冻结服务端报价取得，不信任客户端另报金额。金币购买仍使用普通24B ACK64，随后钱包53和完整背包13，实际金币由背包头投影；这是本服已验证包序，非原服抓包声明。

851也包括账号月period102及角色永久period0：月截止取北京时间下月1日06:00；永久行使用客户端识别的0x7FFF53F0无重置标记，已购剩余0。账号周period101为周一06:00；旧周四桶的有限兼容与角色永久拥有检查见商城合同。日/周/月/永久均按同一次权威快照完整输出，不能把永久额度计算成次日恢复。

851沿用`count U32 / (restriction U32, nextReset U32, remaining U32) × count`，现在同时合并已批准的账号周限制及当前角色日限制141/142/226。原生02BED22C识别period1，02BED23B按scope选同版dstr986A（当前角色今天）/9868（每个帐号今天）；scope0必须取当前角色保存计数，不读账号周表。首次入城即使该角色无购买记录也发送完整额度，避免沿用上一角色的零额度；购买、恢复及完整资产刷新都使用同一合并投影。普通C64请求与成功/失败回执格式不变，flag1=1只绘制`cs_eventtag_cn.img`，不添加请求字段。

每个协议用例记录transport、方向、class/opcode、字段偏移/宽度、长度和条件尾、回复及通知顺序，并链接实际Protocol实现。

## 礼盒使用160与510

[LocalCommercePackets](../Server/src/Serve100.Protocol/LocalCommercePackets.cs) 的 `ReadGiftBoxUse` 接入C2S/Game/class1/opcode160的两个原生形状。普通 `[booster]`0/1与`[booster random]`0请求恰为 `slot U16 / openCount U32(1)`，共6B；原生40954E0在4095503创建160，4095513写U16槽，4095525写U32常数1，409552A立即发送，没有类别或选择尾。2026-12-15 clean-07 真实 37.9.13 客户端实测普通礼盒请求为 8B（`slot U16 + openCount U32(1) + 2 字节零尾`，如 `4200010000000000`，slot=66），服务端解析同时接受 6B 与 8B（末两字节为0）两种形状。随后 relay 样本：DPL礼盒 490016727 位于普通消耗品槽64可开启（请求 `4000010000000000`，响应88B含7个券，slot 64 原先被拒，已放宽槽校验到 64..120）；`[usable cera package]` 490709585 位于槽67，op510 请求 `430000`（3B应用体，线上补零）后生产服回的是 op160 120B 成功并带奖励，而不是文档中的 3B ACK510，需按生产样本再核对本服 ACK510 兼容性。资源kind分别为10hex/11hex，共用4093680派生工厂和40940C0使用路径；不能因名称random另造opcode，也不能将任意批量openCount当作已证请求。

自选形状为 `slot U16 / openCount U32(1) / category U8 / subcategory U8 / selectedId U32 × N / attributeRowCount U8(M) / (template U32, ability U8) × M / extraCount U8(0)`，解码体长10+4×N+5×M，N=1..255、M=0..N。ID向量前没有数量字段，N由资源类别及完整尾共同确定。Protocol保留结构合法的候选解码，Game以当前来源资源确定唯一有效选择；类别坐标、不同ID、属性行身份、能力资格和完整尾均需匹配，不能截断属性行按普通请求执行。`[booster selection]`0/6同kind27hex进入选择窗口；尾值6本身不改变网络形状。带额外非零选择尾的其他变体仍不由本合同开放。

成功ACK160（S2C/Game/class1）为 `01 / hint U8(0) / boxId U32 / sourceSlot U16 / opaqueCount U32(1) / displayMode U32(0) / rewardCount U16 / rewards`，固定头18B，每奖励10B：`itemId U32 / core6Equivalent U32 / usedTradeCount U8(0) / attachType U8`。第二U32沿完整核心Core6的同一字段：普通堆叠取本次已提交增量，装备与宠物装备取已提交QualitySeed，宠物取事务物化后的非零NativeSerial；装扮沿专门合同取1。金币ID0、复活币ID1为钱包授予数量，ID2是胜利的证明而非CERA。不能用后续库存刷新掩盖错误的quality/serial。两个末字节不是稀有度。opaqueCount/displayMode保留未知命名，1/0是本服单次开盒及普通结果窗口政策，不宣称来自官方成功抓包。失败为 `00 / error U16`，3B，无成功尾。提交后先ACK160，再完整普通/对应特殊NOTI13及需要的宠物105；消费者仍需读取旧来源槽，这一通知顺序是匹配消费者的本服方案。

attach已证原生枚举为：0=默认/`[free]`，1=`[trade]`，2=`[trade delete]`，3=`[sealing]`，4=`[sealing trade]`，5=`[account]`，stackable另有7=`[trade limit]`、8=`[trade limit account]`。按资源及实例状态保留，不能把英文trade直接等同自由交易，也不能把所有装扮结果写0。装备tag到4由52CEB74的独立attach解析证实：字符串8809340、tokenED9，经52CEDFD到52CEF26写resource+C=4；stackable分派52F458F不能代替装备分派。`[avatar trade]`经52CEECE/tokenEF3到52CEF07设置模板+6C8=1，再由52CEF10写attach1，不能将这个模板资格flag伪装成自由交易或实例绑定。stackable的7/8分别由52F490B/52F4900写入。`[trade limit max]`独立保存到resource+13E0（52E9529），max0是原生合法的不可交易配置；不能与独立交易条款+638或Core120已交易次数混同。Core13是attach3/4使用的封装状态flag，不是账号绑定枚举；40A32FC/40A3326按attach选择是否采用该flag，30DD602/30DD60B区分attach3的非零/零状态。ACK160预览强制flag1并不能单独证明原服所有新奖励的默认实例值；本服具体新建策略与交易限制仍由[资产](Modules/Assets.md)维护。Core89的特殊attach改写与魔法封印词条独立，不因attach3就生成魔封详情。

510请求原生为 `slot U16 / selectionCount U8 / (itemId U32 / option U8) × selectionCount`；当前 `[usable cera package]`0固定包只允许selectionCount=0，共3B，自选资源不接受510替代。常规成功ACK510为 `01 / sourceSlot U16`，失败为`00 / error U16`，均3B。35914B5/35914D7会在成功回调删除旧箱或扣1，该分支先ACK510再完整NOTI13，避免先刷新时误扣复用原槽的新奖励。`[cera package]`0与`[cera booster]`0/1不是usable包别名；尚未闭合其统一普通库存开启入口，不能根据资源语法直接套160/510。开盒的资产原子性与实际支持范围见 [Commerce](Modules/Commerce.md#pvf-固定礼盒与普通自选礼盒)。

仅 490709585 成功开启已确认跨号应答。20261217-145343 第1392～1396行及 prod-session-openboxes 第167～171行的顺序均为 C510、S1/160、N14 普通栏、N13 共享栏45、N13 收藏栏44。S1/160 按礼盒资源顺序列本次获得数，逐项两字节标志为零。N14 仅发送实际变更槽的结算后数量。材料奖励为5，已持有5时槽数量为10。未取得此模板的失败样本，沿用 ACK510 失败处理。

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

## 原生请求体补齐与解析探针

原生客户端（`Server:NativeGameCodec=true`）的 C2S body 按 opcode 对应加密槽的分组长度补齐，帧头长度是补齐后的线上长度，应用层解析器仍只接受真实业务长度。`TcpServer.DispatchAsync` 在 native codec 就绪后对每个入站帧按 `NativeGameCodec.LengthCandidates` 从短到长尝试候选，用 `BodyProbes.For(opcode)`（或路由上的 `IBodyProbe`）做无副作用的解析试探，取第一个解析通过的候选；未注册探针时直接采用第一个候选，全部候选失败时保留原始补齐帧交给处理器。探针只参与长度选择，不改变业务校验或响应格式。

探针在路由枚举时按模块注册：`LocalEntryModule`、`LocalQuestsModule`、`LocalSkillsModule`、`LocalAssetsModule`、`LocalCommerceModule` 继续覆盖入口、任务、技能、背包与商店；`NativeFinishedModule` 在 native codec 下注册 19/44/117；`LocalQuestTicketModule` 注册 507，按统一 19B 的 `LocalQuestTicketPackets.Read` 服务所有 507 包装模块；`LocalFateExchangeModule` 注册 707，按 `ReadCounts707` 同时接受原生 4B 与参考 8B 零尾两种形状；`LocalBattlePassModule` 注册 1767/1768/1772；`LocalEquipmentCraftModule` 注册 80/430/272/205/1734，分别使用各应用层解析器。

2026-12-15 真实客户端（37.9.13）抓包中，`1/507` 线上 32B（应用体 19B，如 action58 应用体 `420000000000003A0000000000000000000000`）、`1/707` 线上 8B `0200000000000000`（应用体 4B `02000000`）、`1/1767` 线上 32B（应用体 29B，`0000000000000000210000000000020001000000000000000000000000`）、`1/80` 线上 28B `000310006C59D9176F01FFFF08000000DDAAD1BFB0F3CDC8FFFFFFFF`。这些请求的尾部字段或补齐字节全为零，没有探针时首个候选会短于应用体，导致解析失败或断线。1768 的 19B 应用体同样位于 32B 线上体中；1772 的原生 16B 体由 `ReadSocial` 接受 14..16B，模式仍位于偏移 13。已有 19（32→28）、23（16→8）、160（8→6 或 8 零尾）探针保持不变；候选由短到长尝试，故 707 的 8B 线体取原生 4B，160 的 8B 零尾线体取 6B（`ReadGiftBoxUse` 两种长度解析出的 DTO 相同）。回归覆盖见 [NativePaddedRequestTests](../Server/tests/Serve100.Tests/NativePaddedRequestTests.cs)。

### 登录/进城 0/36 疲劳动态投影

抓包模板中的 0/36 固定为 `00009C00000000000000`（used=0/limit=156，来自抓包角色的疲劳），由 `AfterBootstrap`（首个 1/143 之前推送）与 `AfterTownLoading`（1/120 之后推送）发出。原生客户端直接应用该推送值覆盖本地疲劳条；若始终发静态满值，角色真实疲劳106时客户端仍认为剩余156，使用疲劳道具会被本地条件（提示“当角色疲劳值在126点及以下才能使用”）拒绝，根本不会发送 1/507。

`NativeFinishedModule.PushBody(push, account)` 在 `push.Opcode==36` 且当前账号已选角时改为按实时角色投影：`LocalEntryPackets.Fatigue(LocalEntryModule.View(selected))`；登录与进城两处推送循环都走该入口。用法为 `used = FatigueLimit - Fatigue`：char2 的 Fatigue=106/FatigueLimit=156 时登录 0/36 为 `32009C00000000000000`（used=50/limit=156），使用疲劳道具成功恢复后 106→136 再推 used=20；Fatigue=156 时仍为 `00009C00000000000000`，无账号/无选角时保留原模板字节。真实客户端冒烟中该修正后客户端发出 1/507 并收到 ACK507 与 0/36 更新。回归见 [NativePaddedRequestTests](../Server/tests/Serve100.Tests/NativePaddedRequestTests.cs) 的 `FatigueProjection036`。

### 活动115 燃烧疲劳 C1/554 与 S0/476

成品服批次 `20261219-035038_成品服_活动补抓_115燃烧疲劳_勾选开启_待确认` 主连接 `conn6` 的 0 基帧：`C1/554@164` 8B `0100000000000000` → `S1/554@165` 8B `0100000000000000` → `S0/476@166` 16B `00000100000000000000000000000000`；开启前 `S0/476@123` 全 0。476 仅 byte2 由 `00` 变 `01`，不解释其余字段。

原生 codec 下 `NativeFinishedModule.Routes` 注册 `C1/554`，只接受满足长度与取值的开启请求；成功 ACK 回显 8 字节后跟 16 字节状态。AfterBootstrap 在既有 `N1863` 之后追加 `S0/476`（批次 `20261219-033410…` 重登时的 `@167` 也紧随 `@166`；但该次未开启，不能证明重登保持）。开启状态来自角色 `LocalAssetsSnapshot.Receipts` 的 `burning-fatigue:enabled`，由 prepared 事务持久化；重复请求幂等返回 ACK 与当前状态，不支持/非法 body 不改状态也不回成功包。未实现关闭、副本消耗或双倍效果；实现与边界见 [燃烧疲劳](Modules/BurningFatigue.md)。

## 原生请求体补齐与解析探针

原生客户端（`Server:NativeGameCodec=true`）的 C2S body 按 opcode 对应加密槽的分组长度补齐，帧头长度是补齐后的线上长度，应用层解析器仍只接受真实业务长度。`TcpServer.DispatchAsync` 在 native codec 就绪后对每个入站帧按 `NativeGameCodec.LengthCandidates` 从短到长尝试候选，用 `BodyProbes.For(opcode)`（或路由上的 `IBodyProbe`）做无副作用的解析试探，取第一个解析通过的候选；未注册探针时直接采用第一个候选，全部候选失败时保留原始补齐帧交给处理器。探针只参与长度选择，不改变业务校验或响应格式。

探针在路由枚举时按模块注册：`LocalEntryModule`、`LocalQuestsModule`、`LocalSkillsModule`、`LocalAssetsModule`、`LocalCommerceModule` 继续覆盖入口、任务、技能、背包与商店；`NativeFinishedModule` 在 native codec 下注册 19/44/117；`LocalQuestTicketModule` 注册 507，按统一 19B 的 `LocalQuestTicketPackets.Read` 服务所有 507 包装模块；`LocalFateExchangeModule` 注册 707，按 `ReadCounts707` 同时接受原生 4B 与参考 8B 零尾两种形状；`LocalBattlePassModule` 注册 1767/1768/1772；`LocalEquipmentCraftModule` 注册 80/430/272/205/1734，分别使用各应用层解析器。

2026-12-15 真实客户端（37.9.13）抓包中，`1/507` 线上 32B（应用体 19B，如 action58 应用体 `420000000000003A0000000000000000000000`）、`1/707` 线上 8B `0200000000000000`（应用体 4B `02000000`）、`1/1767` 线上 32B（应用体 29B，`0000000000000000210000000000020001000000000000000000000000`）、`1/80` 线上 28B `000310006C59D9176F01FFFF08000000DDAAD1BFB0F3CDC8FFFFFFFF`。这些请求的尾部字段或补齐字节全为零，没有探针时首个候选会短于应用体，导致解析失败或断线。1768 的 19B 应用体同样位于 32B 线上体中；1772 的原生 16B 体由 `ReadSocial` 接受 14..16B，模式仍位于偏移 13。已有 19（32→28）、23（16→8）、160（8→6 或 8 零尾）探针保持不变；候选由短到长尝试，故 707 的 8B 线体取原生 4B，160 的 8B 零尾线体取 6B（`ReadGiftBoxUse` 两种长度解析出的 DTO 相同）。回归覆盖见 [NativePaddedRequestTests](../Server/tests/Serve100.Tests/NativePaddedRequestTests.cs)。

### 登录/进城 0/36 疲劳动态投影

抓包模板中的 0/36 固定为 `00009C00000000000000`（used=0/limit=156，来自抓包角色的疲劳），由 `AfterBootstrap`（首个 1/143 之前推送）与 `AfterTownLoading`（1/120 之后推送）发出。原生客户端直接应用该推送值覆盖本地疲劳条；若始终发静态满值，角色真实疲劳106时客户端仍认为剩余156，使用疲劳道具会被本地条件（提示“当角色疲劳值在126点及以下才能使用”）拒绝，根本不会发送 1/507。

`NativeFinishedModule.PushBody(push, account)` 在 `push.Opcode==36` 且当前账号已选角时改为按实时角色投影：`LocalEntryPackets.Fatigue(LocalEntryModule.View(selected))`；登录与进城两处推送循环都走该入口。用法为 `used = FatigueLimit - Fatigue`：char2 的 Fatigue=106/FatigueLimit=156 时登录 0/36 为 `32009C00000000000000`（used=50/limit=156），使用疲劳道具成功恢复后 106→136 再推 used=20；Fatigue=156 时仍为 `00009C00000000000000`，无账号/无选角时保留原模板字节。真实客户端冒烟中该修正后客户端发出 1/507 并收到 ACK507 与 0/36 更新。回归见 [NativePaddedRequestTests](../Server/tests/Serve100.Tests/NativePaddedRequestTests.cs) 的 `FatigueProjection036`。

## 物品栏排列20

C2S/Game/class1/opcode20是原生`SORT_ITEM`，此前将它命名为普通物品使用并无条件拒绝是错误解释。普通恢复药剂仍由44处理。正文为`U32 length / protobuf`，按原生发送顺序包含三个varint字段：field2为容器、field3为分类、field4为排序参数。准入容器0、装扮1、个人仓库2、宠物7与护石46；其中护石只接入安全业务拒绝及pending释放，未实现护石资产整理。普通页分类1/2/3/10/4分别为装备/消耗品/材料/副职业/任务，个人仓库分类为20。现场请求`06000000100018012000`表示普通栏、装备分类、参数0；2026-10-25个人仓库实际请求`06000000100218142000`为容器2／分类20／参数0，旧解析器误以协议错误断开连接。长度、字段顺序、未知字段及U32溢出继续严格校验，未确认容器仍不回显到原生库存指针查询。

2026-10-26现场装扮请求`06000000100118082000`为list1/category8/order0，宠物`06000000100718062000`为list7/category6/order0，护石`06000000102E18132000`为list46/category19/order0。三者此前均被误判为协议错误断开。装扮整理开放容量内的装扮，宠物仅整理0..159宠物区，不移动160..215宠物装备及216..271消耗品。护石尚无完整服务端资产模型，因此不发成功或清空N13，回完整失败ACK20及N488说明，保持连接。

当前本服接入参数0的槽位顺序压紧：普通栏仅移动当前分类，个人仓库压紧已开放容量内的全部类别；不合并堆叠，快捷栏、共享材料、其他容器及锁定物品位置不变。合法容器的未接入参数和分类返回失败ACK，不因业务拒绝断线。这是本服整理规则，不代表已复现官方的全部品质/类型比较算法。持久化与重复政策见[资产](Modules/Assets.md#普通背包排列)。

2026-10-26用户操作日志与排序窗口选项交叉对应非默认参数（均沿同一个C20包体及ACK20）：list0/category1装备1品级、2Lv、3部位；category2消耗品3类型、4时间；category3材料6类型；category10副职业1品级、5类型；category9徽章9品级、10颜色。list1/category8装扮1品级、3部位。不能把不同页的类型参数3／5／6混成菜单索引1。徽章实际请求如06000000100018092009、0600000010001809200A，普通N13 list0完整投影并释放list0 pending，不发送空装扮页。

原生03972710..039729D4的label选择、039788DD读取UI+238及03B2D9CD写field4沿用相同C1B772AC客户端只读text快照，以Capstone5.0.7有界核对。label表为1→03972761、2→039727A7、3→039727ED（当前页区分部位／类型）、4→03972882、5／6→039728C8、8→0397290E；徽章9／10以实际请求和用户明确选项作为本轮配对证据，不把此局部label表当成全部客户端设置枚举。字段含义与本服比较策略分开记录，具体排序见[资产](Modules/Assets.md#设置排序规则)。

护石category19实际发送2Lv／1品级，符文category18发送2Lv／1品级／8第三选项（用户描述“组织”）；当前无相应完整资产模型，以上请求只回完整失败ACK与说明，不发成功或空N13，也不把它们扩展成已实现的护石／符文排序。

S2C/class1/20普通栏成功为`01 04 00 00 00 08 00 10 00`，失败为`00 00 00 04 00 00 00 08 00 10 00`：公共success（失败另含U16错误0）后总有U32长度及protobuf，field1=实际已确认容器、field2=错误0。个人仓库成功为`01 04 00 00 00 08 02 10 00`，失败为`00 00 00 04 00 00 00 08 02 10 00`。失败也不能省略protobuf。确定提交后先N13完整对应容器（背包或仓库），再ACK20释放该容器的原生pending并触发UI刷新；无变化仍刷新并回成功，但不写库。ACK20没有逐物品移动或本地扣除尾。

本轮复用同哈希text快照，Capstone5.0.7核对033C44A7..033C457E：成功和失败均以field1调用03A6EAD0取得容器，再03B1F420释放pending。03A6EAE1、03A6EB1B、03A6EB35分别明确支持1、7、46，不能将这三个已知容器等同任意外部库存指针；ACK20的field1原样使用对应容器。装扮先N13含完整suffix再成功ACK；宠物先N13包含未整理的装备／消耗品、N105恢复昵称／serial等详情，再成功ACK。失败仍只回完整失败ACK（护石另发说明）。配置的REA入口不可用，没有新的Ghidra结果。

本次绑定客户端DNF.exe SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`、映像基址0x140000000，对运行映像只读提取并以Capstone5.0.9定向核对以下RVA：03971C70..03971D07将普通页签映射到分类1/2/3/10/4；039788CF..039788F3把分类及UI+238参数交给03B2D870；03B2D9AE..03B2D9CD填充三个字段，03B2DAF3发送20，03B2DB02加入pending9。request类型名由0014A411指向0717B448的`DNFPB.cmd.PB_ENUM_CMDPACKET_SORT_ITEM`确认。033CD036..033CD044注册ACK20到033C4310，033C43BC读长度并于033C43FA解析RETURN；033C441A指向`ENUM_CMDPACKET_SORT_ITEM`。成功033C44A7..033C44E9按field1取库存、调用03B1F420释放pending并触发刷新；失败033C456F..033C457E也释放pending。field1/2及共同失败前缀沿用既有001503C0、03A41FD2/03A4201E证据。

迁移后的REA入口不存在，未获得新REA/Ghidra结果。运行映像、原始字节及定向反汇编保留于仓库外研究目录。测试使用独立合成向量、隔离SQLite和真实回环TCP；真实游戏界面仍待用户验收。

## 普通恢复药剂44

C2S/Game/class1/op44 有 15 个有效字节，兼容第 16 字节为零的形式。字段为 `slot U16 / list U8 / nativeReference U32 / template U32 / reserved U32`。普通药水仅接受list0、非零引用、正signed32模板及reserved0。nativeReference用于原生回调绑定，按不透明引用回显，不作为服务端UID或发放资格；来源身份由owner按实际槽、模板、实例及资源重新校验。未知库存类别或损坏结构走协议错误，不向原生库存指针查询回显危险类别。

当前 ACK44 为 16 字节。成功为 `01 / slot U16 / list U8 / nativeReference U32 / template U32 / zero U32`。失败无槽位，使用 `00 / error U16(0) / list U8 / nativeReference U32 / template U32 / zero U32`。普通药水先发回调，再发普通 N13。立即重放发送失败尾与已提交背包，避免重复消耗。20261217-145343 第734～735、807～808、1731～1732行可核对成功格式。见[药水](Modules/Potions.md)。

静态依据为SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址`0x140000000`的匹配研究映像。发送RVA03B34836..03B34935写44及上述15B；033CD1F5..033CD203将44注册至033CA7C0。成功消费者033CA7E3..033CA818读取slot/list/两个U32，033CAB43..033CAB98执行库存使用；失败033CABE3..033CAC22无条件读取list和两个U32。固定生命单位与既有Serve100 ItemUseService及CharacterService的hpTenths/mpTenths一致。该轮REA/Ghidra环境检查通过Node与引擎检查，但缺java.exe，未取得Ghidra反编译；使用同哈希原始PE字节的有界反汇编补证。原始字节和工具输出保存在仓库外。同版成功报文的后续补证见上段，尚未做游戏内验收。

同一44入口也承载 `[etc] 0` 的固定、百分比及等级表直接经验道具，字节和完整失败尾不变。匹配原生kind为0B：资源052F2905→052F3D01，工厂039E8050默认构造03B038E0，资格03B0BE00，经03B34836..03B34935发送44。ACK033CAB43→03B38080对该kind仅释放pending并在03B387BF..03B3885F扣除旧来源，不执行本地加经验。因此服务端必须共同提交扣源与成长，再ACK44；城镇沿已提交Actor2 Mode0/Mode1、技能19、任务和库存投影，副本沿37等级/U64经验/SP/TP及库存13，避免战斗中重建actor。即时重放使用失败尾加已提交投影，不能再次触发原生扣源。本服包序依据消费者设计，未声称原服整链抓包；已证字节、三类公式与待验边界见[经验道具](Modules/ExperienceItems.md)。本轮复用上述同SHA256研究映像，REA6.5.0/Ghidra12.1.4成功分析了与原字节一致的定向合成切片，保留VA/RVA和缺失外部上下文说明；UI仍为NOT_OBSERVED。

## 装备打造80、1734、430与272

[打造包体](../Server/src/Serve100.Protocol/LocalEquipmentCraftPackets.cs)使用匹配100客户端的解码应用层包体；字符串为U32字节长度+GBK，编码错误、NUL、超512字节和多余尾均拒绝。线上加密对齐不是应用字段，不能照参考服务端的分发视图补零。原生线体按加密块补齐时由本模块的80/430/272/205/1734解析探针选出应用层长度，见[原生请求体补齐与解析探针](#原生请求体补齐与解析探针)。

| C2S Game/class1 | 完整字段 | 长度 |
| --- | --- | --- |
| 80 | method U8,list U8,slot U16,itemId U32,material I16,protection I16,name DSTR,npc I16,npcMaterial I16 | 20+nameBytes |
| 205 | action U8,targetSlot I16,targetItemId U32,bookSlot I16,bookItemId U32,option U8，action 2 另带 name DSTR | 14 或 18+nameBytes |
| 1734 | space U8,slot U16,itemId U32,material I16，其后为零对齐尾 | 9或12 |
| 430 | list U8,slot U16,itemId U32,material I16,name DSTR,mode U8 | 14+nameBytes |
| 272 | sourceList U8,sourceSlot U16,targetList U8,targetSlot U16,selection I32 | 10 |

205 同时核对装备和增幅书的槽位及模板。提交后依次发送 ACK205 和 N14 背包差量。成功应答为 `01,action U8,bookSlot I16,remaining U32,targetSlot I16,attribute U8,0 U16`，action 2 追加新等级 U8。装备等级低于增幅书要求时，本服在拒绝应答后补发 N488，说明所需等级和实际等级。这是本服提示，未确认成品服在此分支的提示方式。

两轮历史空请求记录中，C80、430、272、1734 的同号应答应用体均为 `00 02 00`，C205 为 `00 11 00`。本服在解析阶段拒绝空请求，不提交打造命令。此差异只适用于空体，非空截断、材料不足、资格不符及已扣费的概率失败不能据此统一改码。原生长度探针须保留 80 名字后的两个 I16、430 的 mode、272 的完整 selection、1734 的材料槽和 205 的选项。205 的 action 2 还须保留完整的名字长度前缀。以上字段即使为零也计入应用长度。

80用method0强化、1增幅，430用mode0锻造。普通NPC、便携器和固定等级券共用相应请求，由material槽的实际模板区分。同一操作不能混入保护券、NPC额外材料或高级模式。272本轮接确定单颗宝珠，selection=-1/0；593原生13B是附魔师店铺的owner U16/recipe U32/count U8/equipmentList U8/equipmentSlot U16/cardList U8/cardSlot U16，不等于普通卡片直接使用，本轮不挂该店铺路由。1734是智慧产物装备改造：space 0背包/3穿戴，material为材料所在普通背包槽，包体在9字节应用字段后按加密块补0，故9/12字节两种形式都接受，非零尾拒绝；不带NPC字段。改造阶段复用物品核心raw119[10]（与强化等级同址），客户端按装备资源显示为改造阶段。1734成功回包与80完全相同（method0、consumableKind0），损坏result3同样追加返还清单，因此可复用80的ACK编码与差异投影，但必须发送在class1/1734上。

80成功ACK为`01,method U8,materialSlot I16,materialRemaining I32,protectionSlot I16,consumableKind U8,old U8,result U8,new U8,list U8,slot U16,extraSlot I16,[destroyRewards],npcMaterialSlot I16,npcMaterialRemaining I32,extra0 U8,extra1 U8`。固定27B；仅result3追加`count U8`及每条`slot I16,itemId U32,count I32`10B，因此损坏形式28+10×N。其他result没有这个count。未使用的extraSlot/npcMaterialSlot默认FFFF，末两字节保留0；不将未知字段命名成已证实业务。普通NPC和逐级便携器的consumableKind为0，指定等级强化券和增幅券为1（偏移10）。未消费保护券时FFFF；余额取已提交的实际来源槽，不回显客户端自报数量。

430成功ACK共13B：`01,materialSlot I16,remaining I32,old U8,result U8,new U8,list U8,slot U16`，result0成功、1保留等级的概率失败。272成功ACK共4B：`01,targetList U8,targetSlot U16`。三条失败均使用公共`00,error U16`，没有成功尾。本服普通拒绝默认error19，详细原因写诊断；未逐项宣称原生提示文本匹配。80/430消费者读旧材料和旧目标，故先ACK；80随后只发已提交前后快照中变化的普通槽NOTI14及绝对金币，穿戴目标额外发该穿戴单槽14和Actor2，武器保留Mode0外观刷新。不得为80重发全量背包13或无关穿戴槽：原生03402231→03B24980→03B34E50会析构、清除并重建普通物品对象，使仍打开的强化窗口持有失效目标；同版实际反馈为下一次请求切到另一件装备。NOTI14普通清槽为119B行：slot U16@0、FFFFFFFF U32@2，其余零，消费者03418CE6..03418CF9只删除该槽。材料多栈耗尽逐槽清除，损坏返还复用原槽时发送该槽当前新行；即时重放复用同一快照差异，不再次扣费。430的普通NPC锻造沿用原背包13、穿戴14和Actor2投影。便携锻造炉和固定锻造券在ACK后沿用80的差量投影，只有固定券成功时允许新锻造等级跨级提升。272先绝对更新再ACK。

37.9.13 离线映像 SHA256 `D9E26607B7896785CCDDC531C50E7122A9FF36BE041B36921941528355557606`，基址0x140000000。C80发送RVA03B4C22D..03B4C24E，响应033E306A读取kind，033E35A4..033E36A1区分逐级与固定等级。普通强化器已观察到C80 method0、材料在快捷栏、NPC及附加材料均为FFFF。C430发送03B47CD0，020E19B0和03A1DD05分别核对便携炉和固定锻造券的mode0，03973207..03973264读取后的新等级独立写回。均按本版字段排列，未套用其他版本的尾部。C430与固定券的依据为离线静态分析和独立TCP验证，尚待游戏内观察。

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

## 装扮属性调整451与成功提示

ACK451成功沿用`01 / avatarSlot U16 / ability U8`，失败外壳为`00`。匹配C1B772AC客户端、ImageBase0x140000000的只读text快照中，03879611读取U16、0387961F读取U8，0387962F通过03B22830取得目标装扮对象；03879651调用03AFE8D0应用选项，随后03879686把该对象指针置入R8，03879689..03879695以消息0x136交给完成弹窗。该回调依赖当前容器中的实际对象，不能在其后再全量重建装扮栏。

本服在确定提交后先发包含已提交能力与完整详情的N13/list1，再发ACK451，最后N13/list0校正调整箱数量。重放同样先同步装扮、回失败外壳、再同步普通背包，不再次成功扣箱。包体和Core11含义不变，不修改模板／克隆外观或存档结构。原始字节及Capstone5.0.7有界反汇编保存在本机研究目录；未取得新的REA/Ghidra结果，静态对象引用与自动包序验证不代表实际游戏UI通过。

同哈希客户端的只读运行实例确认本地角色vtable RVA083671D0的+1B38指向03D59600：03D59615限制技能号小于0x200，03D59679经+1BF0取得技能对象，再于03D59687调用03F59190取资格值。+1BF0指向03D58D40，03D58D9E..03D58DCB允许根据资源为尚未建立的技能创建对象。这是客户端内部资源资格，不等同服务端Gameplay.Skills中已分配的等级列表。服务端从已声明选项映射实际技能ID，并按已准备职业／转职成长上限校验，不新增451字段或技能学习通知；适用于PVF提供技能选项的上衣、下装及其他装扮部位。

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

C1122 mode0包体15字节：mode U8、来源槽U16、来源ID U32、咒书槽U16、咒书ID U32、次数U16（1～100）。成功ACK包含成功/零模式标志、次数、两个来源槽及奖励列表；每项为完整119字节物品核心加34字节零尾，最后两个U16为零。03390F00先消费来源再显示奖励，因此成功 ACK 先于库存通知。20261217-151024 第 642～644 行确认原生 490708133 与 490708134 解封得到 490708135 时只发 N14 列表 0，按槽升序投影用尽、剩余和获得的格位。其他配方仍沿用 N13；结果数量为本次增加量，不能将合并后的整堆数量当作本次所得。失败为00与error U16。业务事务见商城模块。

### 圣者遗物箱 C1829 / C1830 / C1831 / N1987

同版AF044研究映像、image base 0x140000000：C1829发送RVA00652CBD/00654DA5，包体24字节。前13字节为原生栈结构的不透明前缀，实抓含非零值，不作身份或零填充验证；随后mode U8（0单开、1十连）、来源槽U16、来源ID U32、双倍格I32（十连0～9，单开0）。保留精确长度及合法来源/选择检查。

ACK1829消费者RVA00659430：成功标志U8后固定193字节，依次mode U8、error I32、selected I32、gauge I32，随后固定10行，每行type U8、grade U8、普通ID U32、普通数量U32、限定ID U32、限定数量U32。type和grade均1～4；单开九个未用行全零，总体194字节。00658F33/00659077直接使用服务器数量，不再由客户端翻倍。00658D1E会查询背包剩余来源数量，因此成功后先用 N14 同步普通背包变更槽，再发 ACK1829 和 N1987。20261217-151024 第226～229行和第961～964行分别为十连及单开，第295行耗尽来源的槽号后为 FFFFFFFF 和数量0。第767、1076、1233、1410行为失败回复，未确认其业务原因。

C1830发送RVA00652ED0/00655655，只含13字节不透明前缀。ACK消费者006593C0成功只读通用成功标志，不承载第二轮发奖。

打开界面时客户端发送 C1831。37.9.13 客户端映像中 RVA 0065B003 取包号，0065B025 指定长度 13，0065B02B 写入不透明数据，0065B030 发送。原生请求按 8 字节对齐到 16 字节，长度探针保留应用体内的尾零。请求内容不作为角色身份、能量值或重放键。成品服七次请求后均紧跟 N1987，未见同号应答。本服按请求序号发送一条 class 0 / 1987，包体为当前账号能量 I32 小端值。

N1987 消费者 00659780 读取 I32 后查 UI2066，存在才更新 0064FD10，没有全局缓存。保留 C1715 心跳后的能量同步。开箱成功的 ACK1829 能量位于解码体偏移 10，与随后 N1987 的值一致。

ACK失败为00+error U16。210在本版是安全模式提示，禁止当背包不足使用。当前真实失败0另附已接入N488公告；局部消费者未见失败0停止动画分支，是否由外围分发解除等待须游戏内验收。原字节、REA/Ghidra切片与实抓帧保存在本机圣者遗物箱证据目录，不纳入Git。业务与本地明确规则见[商城](Modules/Commerce.md)。

### 账号金库开通305与资源扩容306

AF044映像、ImageBase0x140000000：C305发送04C70EC5..04C70EDA、C306发送04C710DD..04C710F2仅写opcode并flush，包体为空。命令注册033CDC4F/033CDC66分别绑定033A4260/033C5B20，消费者只使用共享U8成功标记及失败U16错误，不读取业务payload；成功ACK为01。305成功从05B13FA0取得PVF第一档并调用04C768C0设置容量；306成功从当前容量调用05B14010选择下一档，再设置容量。因此ACK先于N13/list12，后者U16为已保存绝对格数。存取金币307/308使用下述专用金额ACK，其他未知仓库命令不得套用该ACK。

原始字节映射及局部REA/Ghidra结果保存在仓库外研究目录。局部合成PE缺少外部callee和全局上下文，消费者结论同时与原始汇编、现有PVF表解析及实际C305空请求日志交叉核对。自动测试不替代用户客户端验收。

## 变身书44、形态211与取消212

490708126沿既有C44的15B请求/12B成功或失败尾。原生工厂039E7C10在039E7DA7匹配kind31，039E7E9A构造04091060，虚表0802EDC8的+310为040918C0。其成功使用回调先调用0408F640，再按int数组长度除2抽取索引；模板/秒数为同一二元组，字符串`npc`映射类别1、`monster`映射类别2、`creature`映射类别3；对应加密字符串RVA 07E56B18 / 073F8588 / 0772D4E0，经原始字符串解码与04091AAA / 04091AE7 / 04091B23赋值交叉核对。实际C211 `02020000009E9C3F1D`等五次请求也确认怪物类别为2，服务端白名单按2建立。04091B2B..04091B94发送C211：`kind U8 / formTemplate U32 / sourceTemplate U32`，恰9B。取消发送器02422080在02422115先清本地形态，0242211F..34发送空C212；本服不发送未经证实的211/212成功ACK。

N2 Mode0解析0374B690的栈中临时profile起点为rsp+70；rbp与它相差90。0374BD8E/98分别读取U8/U32，0374BDA2/AC写临时profile+4A8/+4AC。03F895F0将目的container偏移50后调用00AC03A0，03F83DB0返回同一profile；03C36360/03C37B30读取profile+4A8/+4AC更新形态。对空宠物、14空装备摘要、名称Actor的独立合成71B profile向量，现有兼容入口的形态类别位于body417，模板位于418..421。0374AA1E在配套SceneCompatSites中使用Absent16，不消费U16；形态后0374BDC9/BDE3/BDF9/BE08仍依次消费U32/U16/U32/8B，不能把该U16移到形态之前。原版未补丁读取顺序不能直接当作当前兼容入口的包体布局。默认零形态投影逐字节保持既有包体。

本服选择复用该已证N2 profile消费者同步外观，未声称这是原服C211回复抓包或原服包序。原生抽取、effect63城镇移速附加及本地到期计时保留在客户端；服务端只提交扣源、校验后续目标和投影。普通城镇资格沿现有scene8排除，未授权形态和跨owner凭据不会生成成功投影。

证据绑定AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E、ImageBase140000000及匹配PVF6D3791116A6242C4BDDB39726650BE77AC95EE19EA7679FE7FBE28B1240CC60F。REA6.5.0/Ghidra12.1.4已成功分析040918C0原字节合成切片，关键分派及发送/读取再核汇编。052DCA20整段解析尝试超出分析预算后已结束其所属工具进程，未获得该大函数伪代码；不能以它代替实际成功的窄函数分析。原字节、地址映射和工具输出保存在仓库外；本次提交保留已验收的Legacy71入口；用户于2026-10-20实测确认变身成功。Profile140兼容框架不属于本次提交。

## 装扮合成99

匹配受保护磁盘客户端SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`，ImageBase `0x140000000`。从已核对进程路径的运行中映像只读提取相关代码；本机无REA/Ghidra运行环境，采用Capstone5.0.9有界反汇编核对，代码区摘要与原始输出留在仓库外的任务研究目录。该运行切片不是完整解包EXE，不与历史AF044整文件SHA混同。

发送RVA`04BB81C0..04BB8643`：C2S class1/op99，完整22B包体为来源合成器槽U16、第一装扮槽U16/模板U32、第二装扮槽U16/模板U32、指定外观U32、能力U16、外观为1的标志U8、合成器类型U8。普通类型0、巨匠类型5均有实际请求相互印证。黄金沿material_upper的默认类型1（04BB85F3），稀有克隆合成器490709241沿其资源显式动作`[bind cube] 5`（490709241另有本版22B请求印证）；未以新增抓包宣称游戏内验收。槽位与模板必须由服务端当前资产核对。外观1表示随机外观，不是一个装备模板。

注册`033CD783..033CD791`将ACK99指向`033A19F0`。公共success/error后，成功读取U8扣除行数；每行list U8/slot U16/count U32；随后固定读取两个结果槽，每个为slot U16/template U32/remainingSeconds I32/ability U16。无额外稀有时第二行写FFFF/0/0/0，不省略固定尾。每个非零装扮模板之后还必须读取socket与color两个U32长度前缀块（033A1CBC→03A411C0、033A1CD2→03A41200，经03AC9DA0判断模板）；空详情也必须写两个零长度，模板0的空结果不写详情。三笔扣除、空详情时，一个产物的成功包体为55B，两个产物为63B，非空详情另加实际字节。上一版47B回复漏写条件块，会使客户端错读长度并退出；失败公共外壳为`00 00 00`。`033A1D60`将扣除向量和两个结果记录交给`04BB9F80`，失败沿`033A1E8F..033A1ED1`释放合成界面。

产物remainingSeconds与装扮库存Core6、Actor行offset5使用相同语义：永久0、有限期实际剩余秒数、到期-1，不能写品质随机数。普通装备的同位置仍为品质，宠物仍为编号，不能全局改写。

发送顺序为ACK99，再N13普通背包与N13装扮背包，全部从同一次已提交结果构造。即时重放发送失败外壳和权威背包，不二次执行成功回调。字节测试为独立合成向量；真实玩家抓包、客户端代码切片和PVF不纳入Git。概率与事务规则见[特殊资产](Modules/SpecialAssets.md#装扮合成器99)。

## 指定部位装扮合成1113

匹配C1B772客户端，base0x140000000。02A0A1D7..02A0A2E5写入并发送完整144B栈结构：来源槽U16@13、明确零标志U8@15、指定产物U32@16、属性U16@20、材料数U16@22、材料`slot U16/template U32`从offset24起每行6B，最多八行。prefix13B、未使用材料行及其后栈尾不具有已核实语义；不解释、不持久化、不回显，也不把opaque变化作为新操作身份。实际本版完美合成器请求与该发送代码一致。

只读运行注册表的ACK1113消费者为02A061B0；不能从其他版本套用99回复。公共成功字节后精确读取54B：状态I32@0为0、产物目标槽U16@4、模板U32@6、属性U16@10、未消费U16@12、八个材料槽I16@14..29、未消费尾24B。02A09D30仅对非负材料槽执行扣除，再以模板、属性和永久期限0创建结果对象；不足八件的材料槽必须为FFFF。未消费U16及24B尾写零是明确的本地保留字段策略，不宣称知道其原服语义。成功完整包体55B，失败使用公共`00/error U16`，02A06233..02A06237进入原生失败收尾。先ACK1113，再发同一次已提交结果的普通/装扮完整N13；来源数量、初始孔和持久化属性由权威N13恢复。不得先刷新背包再让成功回调二次扣除材料。

新增代码定位复用匹配原始映像和Capstone5.0.9；只读补充代码区及注册表，无注入/调用或自动游戏操作。原始快照、请求opaque及本机配置均留在仓库外，不进入Git。规则见[特殊资产](Modules/SpecialAssets.md#指定套装部位合成1113与追忆合成99)。

## 神器装扮制作1787与能量1929

匹配C1B772AC…D0E8B、ImageBase140000000。C1787发送RVA00F55A81..00F55B93复制45B：前13B是opaque未初始化栈数据，之后八个I32依次为模式、玄晶槽、高级/稀有材料槽0/1、升级目标槽、预览产物ID、选择属性、期数。模式0/1/2分别为玄晶升级、高级材料升级、直接合成；不用的模式字段不解释也不回显。产品ID按U32保存，其余字段按原生有符号域检查。原生处理表033CE92C把ACK1787注册到033B16E0。

ACK成功外壳后严格9B：结果标记U8、产物模板I32、结果值I32，总10B。结果标记表示升级/合成是否得到神器：得到神器时，结果值是已验证产物的选择属性编号（0..254）；未得到神器的返还物品使用实际PVF返还数量。末字段此前误记为无条件的数量，不能在神器成功时固定写1。未提交/无效/重放使用00 00 00失败外壳，释放窗口等待状态。提交后按同一结果发送ACK1787、N1929和两类完整库存13；预览不承担发奖职责。

成功属性来自Game owner已验证并提交的制作计划，不直接回显未经业务校验的请求。完整装扮库存13仍投影真实产物属性、期限、颜色和镶孔；ACK保持原生10B，不附加UAV1、完整Core或自定义属性尾。此修复只修改服务端，不修改ClientTools、客户端EXE或PVF。
N1929消费者03433780读取一个I32，调用00F56EA0更新窗口+6B8能量和原生进度条；无额外尾。服务端按账号保存并在选角/换角及每次已提交制作后投影。客户端重置00F509B4漏初始化+715，00F55875把该标记加入按钮置灰判断；对应客户端初始化兼容补丁已从本次合并范围撤下，不由本分支修改启动器补齐。未获取原服完整成功抓包，当前成功包序是依据已核实消费者与本服事务合同确定，游戏内行为保持待用户验收。

### 原生神器ACK字段范围复核

2026-10-23继续核对的客户端为DNF.exe，97925648字节，SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`，映像基址140000000；以下均为RVA。复用该目标的匹配运行快照，以Capstone5.0.7及原始机器码切片追踪。配置的REA入口不可用，没有新的REA/Ghidra反编译结果；局部实验不等于完整客户端分析或UI验收。

| 原生读取位置 | 字段 | 宽度 |
| --- | --- | --- |
| 公共ACK外壳 | 成功标志 | U8 |
| 033B173D→05078B10 | 是否得到神器 | U8 |
| 033B1757→05078CA0 | 结果模板 | U32 |
| 033B1761→05078CA0 | 神器选择属性／非神器返还数量 | U32 |

末字段经033B177C的第五栈参数传入00F546B0，在00F546DF装入EDI。三个结果页签先以空来源调用030E4530创建临时物品，随后00F548F3、00F549A7、00F54A6D把该字段交给030E55B0。030E55D5检查临时物品kind2（装扮），再由030E55E3调用03AFE8D0：更新原生装扮表的选择值（virtual+328返回表，表+518）、CreateData的选择值（virtual+340返回表，表+28）、实例选择值（030DF270），最后调用03443C50刷新原生装扮信息。输入装扮显示链00F57267..00F572C9也把实际装扮表+518的选择值传给030E55B0，独立证实其属性语义。

原生ACK、读取器、结果回调、030E55B0、03AFE8D0、两个表getter及实例setter的18项机器码切片实验覆盖三个页签、属性0/1/2/20/91/254，均从末I32更新两张表及实例选择值，再进入原生信息刷新。UI查找、RTTI、页签、分配、资源kind虚函数及保护值加密隔离；完整PVF和真实UI未执行。此前只追到创建临时物品的实验仍能证明附加尾未读取，但不能据此遗漏创建之后已有的属性设置调用。

同次实测对照选择编号20：原服务端发送`01 01 E5 97 2B 18 01 00 00 00`，完整装扮N13及背包实例为20，未悬浮的临时预览实例、提示表和CreateData均为1；本地旧补丁介入后同一对象才变为20。该对照与末字段设置链一致，原生成功回复应将末四字节改为`14 00 00 00`。无需猜测其他通知或添加自定义字段；游戏内验证须停用本地预览补丁，覆盖首次合成、换角、技能属性、脸部/胸部及升级失败返还。2026-10-23本地用户验收已确认“受身蹲伏等级+1”正确、脸部攻击速度与背包一致且无额外异常抗性42、换角或重登后的首次合成一致；只读复核033B1799与03ABE650保持原生字节，预览三处选择值均为20，未安装本地预览hook。该验收未逐一覆盖胸部、全部部位和每种模式。本地V3文件另行保留用于回退，不属于此修复依赖。

## 装扮镶孔206

匹配客户端DNF.exe SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`，已有映像基址0x140000000。发送函数RVA04A732E0（04A7338B..04A733F7）构造C206包体8B：装扮背包槽U16、装扮模板U32、普通生成器背包槽U16；实际用户请求完整帧21B，旧服务端为UnsupportedOpcode。

033CD115..033CD124注册ACK206到033997E0。公共success后读取装扮槽U16与生成器槽U16，成功包体5B；失败沿公共U16 error分支，通用拒绝为00/0000。回调处理旧库存对象与完成提示，服务端先发送装扮N13使完成提示引用刷新后的目标对象，再发ACK206，最后普通N13校正ACK的本地扣除，镶孔在装扮suffix中保存/投影，不在ACK追加未被读取的detail。重复请求不再发送成功回调，仍按装扮N13、拒绝外壳、普通N13刷新。没有原服抓包；格式依据本版原始字节与用户实际请求长度，自动验证使用独立合成向量，UI由用户验收。

## 宠物台词与支援引导

依据为 37.9.13 客户端离线映像 SHA256 `D9E26607B7896785CCDDC531C50E7122A9FF36BE041B36921941528355557606`，基址 0x140000000，以及 20261217-145343 同版成品服解码记录。行号从 1 起，偏移从应用体 0 起。

- 第 1587–1593 行先见 C100、ACK100、N101、N13、N105，随后为 C122 和 N119。发送 RVA 049353EF..0493545E，读取 RVA 034421A0、0344221C..03442225。旧样本 C122 为 `U8(3) U16(0) actor U32 text DSTR`；20261219 本机当前客户端 C122 为 `U8(2) U16(0) actor U32 text DSTR`（同结构仅首字节2），服务端两种都接受，N119 回包仍为 `U8(3) actor U16 U8(0) text DSTR`。文本长度为 1–255 个 GBK 字节。只接受当前角色的城镇台词，不发 ACK122，不转发给其他玩家。
- 第 772、777–778、1459–1461 行的 C1758 类型8分别设置编号35、11。发送 RVA 00C2D065..00C2D09E，应用体 21B，前13B 保留为不透明数据，随后为 action I32、index I32。成功应答首字节 1、随后 12B 零。N1810 读取 RVA 00C2A30C..00C2A3CE，前64B 与后512B 分属两套标志。类型8只更改前64B 的对应字节。账号级已读标记复用 client-view-flags.json，重复设置不重复写盘，进城时重新投影。
- 支援系统左下角回归礼物用 C1758 类型 1、索引 0。普通城镇中领取后依次发送 ACK1758、N14 两件、N13 列表 45 和 44、N1807。N1807 第 6 偏移的状态由 1 变为 2，偏移 12 为到期时间。进城按本账号的 `return_system` 重新生成状态，未建档的本地账号首次领取时建立 28 天周期。账号标记和两件 7 天礼包 490017645、490017641 在同一事务保存。背包空间不足、无资格或资源不全时拒绝，重复领取不补发。
- C160 开盒时自动激活的契约只消耗本次在对应槽位新增的数量，保留同次发放的称号、宠物和材料。其余支援任务奖励尚未接入。对未支持的支援操作、无效索引、写入失败返回拒绝，不发成功通知。拒绝首字节 0、错误码 1 取自成长任务 102 的拒绝样本。其他场景的具体错误码仍待核实。
- 第 1109–1113、1150–1159 行的 C64 积分购买分别为扣费和零价，ACK 后对应 N524 或 N413，普通单栈随后 N14。C507 action72 成功只发 N14、N524，耗尽时物品号为 FFFFFFFF。没有观察到成功 ACK507。

## 克隆装扮穿戴19

克隆穿戴沿已有C19完整28B移动，不新增请求。N13／N14的socket/color块后optionU32保存已复制款式；匹配客户端03402661读取并于03402A2A调用虚表+2C8，N14对应03418538／034185F6。Actor的模板后借用U32（含slot的行offset12）和Mode0摘要借用U32由同一option投影；033EDDAD读取前者，033EE76D..033EE7B6按实际模板及clear-avatar资源分支交给原生外观处理。紧邻的033EDDBC是既有启动器已置空的新增字段读取，不能再往旧wire插入一个option破坏后续解析。沿用同一C1B772AC…D0E8B原始快照及Capstone核对，REA盘不可用；独立字节/TCP通过不代表游戏内UI已验收。业务与完整事务证明见[克隆穿戴](Modules/SpecialAssets.md#克隆装扮穿戴外观)。

## 克隆装扮升级券507/action65

沿用C507的19字节完整正文：`sourceSlot U16 / sourceList U8 / reserved U32 / action U32 / targetList U32 / targetSlot U32`。本轮实际使用捕获 `4100000000000041000000010000002B000000` 与 `42000000000000410000000100000028000000`，分别选择普通栏65/66格的券及装扮栏43/40格目标；sourceList/reserved为0，action65，targetList1。不借用C99合成器接口。

ACK507沿用原生共同前缀，成功 `01 / sourceSlot U16 / sourceList U8 / action U32` 共8字节，失败 `00 / error U16=0 / sourceSlot U16 / sourceList U8 / action U32` 共10字节。成功回调先处理旧来源的本地扣除，因此先ACK再发普通N13、装扮N13实际快照；立即重复请求不重放成功扣除。既有共同消费者RVA039EA3D0在039EA42B..039EA444读取来源槽、栏和action，039EA521..039EA545处理来源扣除；沿用同版已有原字节分析，未修改启动器、PVF或客户端。真实TCP验证不代替用户游戏内UI验收。业务资格和各券清单见[特殊资产模块](Modules/SpecialAssets.md#稀有与神器克隆装扮升级券)。 神兽变更券复用同一action65，实际19字节请求04000000000000410000000100000000000000选来源快捷格4与装扮栏0。业务拒绝在原生失败ACK后追加既有N488公告，不改ACK字段或填通用成功；神兽输入/输出映射由PVF读取。

## 装扮分解202

匹配C1B772AC…D0E8B客户端，基址140000000。实际分解请求`18009FC91900`：目标装扮栏槽U16=24、模板U32=1690015，共6B；只处理list1，不将模板解释为NPC或普通装备26请求。033CD0FE..033CD10D注册ACK202到033A5710。公共成功后033A57B5读取来源槽U16、033A583E读取奖励行数U16；每行033A5875/033A587F/033A5889读取槽U16、模板U32、最终堆叠数量U32。数量为绝对值，不能发送本次新增数；消费者更新/创建奖励实例，末尾033A5A56..033A5A64扣除原装扮1件。成功包体5+10N字节；拒绝使用公共失败3B，重放不再执行成功回调。

提交后按ACK202、普通N13、装扮N13发送：ACK仍能引用旧来源和显示奖励，随后完整库存校正实际保存结果。失败不发奖、不删目标。字节向量为独立合成，用户请求为只读诊断依据；本轮REA入口在迁移环境不存在，没有新的Ghidra结果，使用既有匹配映像的注册和读取代码交叉核对。客户端UI待用户验收。奖励和事务边界见[特殊资产](Modules/SpecialAssets.md#装扮分解202)。

装扮分解后的徽章背包投影：345～360格是既有72格徽章页的高位，不能只允许最早20个徽章编号。Host从完整已验证模板的`LocalEmblemRules.IsEmblem`生成投影元数据，Protocol据此允许这些高位的非装备徽章，完整N13与增量N14共用判断；旧20编号兼容保持。此标记不新增线上字段，也不来自客户端请求。非徽章、装备和越界行仍拒绝；不迁移、删除或重算已存奖励。冷重连回归使用2550008、2550037、490706383及345/346/347/360格，复现并防止进城120投影因“Ordinary inventory capacity or slot mismatch”断线。

## 原生经验书30

当前DNF.exe SHA256为C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B，ImageBase0x140000000。以下为RVA，复用2026-10-24同目标只读代码快照，Capstone5.0.7核对原字节。配置的REA路径不可用，本轮没有新的REA/Ghidra结果；静态读取不代表客户端UI验收。

03B35790发送器在03B357A4置opcode30，03B357C4写U16普通背包槽，03B357C9提交；不带模板、数量、经验或C44的nativeReference。实际日志0400、0500、0300均被旧服务端记为UnsupportedOpcode且未回复。033CD1B0..033CD1C1以r9=0注册30→033AF780消费者。039E8670的内置来源分支涵盖1231/1232及表中1034～1037；该分类本身不是经验金额表。

成功ACK为12字节：`01 U8 / slot U16 / kind U8=0 / experience U32 / ignored U16=0 / ignored U16=0`。033AF7E3/033AF7F0/033AF7FA/033AF804/033AF813依次读取上述五项；slot用于找到并消耗旧源。kind0走033AF896..033AF9F7的EXP分支，两个U16在此分支不参与业务，不能猜作SP/TP或新奖励。例来源槽3、100经验：010300006400000000000000。失败只用公共`00 U8 / error U16=0`，无成功尾；失败消费者033B0747..033B09BD不额外读包体。

ACK先于绝对成长/库存投影。kind0消费者会使用返回增量更新本地显示与统计，因此不能在重放时再次发送成功；服务端提交后按既有N2或N37恢复真实累计经验、等级、技能及背包。本轮是在原生消费者基础上的本服同步实现，未宣称取得原服完整回包样本。六本金额是[模块中明确的兼容策略](Modules/ExperienceItems.md#原生经验书30)，不从原生分类函数或说明文案推导一般经验物品公式。

### 原生SP/TP技能书30的16字节成功应答

同一C1/30入口也被四种技能点书使用。成品服真实抓包中四次均为`C1/30` 16字节请求→`S1/30` 16字节成功回包，整批仅4次C1/30和4次S1/30，没有额外S0或N19推送。请求为`slot U16LE + 14字节0`；owner在`list0`按槽位读取实际模板，抓包用前的物品行证明`slot88→1031、slot87→1038、slot86→1204、slot85→1205`（各×2），用后与重登均为各×1，不能由槽号反推模板。

回包为`01 U8 / slot U16LE / category U8 / increment U8 / 11字节0`。`category=0x00`是SP，`0x11`是TP；`increment`与模板固定对应：1031→5、1038→20、1204→1、1205→5。四组完整包体（同批`decoded.jsonl`的C1/30行263/269/272/274与S1/30行264/270/273/275）：

| 模板 | C1/30请求 | S1/30成功回包 |
| --- | --- | --- |
| 1031 | `58000000000000000000000000000000` | `01580000050000000000000000000000` |
| 1038 | `57000000000000000000000000000000` | `01570000140000000000000000000000` |
| 1204 | `56000000000000000000000000000000` | `01560011010000000000000000000000` |
| 1205 | `55000000000000000000000000000000` | `01550011050000000000000000000000` |

这是本批原生回包的动态证据；本节没有新增该客户端的静态消费者结论。采样只覆盖Lv100剑魂、技能页I且技能类型II未解锁：四本书均成功，SP 14670→14695、TP 51→57，重登保持；原生存档`skill_point_bonus`为`{"Sp":25,"Tp":6}`。低等级拒绝、失败码、同一本连续重复和有双技能页的响应未被采样；本服仍按资源`minimum level`校验并采用既有失败`000000`+N488、立即重放失败ACK+快照同步，这些失败形态属于本服约定而非原生观测。业务、资格和持久化见[原生SP/TP技能书30](Modules/ExperienceItems.md)。

## 神器装扮城镇动作1786与完整角色头

C1786原生发送器RVA03C0C020..03C0C0E4发送20字节：前16字节为原发送器栈中未赋业务值的opaque前缀，最后I32为动作。03C0C09B写入最后字段，03C0C0BC按20字节发送；实测包括动作2/3及变化的opaque值。不得从前缀推断模板、数量或网络actor。命令注册033CE915绑定033A1400；该回调只处理失败19，共同结果前缀为`00 / error U16=19`，不承载成功动作信息。

本服沿已核对的N2 Mode0角色消费者投影动作。原生角色头长140字节，偏移131为动作状态、132为形态类型；03751281..037512BF分别写入profile+587/+588。03C44837读取该状态，03C47120处理1普通、2召唤、3骑乘／变身，并将4归一到普通状态。形态类型来自实际穿戴PVF，神兽女枪手为5，光翼天使女枪手为19；客户端根据对应资源自行展示不同动画，不由服务端硬编码坐骑或天使模型。

原启动器SceneRaw71将0374F2DC的原生读取宽度140固定为71，无法承载后段状态。配套开关`nativeTownProfile140`选择SceneRaw140，仍跳转原始读取器05078CC0；服务端同一开关只扩展N2 Mode0角色头，头前字段及其后装备、宠物、变身书、属性等包尾保持原有字节顺序。140字节头的缺省动作1表示普通状态；71字节入口逐字节保持原行为。就绪回执与桥接设置不一致时启动器拒绝启动，避免混用两种长度。

依据绑定磁盘客户端C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B、ImageBase140000000及已核对路径/启动时间的运行实例。本机配置的REA工具盘不可用，未取得新REA/Ghidra结果；使用Capstone5.0.9有界反汇编。原生字段复制代码段03751281..037512C5的SHA256为9EC40EB231063E100B6F83D00D51D9D8212A57B7A264759DAAD91B3783846A09，Unicorn2.1.4离线核对五种实际服务端向量的587/588写入；其他调用被替身化，只证明该字段复制，不宣称完整客户端执行或UI通过。原始代码和抓包留在本机忽略的研究目录。

### 神器装扮动作的服务端替代路径复核

继续匹配上述C1B772客户端、ImageBase140000000，复用已授权的只读运行快照，以Capstone5.0.7复核原始指令，并再次核对磁盘文件SHA256。快照包含已登记的启动器调用改写，不是未补丁磁盘映像；本轮未修改客户端内存、文件或PVF，也没有新的REA／Ghidra结果。

- ACK1786消费者033A1400在033A1404..033A1438只处理失败且error19的提示，没有读取成功状态或形态载荷。不能以额外成功ACK替代角色状态投影。
- N744注册0002F727..0002F736指向03749450，后者调用0374B690；0374B739确实独立读取140字节。但所核对的0374B690..0374C512字段更新没有复制动作／形态，未发现对头部131／132字节的直接引用，不能仅凭读取长度将其视作动作通知。
- 先用其他消息预置共享头，再发Mode0也不能保留状态：0374F297..0374F2D6先清零完整140字节，其中0374F2CF清零128..135，包含动作／形态；随后SceneRaw71只能恢复前71字节。直接给该读取器发送140字节则会使后续角色ID和名称等字段错位。
- 已复核的N2其他刷新分支在037488F2、03748972、03748C72仍调用0374F240，最终经过同一个被兼容补丁重定向的0374F2E8读取点，不能据此绕过宽度限制。

静态指令检查与五组清零／宽度投影向量分别覆盖普通状态、神兽召唤／骑乘、天使召唤／变身；只验证这些字段关系，不是完整客户端执行或新的游戏内验收。当前未找到可替代Legacy71兼容入口的可靠纯服务端路径，这一结论限于已复核消费者，不声称穷尽所有原生协议。已有#52方案及其用户验收记录保持不变：服务端按原生字段投影，配套启动器恢复140字节读取；不能将启用该既有开关称为完全不依赖启动器的方案。

## 流浪武士副武器24

C19沿用完整28字节封套。本次实际正文`000900E362E717010000000318000000000000000000FFFFFFFF0000`为list0/slot9的401040099，以count1放入空list3/slot24，actorIndexFFFFFFFF和state0/1为0；不是仓库容量错误。成功ACK19仍是既有11字节结果，随后完整N13、N14和N2 Mode1发布已提交实例。

N14 list3普通穿戴集合由十四槽扩为十五槽：12、13、14、15、16、17、18、19、20、21、22、23、24、25、32。slot24沿既有119字节普通装备行，空槽模板FFFFFFFF显式清除；Mode1/3沿既有033EDC30通用槽行，24不使用type26的宠物期限附尾。Mode0十四个0～13外观摘要及其后字段保持原格式。职业、光剑资源证明和数据保存合同见[装备](Modules/Equipment.md#流浪武士副武器槽24)。本轮复用现有原生消费者资料与真实请求，REA配置E盘不可用，未取得新的REA/Ghidra结果；自动验证不替代客户端UI验收。

### 账号金库金币307/308

本地目标DNF.exe SHA-256为C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B，ImageBase为0x140000000；复用2026-10-24只读原生代码快照，以下均为RVA。当前REA配置路径不可用，本次没有新REA/Ghidra结果；以Capstone5.0.7汇编、保存原始字节、现有PVF表及实际请求交叉核对，静态分析不代表客户端UI已验收。

C307发送器03B293F0在03B293FC设置opcode307，03B2941B写U32金额；C308发送器03B34DC0在03B34E11设置opcode308，03B34E30写U32金额。请求包体严格4字节；实际日志C307包体781B2300表示2300792金币，原服务端记为UnsupportedOpcode而未回复。Class1注册033CDC40附近绑定ACK307→033A55E0、ACK308→033CBDB0。

成功ACK为U8(1)+U32(实际转移金额)：033A55FB/033CBDCB各读取一次U32；033A5630从角色携带金币减去该值，033CBE09加上该值。它是转账增量，不能填写金库最终余额。失败共用U8(0)+U16错误：10为存取资金/请求失败，95为存入上限，94为取出携带上限；对应消费者033A568B..033A56AD、033CBE5B..033CBE7D。

N13消费函数03401C60，list12分支03401D31..03401D6D先读取U16实际容量，再读取U32金库绝对金币，之后才读U16物品数及119字节行。因此完整头为U8(12)+U16容量+U32金币+U16数量；例0C0100781B23000000为1格、2300792金币、0件。此前固定写0的字段改为已提交账号余额。成功顺序为Class1 ACK307/308、N13/list0绝对背包、N13/list12绝对金库；重新装载list12也必须带保存余额。

## BUFF强化登记1421/1360/1361

匹配DNF.exe SHA256 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`、ImageBase0x140000000；以下均RVA。本轮复用2026-10-24只读text快照，并用Capstone5.0.7有界核对；配置的E盘REA入口不可用，没有新的Ghidra结果。原始字节与汇编保留于仓库外研究目录，不附客户端或原始抓包。

C2S/Game/class1/1421完整6B：`skill U16 / part U8 / list U8 / slot U16`。01606528..01606595设置1421并依次调用04FB2AA0、04FB2680、04FB2680、04FB2AA0。真实`05010C000900`为技能261、部位12、list0、slot9；装扮`050100010000`为部位0/list1/slot0，宠物`05011A070200`为部位26/list7/slot2。016062C5..0160631D的技能选择发送`part=38/list=49/slot=FFFF`，实际`05012631FFFF`对应技能261；解除普通部位沿原生空来源list49、slotFFFF。模板／UID不是客户端请求字段，由服务端读取当前完整实例。

0000BFE0..0000BFF7注册1421消费者01601E30。成功flag使01601E30..01601E32直接返回，不读成功尾，因此ACK仅`01`；失败沿公共`00/error U16`，本服用中性0，不伪造256／262／263的特定业务含义，随后N488说明并恢复实际登记。失败消费者对256另读U32，本服不使用该错误号。提交后发送失败不撤销保存。

class0/N1360为`count U8 / (enabled U8 / part U8 / list U8 / slot U16)*count`，没有额外尾；01602322、01602390..016023BE分别读取这些字段。enabled1经03A6EAD0取得容器并按slot查完整来源，list3另有角色穿戴回退；enabled0保持原生初始化list49、slot-1，01602517以不回存网络的模式应用。服务端按0..37原生部位发送完整38行，缺席明确enabled0，防止前角色或旧来源残留；不加入物品模板、UID或未确认属性字段。

class0/N1361先清原生上下文，01602633读U16技能，然后016026A2..016026A9按“当前等于传入则0，否则传入”切换选择，最后016026B1调用同一N1360读取器。它不是绝对赋值。登录／重选及登记回复后的恢复先发N1361(0,完整部位)，需要非零选择再发N1361(saved,完整部位)；两者均在提交及完整库存／最终模式3投影之后。普通库存移动或刷新后仅补N1360，按已保存UID解析新的list／slot，不重发切换。独立字节与TCP测试不代替游戏内视觉验收；保存和来源可见性策略见[装备](Modules/Equipment.md#buff强化登记)。

### Mode1中的BUFF选择

继续匹配C1B772AC…D0E8B客户端，ImageBase140000000，以下RVA。0374DD48先消费穿戴，0374DD50调用0374CEE0；该读取器于0374CF6A调用016051F0清理当前actor的BUFF上下文，后者01605369经016039E0移除旧actor节点。0374CF82读U16技能，0374CF91读U8登记行数，0374CFB1调用01606230（index0、禁止回存网络）更新选择。随后0374DD58才调用0374B1C0读取名称装饰Raw8。该U16不能解释为actor绑定编号：原生消费的是BUFF技能，完整刷新写0会使选择归空。

Mode1在穿戴集合及其U32尾之后发送`BuffSkill U16 / registeredCount U8=0`，再接原名称装饰等字段。无穿戴／宠物行时技能位于body offset133；有行时随原有完整行长度后移，不硬编码索引。Host投影保存且仍已学的选择，未设置／已未学发0；完整和精简模式相同，full只影响前方穿戴集合。仅替换既有两字节的值，邻接字段与包长保持不变。登记行保持0，装备明细仍由N1360负责。

现场C19拖动包含N2 Mode1、C20整理没有Mode1，两者随后均有N1360。N1360不包含技能，不能修复此前角色包写0造成的选择丢失。专项TCP现在同时消费拖动后的Mode1技能与N1360位置；此前仅验证后者会漏掉这个覆盖。只读字节与有界Capstone5.0.7结果留研究目录，复用匹配text快照，配置的REA入口不可用，没有新的Ghidra或客户端UI运行结果。


## 2026-12-18 原生请求与登录推送复核

- C201 为 8 字节头加每行 7 字节，C907 为 7 字节头加每行 7 字节，C206、908 各 8 字节，C256 为 1 加每行 6 字节。请求按完整字段选长，末尾孔号 0 仍属于数据。装扮、装备及材料判断见[特殊资产](Modules/SpecialAssets.md#徽章镶嵌打孔和合成)。
- C99、100、102、202、211、237、290、291、451、490、1396 已接各自的长度探针。C102 保留 3 字节，C237 接受 16 或 17 字节。C1396 保留已有的 30～64 字节有效范围。C507 所有动作使用同一 19 字节头体。
- C63 已取得当前角色资产及限购记录或策略时，用现有商城投影生成 N851。C120 由转职模块发一次 N1141，移除随后覆盖计数的全零推送。C495、1438 在保存已读前复核会话，若写盘失败恢复旧值。C1758 类型 8 为账号标记，角色引导与剧情按角色保存。
- 21 对相邻通知中，N2035 偏移 105 和 N1981 偏移 4 的 U32 秒值一致。登录共用发送时刻，C1873 后 N2035 重新取发送时刻。N1981 在同一连接和账号会话内保留已发送的首档截止时刻，首档更新见[活动 4170](Protocols/Fate.md)。其余计数仍为兼容值，不据此发奖。
- 列表和选角时 N108 的战令活动 2520 复用进城的本服时间配置。未开放或已结束时，去除活动行与对应附加项。生效时同步详情起止秒和附加项截止秒。始终去除回归活动 2531。
- ACTIVE-SCAN 第 364～371、397～401 行的 C433 空查询及全零块返回错误 7，正常查询沿用 112 字节模板。C637 只对空体确认成功，有内容时按已见错误 2 拒绝。C433 的每日数据来源和 C1499 的 88 字节公会分支仍缺依据。
- fin-enter 第 30～56 行和 scan2-fin 记录的选角失败路径中，列表行不存在时 C4 返回错误 2，随后 C120、143、1499 返回错误 2，C1873 返回错误 1。未选角时不启动首轮城镇广播，C1873 拒绝后不发 N2035。选角成功后沿用正常加载路径。
- 未选角色的原生名单状态中，C2 空体或 16 字节全零只确认，无路径登记。有效报告仍走组队路径。C16、17、140、352、737、1445 沿用该状态的实测错误。sweep-full 的空请求只证明该阶段的空体应答，不能据此推断城镇正常操作的错误码。
- C18 区分命运和普通丢弃。C41、422、897、1279、1703 增加原生选长，C1772 校验尾零。C46 只在完成结算时转发，C117 只转发首次进入或新增暂存。组队与聊天在发送前复核角色与会话，防止切角后接收前一角色的消息。
- C194、467 校验视频通话的角色、目标和任务进度。C139、140、141、735、737、1445 收紧尾部、草稿和分页校验。C350、351 匹配申请人和区服，C352 按真实申请行构包，仍受帧长限制。
