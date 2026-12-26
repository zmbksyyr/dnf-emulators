# 协议与证据（第 2/5 篇）

> 返回索引：[Protocol.md](Protocol.md)

## 任务完成券507与预检1422

[LocalQuestTicketPackets](../Server/src/Serve100.Protocol/LocalQuestTicketPackets.cs)接入C2S/Game/class1/op507，解码体严格19B：`slot U16 / list U8 / reserved U32 / action U32 / argument0 U32 / argument1 U32`。当前只接受list0、reserved和两个argument均0，来源资源与action须匹配。已证动作119一觉、122二觉、241三觉、130指定任务、77外传、99成就、101全部、137辅助、181主线、183侧线、171GM券。`use action packet=0`不代表无需请求；130有独立确认回调，仍发送同一507。239通讯器继续交原处理器。

S2C/class1/op507成功恰8B：`01 / slot U16 / list U8 / action U32`；失败采用安全error0的10B：`00 / error U16(0) / slot U16 / list U8 / action U32`。以上11动作无额外成功尾。客户端成功回调先在旧槽删除或减一，故服务端先ACK，再发角色Mode0/Mode1、技能19、完成标志356、活动/可接受任务及权威完整库存；所有帧先构造后发送，不添加普通34奖励尾。

77和101先通过1422发送源模板ID U32；成功只回`01`，失败`00 00 00`，预检不扣券、不写任务。客户端成功后按模板找到源槽，再发送507；1422目标0仍沿免费过去任务预检，1449合同不变。171客户端先发送176文本`//lvclear 90`，随后507；本服不因此授予GM权限，仅处理经过持券校验的507。

130的使用前回调RVA039F6090在039F6277/039F62B4调用03019380/030193E0，按资源参数查活动vector与候选vector；没有命中便不进入确认发送链。21 handler033EF8D0经033EFB1E→02FFBE10把field4 ID加入owner+A0候选vector，正是030193E0的读取集合。故装备栏任务即使只有完成券执行能力，也须在符合展示资格时进入21；不得用伪造561活动项或356完成位替代。以上复用同SHA256的原字节证据，未改507字节格式，未观察客户端UI。

证据绑定客户端SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`、映像基址0x140000000。发送RVA03A04274..03A04304、130回调03A032F0..03A03386，ACK消费者039EA3D0/039EA521/039EA535，1422预检0302C600、回调03007800，GM文字039FBAB0。44个有界范围、12786条指令及5个虚表指针已逐字节复核；REA/Ghidra因Node/JDK环境不满足未完成，使用同哈希原字节分析。该证据证明字段与包序，不证明原服完整批量筛选算法；具体本服规则及不确定券范围见[任务模块](Modules/Quests-01.md#任务完成券)，客户端UI保持NOT_OBSERVED。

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

510请求原生为 `slot U16 / selectionCount U8 / (itemId U32 / option U8) × selectionCount`；当前 `[usable cera package]`0固定包只允许selectionCount=0，共3B，自选资源不接受510替代。常规成功ACK510为 `01 / sourceSlot U16`，失败为`00 / error U16`，均3B。35914B5/35914D7会在成功回调删除旧箱或扣1，该分支先ACK510再完整NOTI13，避免先刷新时误扣复用原槽的新奖励。`[cera package]`0与`[cera booster]`0/1不是usable包别名；尚未闭合其统一普通库存开启入口，不能根据资源语法直接套160/510。开盒的资产原子性与实际支持范围见 [Commerce](Modules/Commerce-03.md#pvf-固定礼盒与普通自选礼盒)。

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

普通装备协议使用[资产说明](Modules/Assets.md)中的已证实原生槽。NOTI13/14由配套启动器在34022A7/3418486读取完整119字节核心；普通穿戴通知14包含14个槽及FFFFFFFF清空行。Actor Mode1/3的33EDC30装备创建行是独立条件语法：[LocalEquipmentPackets](../Server/src/Serve100.Protocol/LocalEquipmentPackets.cs)逐字段构造记录向量、DWORD向量、索引列及有界晚段blob，空普通行56字节，非空行可变长度；禁止截取库存核心替代。源Serve100 fd59e68的NativeEquipmentSlots100/NativeEquipmentFields100核证原生槽和读取器；本仓库[EquipmentAssetsTests](../Server/tests/Serve100.Tests/EquipmentAssetsTests.cs)使用独立98字节条件向量和槽9借用摘要向量，属于合成协议验证，客户端UI为NOT_OBSERVED。原先混用宠物模板/serial的八字节Actor专尾已按匹配消费者更正为名称装饰模板/期限，详情见下段；宠物105和城镇宠物显示保持独立，装扮仍有socket/color条件块。完整Mode1/Mode3另包含slot26宠物创建行：PVF type26在放大字段后、记录向量前读取额外I32剩余秒数（033EDEBF），永久为-1，空条件行60字节；N13/14宠物核心0x16读取相同剩余秒数（038F3340），编号仍位于核心offset6/Actor行offset5。N14无法初始化空穿戴槽（034185BF），必须先由Actor创建。详见[特殊资产](Modules/SpecialAssets-02.md#宠物穿戴创建与刷新)。

N2 Mode0十四摘要行后，以及Mode1/3装备绑定后的专尾，均为`U32名称装饰模板 + U32绝对到期秒`。AF044映像RVA0374B1C0/0374B208读取Raw8，0374B2CC比较期限，0374B42D创建装备type30；038F0AA7写CreateData+88，与038EEE4E从Core56读取的期限同址。零模板清除slot30显示；不能发宠物serial，也不能将其塞入十四个普通摘要行。NameTag单品C64兼容0/FF/00与0/FF/FF，ACK仍用普通category=-1。N13角色金库list2和账号金库list12头U16为实际容量；装扮list1头U16为extra，每档8、容量120+extra。购买/重连投影及迁移边界见[特殊资产](Modules/SpecialAssets-01.md#装扮栏扩容与名称装饰卡)和[商城](Modules/Commerce-02.md#角色金库商城扩容)。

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

## 物品锁设置267与705

成品服第10批成功样本只证明两种设置：非空普通栏装备（list0/slot19、template101040375）的左Alt装备锁为 `C1/267` 8B `0013000000000000` → `S1/267` 8B `0100130000000000` → `S0/251` 8B `0100001300010000`，DB `native_item_protection` 写 `(state1,unlock_at0,sort_lock0)`；同一格的左Ctrl位置锁为 `C1/705` 8B `0013000000000000` → `S1/705` 8B `0100130000000000`，无额外S0，DB同一行 `sort_lock` 0→1且`state`保持1。第7批空格无反应及泛型修饰键失败仅作失败对照，不证明空格或其它键码可成功。

本服请求解析为list U8@0、slot U16@1、其余5B必须为零。C1/267在未锁时写`state=1`并回S1/267 + S0/251；在已锁时作为客户端解锁切换，单机直接写`state=0,unlock_at=0`并回S1/268（`01/list U8/slot U16/U32剩余0秒`）+ S0/251状态0，不进入72小时计时。C1/705仍是list0位置锁设置`sort_lock=1`，回S1/705。C1/706是list0位置锁解除`sort_lock=0`，请求与705同为8B，回S1/706 `01/list U8/slot U16/零`，无额外S0；依据是2026-12-23用户帧记录和客户端S1/706读取函数（清除物品对象上的位置锁标志），解除后的客户端画面待用户验收。S0/251实际是U16数量的批次：`count / (U8 list,U16 slot,U8 state[,U32秒（state=2）])*`，已观测单行`0100001300010000`正是count1/list0/slot19/state1再补两字节零；本服读取成品服同布局并支持一次同步全部装备锁。装备锁与位置锁允许普通背包/穿戴移动，`native_item_protection`随实例UID迁移槽位。登录 TownReady、背包整理和手动移动后，服务端重发 N251 同步装备锁，再按普通背包内的当前格逐一发送 S1/705 同步位置锁。该同步只读取已提交的锁状态。未解锁的旧原生行按槽位/模板/品质/耐久兼容读取；`state=2`不写入。原生存储仅存在于`players.sqlite3`；非法目标、非法槽、空槽、重复C705及旧owner不写不发成功ACK。新增解锁切换依据是用户帧记录（同一C267重复发送）与匹配客户端S1/268消费者，客户端新画面待用户验收。
