# 协议与证据（第 3/5 篇）

> 返回索引：[Protocol.md](Protocol.md)

## 物品栏排列20

C2S/Game/class1/opcode20是原生`SORT_ITEM`，此前将它命名为普通物品使用并无条件拒绝是错误解释。普通恢复药剂仍由44处理。正文为`U32 length / protobuf`，按原生发送顺序包含三个varint字段：field2为容器、field3为分类、field4为排序参数。准入容器0、装扮1、个人仓库2、宠物7与护石46；其中护石只接入安全业务拒绝及pending释放，未实现护石资产整理。普通页分类1/2/3/10/4分别为装备/消耗品/材料/副职业/任务，个人仓库分类为20。现场请求`06000000100018012000`表示普通栏、装备分类、参数0；2026-10-25个人仓库实际请求`06000000100218142000`为容器2／分类20／参数0，旧解析器误以协议错误断开连接。长度、字段顺序、未知字段及U32溢出继续严格校验，未确认容器仍不回显到原生库存指针查询。

2026-10-26现场装扮请求`06000000100118082000`为list1/category8/order0，宠物`06000000100718062000`为list7/category6/order0，护石`06000000102E18132000`为list46/category19/order0。三者此前均被误判为协议错误断开。装扮整理开放容量内的装扮，宠物仅整理0..159宠物区，不移动160..215宠物装备及216..271消耗品。护石尚无完整服务端资产模型，因此不发成功或清空N13，回完整失败ACK20及N488说明，保持连接。

当前本服接入参数0的槽位顺序压紧：普通栏仅移动当前分类，个人仓库压紧已开放容量内的全部类别；不合并堆叠，快捷栏、共享材料、其他容器及锁定物品位置不变。合法容器的未接入参数和分类返回失败ACK，不因业务拒绝断线。这是本服整理规则，不代表已复现官方的全部品质/类型比较算法。持久化与重复政策见[资产](Modules/Assets-02.md#普通背包排列)。

2026-10-26用户操作日志与排序窗口选项交叉对应非默认参数（均沿同一个C20包体及ACK20）：list0/category1装备1品级、2Lv、3部位；category2消耗品3类型、4时间；category3材料6类型；category10副职业1品级、5类型；category9徽章9品级、10颜色。list1/category8装扮1品级、3部位。不能把不同页的类型参数3／5／6混成菜单索引1。徽章实际请求如06000000100018092009、0600000010001809200A，普通N13 list0完整投影并释放list0 pending，不发送空装扮页。

原生03972710..039729D4的label选择、039788DD读取UI+238及03B2D9CD写field4沿用相同C1B772AC客户端只读text快照，以Capstone5.0.7有界核对。label表为1→03972761、2→039727A7、3→039727ED（当前页区分部位／类型）、4→03972882、5／6→039728C8、8→0397290E；徽章9／10以实际请求和用户明确选项作为本轮配对证据，不把此局部label表当成全部客户端设置枚举。字段含义与本服比较策略分开记录，具体排序见[资产](Modules/Assets-02.md#设置排序规则)。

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

[打造包体](../Server/src/Serve100.Protocol/LocalEquipmentCraftPackets.cs)与[净化包体](../Server/src/Serve100.Protocol/LocalEquipmentPurifyPackets.cs)按 100 客户端解码后的应用层字段解析。DSTR 为 U32 字节长度及 GBK 正文，拒绝编码错误、NUL 和超过 512 字节的正文。各操作独立判定应用层长度，见[原生请求体补齐与解析探针](Protocol-02.md#原生请求体补齐与解析探针)。

| C2S Game/class1 | 完整字段 | 长度 |
| --- | --- | --- |
| 80 | method U8,list U8,slot U16,itemId U32,material I16,protection I16,name DSTR,npc I16,npcMaterial I16 | 20+nameBytes |
| 204 | targetSlot U16,targetItemId U32,materialSlot I16,materialId U32 | 12 |
| 205 | action U8,targetSlot I16,targetItemId U32,bookSlot I16,bookItemId U32,option U8，可选 name DSTR | 14 或 18+nameBytes |
| 1734 | space U8,slot U16,itemId U32,material I16，其后为零对齐尾 | 9或12 |
| 430 | list U8,slot U16,itemId U32,material I16,name DSTR,mode U8 | 14+nameBytes |
| 272 | sourceList U8,sourceSlot U16,targetList U8,targetSlot U16,selection I32 | 10 |

C204 和 C205 均核对背包中目标及材料的槽位和模板。提交后先发同号 ACK，再发 N14 背包差量。两者均可处理有效期内的装备，拒绝到期、锁定或整理锁定的实例。

C204 成功体共 12 字节，排列为 `01,materialSlot I16,remaining U32,targetSlot U16,attribute U8,value U16`。净化只揭示已保存的异次元属性，`raw119[19]` 写入类型 1～4，`raw119[20..21]` 写入原数值。没有隐藏属性记录或材料不符时返回 `00 14 00`，不扣料。

C205 的动作 0、1、2 均接受 14 字节前缀及可选名称。对齐尾须全零、少于 16 字节且使总长对齐至 16 字节。成功体为 `01,action U8,bookSlot I16,remaining U32,targetSlot I16,attribute U8,value U16`，其中 `value` 为已提交的异次元属性基础值。仅动作 2 追加新等级 U8。拒绝返回 `00 11 00`。装备低于增幅书的等级下限时，本服另发 N488 说明所需和实际等级。

两轮历史空请求记录中，C80、430、272、1734 的同号应答应用体均为 `00 02 00`，C205 为 `00 11 00`。本服在解析阶段拒绝空请求，不提交打造命令。此差异只适用于空体，非空截断、材料不足、资格不符及已扣费的概率失败不能据此统一改码。原生长度探针须保留 80 名字后的两个 I16、430 的 mode、272 的完整 selection、1734 的材料槽和 205 的选项。205 若带名称，须保留完整的长度前缀。以上字段即使为零也计入应用长度。

C80 的 method 0 为强化、1 为增幅、2 为锻造。method 0 的材料槽若为便携锻造炉或锻造券，按锻造结算，ACK80 回显原 method。C430 的 mode 0 接受 NPC 锻造、便携炉和固定锻造券，mode 1 仅接受便携炉。锻造不发强化成功提示。

C80 的 `npcMaterial` 须为 `FFFF`。`protection` 为 `FFFF` 表示未选，使用保护券时填独立保护槽。仅 NPC 或便携器逐级强化、增幅且失败会破碎时可用匹配的保护券。三类固定等级券只允许提升对应等级，均不能搭配保护券。打造不要求满耐久，解封词条和原到期时间随装备保留。C80 非空请求被拒绝时共用错误码 19，客户端的等级提示无法单独证明等级不符，具体原因看 `LocalEquipmentCraftRejected` 的 `Reason`。

272本轮接确定单颗宝珠，selection=-1/0；593原生13B是附魔师店铺的owner U16/recipe U32/count U8/equipmentList U8/equipmentSlot U16/cardList U8/cardSlot U16，不等于普通卡片直接使用，本轮不挂该店铺路由。1734是智慧产物装备改造：space 0背包/3穿戴，material为材料所在普通背包槽，包体在9字节应用字段后按加密块补0，故9/12字节两种形式都接受，非零尾拒绝；不带NPC字段。改造阶段复用物品核心raw119[10]（与强化等级同址），客户端按装备资源显示为改造阶段。1734成功回包与80完全相同（method0、consumableKind0），损坏result3同样追加返还清单，因此可复用80的ACK编码与差异投影，但必须发送在class1/1734上。

80成功ACK为`01,method U8,materialSlot I16,materialRemaining I32,protectionSlot I16,consumableKind U8,old U8,result U8,new U8,list U8,slot U16,extraSlot I16,[destroyRewards],npcMaterialSlot I16,npcMaterialRemaining I32,extra0 U8,extra1 U8`。固定27B；仅result3追加`count U8`及每条`slot I16,itemId U32,count I32`10B，因此损坏形式28+10×N。其他result没有这个count。未使用的extraSlot/npcMaterialSlot默认FFFF，末两字节保留0；不将未知字段命名成已证实业务。`consumableKind` 位于偏移 10，强化券和增幅券为 1，NPC、逐级便携器和锻造为 0。保护生效时 `result=2`、`new=0`，`protectionSlot` 填实扣的保护券槽位，N14 同步剩余数量或清槽。成功时不扣保护券，所有未消费保护券的结果均填 `FFFF`。材料余额取已提交的来源槽。

430成功ACK共13B：`01,materialSlot I16,remaining I32,old U8,result U8,new U8,list U8,slot U16`，result0成功、1保留等级的概率失败。272成功ACK共4B：`01,targetList U8,targetSlot U16`。三条失败均使用公共`00,error U16`，没有成功尾。本服普通拒绝默认error19，详细原因写诊断；未逐项宣称原生提示文本匹配。80/430消费者读旧材料和旧目标，故先ACK；80随后只发已提交前后快照中变化的普通槽NOTI14及绝对金币，穿戴目标额外发该穿戴单槽14和Actor2，武器保留Mode0外观刷新。不得为80重发全量背包13或无关穿戴槽：原生03402231→03B24980→03B34E50会析构、清除并重建普通物品对象，使仍打开的强化窗口持有失效目标；同版实际反馈为下一次请求切到另一件装备。NOTI14普通清槽为119B行：slot U16@0、FFFFFFFF U32@2，其余零，消费者03418CE6..03418CF9只删除该槽。材料多栈耗尽逐槽清除，损坏返还复用原槽时发送该槽当前新行；即时重放复用同一快照差异，不再次扣费。430的普通NPC锻造沿用原背包13、穿戴14和Actor2投影。便携锻造炉和固定锻造券在ACK后沿用80的差量投影，只有固定券成功时允许新锻造等级跨级提升。272先绝对更新再ACK。

37.9.13 离线映像 SHA256 `D9E26607B7896785CCDDC531C50E7122A9FF36BE041B36921941528355557606`，基址0x140000000。C80发送RVA03B4C22D..03B4C24E，响应033E306A读取kind，033E35A4..033E36A1区分逐级与固定等级。普通强化器已观察到C80 method0、材料在快捷栏、NPC及附加材料均为FFFF。C430发送03B47CD0，020E19B0和03A1DD05分别核对便携炉和固定锻造券的mode0，03973207..03973264读取后的新等级独立写回。均按本版字段排列，未套用其他版本的尾部。C430与固定券的依据为离线静态分析和独立TCP验证，尚待游戏内观察。

研究映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址0x140000000。请求发送RVA03B2F07D..03B2F1CE（80）、03B2AC12..03B2ACE2（430）、040924F6..0409256E（272）；80消费033C6B40，430静态注册0003248C/00032496到03955DB0并在03955E76..03955ED0读字段，272注册033CD6D6到033A79D0。核心读取038EEC0E和038EEC5A分别读取卡片14..17与升级数18，030DEE44..030DEE99及030DED49..030DED9E写入实例；参考服务端私有99B核心的13/17偏移不属于线上119核心。REA本次doctor仍缺java.exe，以上为匹配原字节的有界Capstone与参考托管IL交叉核对，原始材料不进入Git。独立向量和合成TCP不替代客户端操作验收；业务范围见[装备打造](Modules/Equipment-01.md#标准装备打造)。

### 装备打造与原生全服播报 N86

普通、便携器和券由实际结算方式决定播报分支。C80、C430、C1734 首次提交后先发本人结算和资产变化，随后向本 Host 已进城的角色发送 class 0、序号 0 的 N86。收件范围含本人和其他频道。服务端只传事件与物品数据，角色名、装备名和中文模板由客户端解析。删除原先额外的 N488 个人成功行，不使用 N358 或 N118 模拟打造消息。

- N86/1 依次写 U8 类别 1、U8 成功、U16 角色、U32 装备、U8 等级、魔封词条、U8 方式、U32 融合 ID。方式 0 强化、1 增幅、6 改造。本版 `etc/upgrade.etc`、`etc/amplifyupgrade.etc`、`etc/upgrade_remodel.etc` 的 `[notice]` 分别为 12、12、5。
- N86/14 依次写 U8 类别 14、U8 成功、U16 角色、U32 装备、U8 强化值、U8 锻造阶段、魔封词条、U32 融合 ID。客户端按有无强化值选择模板。`etc/upgrade_separate.etc` 没有公告门槛，沿用 S5A3 第 5 阶的规则。固定锻造券失败不播。
- 魔封部分先写 119 字节核心 0x47 的数量。非零时逐条交错写入 0x48、0x4B、0x4E 起的三列，追加 0x51、0x52 两字节。修改索引不为 FF 时再带 0x53 起四字节。
- 成功用提升后的等级，失败用尝试前的等级和装备，客户端显示失败目标时加一。低于门槛、无提升的成功、预检拒绝、回滚、重放及写入增幅属性的书不触发打造播报。

本版 0x14342F580 分派 N86。0x14342F886 消费打造，0x14342FB33 消费锻造，0x1432F1700 消费魔封词条。角色查找失败时客户端会跳过消息。对未登记该角色的收件人串行发送 N2 模式 0、N86、N6，省略 N23 场景位置，保留已知角色。N86/2 礼盒与装备罐、/13 金币罐复用这条投递路径。/6 满级、/11 悲叹之塔、/18 具名奖励和 /20 二觉直接携带名称。其余类别与生效条件见[原生播报表](Modules/NativeNotices.md)。

验证见 `CommerceIntegrationTests.MagicSealTicketTcp`、`EquipmentConsumableTcp`、`PartyWorldTests.EquipmentNotice.cs` 和 `EquipmentCraftPacketTests.cs`。

## NPC装备修理23

Game/class1/C2S23是完整8字节：`list:U8, slot:U16, repairItemSource:U16, mode:U16, quick:U8`。第三字段是维修券／维修道具的库存槽，历史DTO和receipt保留属性名`Npc`以兼容旧JSON，不代表NPC身份。普通ItemShop菜单先清除道具上下文并发送FFFF；正值不能按NPC编号或截断后的NPC编号授权。普通NPC模式为mode0/quick0；list0为普通背包、list3为普通穿戴，list0/slotFFFF修理两者全部损坏装备。已观察穿戴单件`030C00FFFF000000`和背包单件`000B00FFFF000000`。FFFF仍须核对当前区域可见修理商人，或洞察当前正式救援现场，不能授权任意场景。7字节自动修理另走服务入口。道具来源仅接受单件、mode0/quick0 的指定修理券，非零mode/quick及特殊容器继续拒绝。

S2C/class1/23成功体为10字节：`flag1:U8, gold:U32, list:U8, slot:U16, parameter0:U16`。参数0令原生消费者将目标耐久恢复到资源上限；失败为`flag0:U8,error:U16`，本轮使用通用error0，保留具体内部原因。NPC修理成功ACK之后发布普通背包13与穿戴14绝对快照。道具修理则依次发送ACK23、N14目标装备单行、N14修理工具余量单行（用尽为模板FFFFFFFF），不发金币增量。序列参照典藏版逻辑并已做本服TCP测试，并非新增客户端抓包。

匹配研究映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、基址0x140000000。原生菜单发送器RVA04AA37B5..04AA382E分别写opcode23与上述字段；全局0A08A40C由维修券039FFBA0／维修道具039FFC20写入03B20610查询所得库存槽，ItemShop菜单02FCF5E7／02FD2117清为FFFFFFFF，发送时截成U16 FFFF。033CD08F..033CD09D注册ACK23到033B7200，033B7252/033B725F/033B7268/033B7272读U32/U8/U16/U16，033B7296按slotFFFF分流全修，033B752E按list0/3分流单件。基础费用最终计算位于0532AE90..0532AF14，末尾常量为0.5、逐件使用单精度，不能替换成逐耐久进位。原字节、PE映射、Capstone结果与实际PVF保存在私有研究目录；没有新的Ghidra结果。费用和当前范围见[装备合同](Modules/Equipment-01.md#npc装备修理)，游戏内验收另行记录。

## 魔法封印393

C2S/Game/class1/opcode393包体恰为4字节：equipmentSlot:U16、scrollSlot:U16；金币模式scrollSlot=FFFF。原生发送03B2CF28..03B2CF61和本地失败帧`20 00 FF FF`分别确认编号、字段与槽32；旧服务端记录UnsupportedOpcode，之前未接入。地址为RVA，研究映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，映像基址0x140000000。依据为同哈希原字节/有界反汇编；REA环境检查缺JDK21且Node版本不足，没有成功Ghidra反编译结果。

原生032D5130读取库存核心偏移 0x47 的数量，48～4A三个词条编号，4B～4D第一比例，4E～50第二比例，51种子，52改造索引，53标记及54～56改造词条。两个比例为百分比输入，03B40950取两者均值，03B42600选择属性对应比例，03B41F30插值实际属性；032D5AC0设置生成显示数值用的种子。首次解封设置索引FF，不伪造已经改造的词条。后续强化、增幅及锻造保留 `0x47..0x56` 的魔法封印词条。Actor 条件语法仍由 LocalEquipmentPackets 单独编码。

本服确定提交后先NOTI14绝对更新金币与目标119字节行，再发class1/393成功体`01`；拒绝使用公共结果/错误前缀`00 00 00`，不扣费。03A41FD2/03A4201E确认公共U8结果与失败U16错误；匹配运行时393没有专用class1回调，结果窗口03253740从库存取装备。该通知顺序是依据消费者设计的本服方案，没有冒充原版成功抓包；客户端UI仍NOT_OBSERVED。抽取参数与临时策略边界见[装备](Modules/Equipment-01.md#魔法封印解除)。

### 魔法封印属性变换429

37.9.13 发送函数 03B49E80～03B49EC8 写入 U16 装备槽、U16 固定 0、U8 词条下标。实测槽 41 第一条为 `29 00 00 00 00`，原生补零后共 16 字节。C429 按 5 字节探测，保留末尾的零下标。

库存读取 032F162E～032F169C 保留原始三组数组，0x52 为被替换的下标，0x53 为变换结果的附加字节，0x54～0x56 为新编号及两个比例。本服将 0x53 用作变换种子。成功后先发 N14 金币及装备绝对值，再发 ACK429 `01`。拒绝返回 `00 13 00`。TCP、SQLite、重放、重连回归见 `MagicSealModifyTcp`，尚无原服成功回包样本。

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

成功后发送ACK490、N13普通背包、N13装扮背包。即时重放使用失败envelope及完整权威背包，不重复成功回调或业务消耗。所有body在首帧发送前构造，发送失败不回滚已提交事实。REA6.5.0/Ghidra12.1.4函数切片的伪代码已与同哈希原字节和完整调用方核对，切片是分析容器，不能代替客户端运行验收。颜色定义与业务范围见[特殊资产](Modules/SpecialAssets-01.md#装扮染色)。

## 宠物孵化102

AF044客户端base140000000，UI确认04AA3D70通过03A6EAD0和03B20AD0取得真实list/slot，04AA3E19调03B2B410；该入口跳保护包装，未宣称解出其完整代码。实测C102为`07 64 00`、`07 65 00`，解析为U8 list/U16 slot且必须正好3B。ACK消费者033AF680先无条件清list7 pending，成功仅U8=1，没有模板或数量尾；失败为公共U8=0/U16 error。当前拒绝用error0，04D6C980对其返回无额外对话框；详细原因写业务日志，不冒充某个已确认错误提示码。

孵化成功提交后发送ACK102、N13/list7完整核心、N105完整宠物详情；重复请求发失败ACK并恢复同一权威快照，不重放成功UI回调。N13使用原槽和serial更新资源模板，完整事务与资源条件见[特殊资产](Modules/SpecialAssets-02.md#宠物蛋孵化102)。UI效果为NOT_OBSERVED。

