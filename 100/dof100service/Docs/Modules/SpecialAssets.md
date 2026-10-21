# 时装、宠物与宠物装备

本模块移植 Serve100 `fd59e68` 已有的普通容器交换、穿戴、卸下与重新加载。实现落在现有五层：[完整 Game 模型](../../Server/src/Serve100.Game/LocalSpecialAssets.cs)、[移动规则](../../Server/src/Serve100.Game/LocalSpecialAssets.Moves.cs)、[会话执行器](../../Server/src/Serve100.Game/LocalSpecialAssetsExecutor.cs)、[显式模板预热](../../Server/src/Serve100.Infrastructure/Resources/LocalPvfSpecialTemplates.cs)、[专用协议](../../Server/src/Serve100.Protocol/LocalSpecialAssetsPackets.cs)和 [Host](../../Server/src/Serve100.Host/LocalSpecialAssetsModule.cs)。没有第二套 owner、独立库或 handler 自行写库。

## 完整身份与共同事务

`LocalCharacter.Gameplay.SpecialAssets` 是同一个角色不可变档案的一部分，每件保存独立实例 GUID、独立 detail GUID、冻结模板及资源 hash、完整属性、完整153B核心和对应专用 detail。时装 detail 保存 socket 字节、color 字节和 option；宠物保存非零原生32bit serial、名称、等级、经验、饱食度及微量累计、mode/evolution/progress/tail；宠物装备 detail 保存原生颜色端点。存量核心尾34B继续持久保留，只在已证实的库存兼容 hook 上投影前119B。未知类别/detail不借普通核心兜底。

宠物 GUID、detail GUID与客户端 native serial 是三种不同身份。schema6 的 `local_asset_sequences` 在同一外层 SQLite 事务内维护 `pet_serial`；只有新 pending pet 的serial0会分配，既有 serial 永远保留，不用 hashGuid 代替永久身份。所有实例/detail GUID也在该事务内分配；失败连同序列、钱包、完整档案与普通库存一起回滚。存储统一核对各角色及普通资产表的身份，拒绝重复 GUID、detail GUID和宠物 serial。

`LocalSpecialAssetsRules.PlanGrant` 是共用实际写入入口的纯规划部分，返回 pending 完整档案，随后调用已有 `PrepareGameplayChangeAsync`。普通新建采用源 `CharacterService.Mailbox.cs` 已有的基础状态：时装空socket/color、option0；宠物level1/exp0/satiety100及完整空演化状态；宠物装备精确颜色。商城永久装扮和宠物蛋购买复用此规划与共同事务，具体资格及协议见[商城](Commerce.md)；业务来源仍须把费用、资格及业务receipt放入同一事务。礼盒新建时装的初始孔由冻结模板的InitialAvatarSocketCount/Type及可选InitialAvatarSocketLayout提供，最多五孔，支持已确认的A/B/C/D/S/M孔及混合布局；新建detail须完全匹配该布局，不允许任意注入孔或徽章。旧模板新增字段缺省为0或null，已有实例detail不被重算。未知raw、借用外观、未声明期限、锁、强化、锻造、增幅或独立附魔仍拒绝，不能仅凭itemId构造特殊实例。

`LocalPvfGiftSpecialResources` 在资源准备阶段冻结时装型号、合法属性表、初始孔、宠物名称及宠物装备颜色；`LocalGiftSpecialRewards` 仅在规划阶段创建完整153B core和专用detail。纯时装选择盒可要求完整类别或正数个候选，不依赖九件套数量或模板ID白名单。绝对期限、已解析为秒的相对期限和已确认的UTC+8 06:00每日/每周删除界在同一次规划中取最早值，冻结到typed ExpiresAt与core56，提交和重连不重新计算。Gift资源的sealing/sealing trade分别保留原生attach3/4；本服明确的新获取政策以InitialSealed创建Binding/Core13为1、Core89为0，不据此声称已观察到原服发放行为，旧商城模板缺省false不改变。PVF原始ResourcePeriod另行保留为有符号值，单位及起点未核实且没有已验证秒数时拒绝创建，不能把限时实例默认为永久。资源目录只准备显式根，最多32768个来源，缓存由该资源owner持有并按其生命周期释放，无后台任务。

移动只修改 `Location/Slot`，原实例 GUID、detail GUID、属性、完整 core153 和全部 detail 守恒。读库与预提交都核对 owner、epoch、selected character、revision、完整旧档案和普通钱包/库存。COMMIT成功后一次发布 actual account/assets，已知回滚返回失败；未知提交保持原异常并结束原 owner，由重连恢复真实事实。零变化不申请写事务。同连接 ImmediateReplay 仅识别完全相同请求及未变化的角色/账号 post-commit revision；重连和新序号不被当作永久去重身份。

## 容器与本版协议

| 类别 | 背包 | 原生穿戴槽 | 已迁移详情 |
| --- | --- | --- | --- |
| 时装 | list1，0..(119+AvatarExpansion)，额外格数0..360且为8的倍数 | list3或17，0..11；aura-skin为11 | socket<=30B、color<=4B、optionU32 |
| 宠物 | list7，0..159 | list3，26 | 独立serial及全部宠物状态，专用actor endpoint |
| 宠物装备 | list7，160..215 | list3，红27/蓝28/绿29 | 颜色、完整属性和core153 |

容器范围按匹配AF044客户端重新核对：03A805E0..03A805F8构造list7共272槽；0398C45F/0396C109将宠物页绑定vtable07F89330，其+58→0396D7B0明确返回宠物160格、装备与消耗品各56格；03B22409/03B224D9/03B224F4和04A89F6C/04A8A111证明各分区起点为0、160、216。旧来源的100..139/140..188不适用于本版。schema16只将旧宠物装备140..188平移到160..208，保留宠物原100..139位置及全部UID/detail/core；已升级档案不重复移动。宠物消耗品216..271另属普通道具使用接入，不与宠物装备混放。

移动流程复用旧 `InventoryMoves.cs:MoveItems` 的守恒合同。已有实例的 bag交换、两种穿脱方向、空包格先行的卸下请求和 FFFF 自动选空槽均支持；独立实例 count只能0/1。交叉类别、错误颜色/类型、缺失来源、过期/持久锁、满包和未知endpoint在变更前拒绝。请求内只用已保存冻结事实，不解析 PVF；`LocalPvfSpecialTemplates.Prepare(ids)` 仅在启动对明确ID预热，不枚举整库资源。

源 `ClientRequests.MoveItemspace` 消费完整28B C2S19；原生4A类移动写入使用FFFFFFFF actor sentinel。当前复用已有 op19完整解析与11B成功ACK、已证实的9B失败envelope（33B21E0、3A4201E/33B397A/33B3B0B），没有复制旧source四字节简化失败包。移动成功后按源 `GameHandler.MoveItemspace` 顺序发送 ACK19、普通完整库存13和 actorMode1，然后相关特殊 bag13、worn14、pet105与Mode0刷新。

时装 list1 的库存行不能只有119B：`ScenePackets.Inventory` 注释的3402625/3402647无条件读socket/color RawBlock，3402661再读optionU32。穿戴 NOTI14 在有物品的avatar行后也写这三段，空行以templateFFFFFFFF显式清旧槽，来源 `AvatarPackets/NativeEquipmentFields.AvatarUpdate`；5692700/5692730的容量为30/4。宠物装备的14写三条27..29完整119B视图与空标记，原生3761B30/3AB477B/3CB4D02直接按PVF颜色type索引actor；不套旧slot偏移。

### 装扮剩余期限

匹配 AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E 客户端的装扮 Core+6 是有符号剩余秒，不能复用装备品质值。038EEBB5 读取该字段，经03AEA0C9保存到装扮对象+1258；虚表+1C8→03ACAD80以非零判断是否有期限，+3A8→03ABC830按本地已过秒数倒计时并有符号钳制到0。UI的04B1B217按该期限标记决定是否显示，03ABC6A0在剩余0时选择“已超过使用期限”，否则按整小时/24+1显示天数。因此482811653会显示5589天，不能通过调整持久化到期时间掩盖错误字段。

Host对永久实例（ExpiresAt为空）投影0，对有效限时实例投影`ExpiresAt - 当前Unix秒`。已到期但仍保留的实例投影-1，使原生非零期限判断与剩余0分支保留“已到期”语义；-1是本服选用的兼容投影值，不声称原服采用特定哨兵。N13背包、N14穿戴和N2 Mode1/3 Actor行都使用同一投影。Actor行第二U32由033EDD48读取，经033EE334写回Core+6再交038EE5B0，含义相同。永久0不与宠物的永久-1混用。

仅发送视图覆盖此字段；存档QualitySeed、Core153、Core56绝对期限、UID及装扮详情保持原值。重登、移动和穿戴从原期限重新计算剩余秒，不延长期限，不更改PVF；普通装备及宠物装备继续发送品质值，宠物保留独立serial和期限协议。

宠物105由独立33F6E90读取serial、satiety、mode、exp、可选evolution/progress、level、GB18030 name和tail。宠物serial的原生库存位置为核心offset0x16（038F3340），Actor Mode1完整/Mode3的slot26行在放大字段之后额外携带U32 serial（033EDEA5/033EDEBF）。宠物独立验证，不套用普通装备quality范围；其余有界Actor行字段沿保存的核心投影。本版重新核对后，0374B1C0的专用Raw8实际是名称装饰卡 `{template,absolute expiry}`，不再写入宠物serial；宠物level仍位于其独立尾字段；Mode0的3749D90读取town显示模板、名称和alive。actorMode1另写两个实际已学技能树（U8 count + U16 id/U8 level）；快捷slot在独立NOTI19 protobuf，不能为Mode1自造12slot尾。

`Decorate(character,basicView)` 纯组合普通worn、特殊worn、pet和实际skill，不会回调root View。`BuildProjection(character)` 一次构造特殊container/105/worn全部body，供原有Host恢复流程在发送前合并。公共Mode1/3预算已从旧256B扩大到8192B，Roster为32768B，容纳现有32穿戴行/255技能/32角色的有限字段；TCP已验证avatar+artifact多行不再提交后因writer预算断开。

## 验证与边界

[SpecialAssetsTests](../../Server/tests/Serve100.Tests/SpecialAssetsTests.cs) 包含独立时装suffix、宠物serial105及artifact向量、实际两树Mode1向量、类型/锁/期限/满包/自动卸下/完整detail守恒、明确PVF subtype解析和普通pending materialization；装扮期限用固定时钟核对永久、7天、30天、剩余1秒、恰好到期和已过期在背包/穿戴/Actor中的字节及原档案不变。[SpecialAssetsIntegrationTests](../../Server/tests/Serve100.Tests/SpecialAssetsIntegrationTests.cs) 的2项用隔离真实文件SQLite与真实TCP：失败注入验证wallet/UID/detail/pet序列同事务回滚，保存已有socket/color/pet状态与core153未知尾字节后穿脱重启保全，28B请求成功/失败与完整必要包序，以及重连后完整投影。夹具只修改独立离线合成数据库，不碰玩家库和在线进程。

当前独立Release harness包含原Commerce8项和Special6项，实际14/14通过；受影响Host及依赖项目0warning/0error。完整真实PVF、统一候选BuildId与主任务恢复链验收由root串行执行，不把本检出结果冒充最终候选。原生/UI实际点击、动画、提示和外观显示为 **NOT_OBSERVED**；本模块未运行整库PVF或在线游戏验证。

未迁移宠物喂养、改名、进化、计时消耗、专用改造、avatar借用/clone外观、商城未接入的其他特殊商品、特殊邮件附件及跨角色转移。不存在可靠来源/消费者/完整detail的操作继续拒绝，普通移动成功不表示这些功能或官方特殊属性效果已经实现。


## 装扮染色

`LocalAvatarDyeCatalog`预热商城、礼包奖励、已有库存及GM明确来源的染色剂与装扮目标；只读解析发生在会话命令和数据库writer之外。目录上限32768个明确ID，生命周期跟随资源服务，不轮询或后台写入。商城`avatar dye`九字段支持数量1、CERA价格、角标1/0且无未知限购/优惠条件的已证来源；取得与使用仍是独立事务。

礼盒依赖准备完成后，染色与宠物孵化预热同时纳入已解析的特殊奖励模板，包括嵌套礼盒中的宠物蛋和装扮；不以商城单卖或启动前已持有为条件。特殊奖励仍由独立资产owner发放，不混入普通物品模板目录，不扫描无关装备，也不放宽染色许可或宠物输出资格。后续明确准备新礼盒时再次调用预热入口，同样补齐其新增特殊产物。

`LocalAvatarDyeRules`核对普通背包来源、完整冻结模板、UID、数量、锁、期限及可用槽，目标必须是list1装扮实例、原资源摘要匹配、允许染色且无借用外观。品级使用PVF grade：染料grade1用于装扮grade1/2，grade2用于grade3，grade3通用；缺grade的stackable原生派生reset将默认值设为0，比较函数同样允许全部目标grade（仍须通过enable dye等条件）。当前完整来源是dye type1且dye info单一颜色0..47/权重1000；颜色0是洗色，要求已有第一层颜色。当前仅接第二颜色层为0的完整4B或初始空detail；未知第二层变换明确拒绝并保留原值。

颜色写入两个I16组成的Raw4，第一个为实际颜色编号，第二个为0。实例GUID、detail GUID、Core153、属性、孔和option全部保留。在同一prepared SQLite事务扣1个染料并保存新颜色，存储重新规划并校验仅该实例颜色和来源数量变化；失败整体回滚，未知COMMIT结束原owner，重连读实际结果。同owner、同完整请求及提交后角色/账号revision的即时重放不再次扣除。回复先ACK490更新原客户端对象，再发送普通背包13和装扮背包13。

依据为AF044客户端原生action55 `0498AEAD`、grade读取链`052CF124/052F4973→03AB3D79/03B0800A→02BF8640`、颜色选择`05328130`及预览`03883630`；具体wire见[Protocol](../Protocol.md#装扮染色490)。合成资源、独立SQLite和真实TCP回归在[AvatarDyeTests](../../Server/tests/Serve100.Tests/AvatarDyeTests.cs)。游戏内颜色、预览和提示由用户验收，NOT_OBSERVED。

## 装扮栏扩容与名称装饰卡

`AvatarExpansion`保存角色额外格数，原生容量为120+extra、每档8格、最高480格。N13/list1头U16直接传extra；移动、自动空槽、商城/礼盒/GM发放、染色及重连统一读取这份事实。schema15为旧缺失字段存档补extra96，保留旧210格权益并向上对齐原生216；这是本服旧档兼容政策，不伪造过去的购买记录。新角色extra0，购买45档严格按相邻阶段扣CERA。

名称装饰卡使用角色`NameTag`独立服务状态（模板、绝对到期秒、来源摘要），没有背包实例或detail。N2 Mode0/1/3原生专尾均为两个U32：模板和绝对到期秒；slot30专属消费者安装或替换显示，零模板移除。其位置不再混用宠物模板及serial，宠物105和城镇显示仍按各自消费者投影。按匹配PVF的同款延期、异款覆盖说明，本服用max(购买时刻,同款有效到期)+购买天数计算；客户端只负责接受绝对期限，算式不冒充原服服务端反编译。过期投影为空，保存历史期限，重连不续期；来源包含的属性效果仍需单独验收。

本版42个名称装饰报价只接受单品即时购买，C64行选择为0/FF/FF。原生02C00AA1用`cmp byte [rdi],11h`拒绝visual类别17进入购物篮；即使普通商品排在首行，含名称装饰的多行请求也整单拒绝。成功共同保存期限和扣款后，按ACK64、钱包53、普通背包13、N2 Mode1及Mode0同步。资源、SQLite故障回滚、同款延期/异款替换、重放、冷重连与宠物字段隔离由`CashNameTagTests`和`CashNameTagIntegrationTests`验证，游戏UI仍为NOT_OBSERVED。

## 宠物蛋孵化102

`LocalPetHatchCatalog`在启动时从商城宠物蛋、礼盒与已有库存的明确根预热，只接同PVF中subtype1→`output index`→subtype0的永久宠物。不能以ID加1、名称包含“蛋”或购买成功推断输出；暂不接未知期限蛋。商城63022→63023、100330837→100330838均已核对。

`LocalPetHatchExecutor`使用现有角色owner与专用`PreparePetHatchAsync`，同事务重验完整资源摘要、来源位置、锁、期限、角色资格及原版本。明确的本服持久化政策是在原槽原实例上转换模板并采用目标资源的初始非封装binding及名称；保留UID、detail UID、native serial、等级/经验/饱食/演化状态和核心未参与字节，不新增宠物或扣其他道具。该内部身份政策不冒充原服源码。通用移动/发放校验不放宽；专用计划精确重建后才允许模板变更。

成功提交后ACK102解除原生pending，再以完整N13/list7和N105恢复权威状态。失败和重复回包不会执行第二次孵化，未知COMMIT继续由原owner退出并在重连读回事实。`PetHatchTests`与`SpecialAssetsIntegrationTests.Hatch`覆盖实际PVF映射、请求长度、锁/过期/hash/伪造计划拒绝、SQLite失败回滚、TCP包序、原身份保全、重放和冷重连。UI右键确认、孵化动画及穿戴效果仍需玩家验收；喂食、改名、胶囊效果不由此宣称完成。

### 宠物穿戴创建与刷新

实机反馈显示，单补NOTI14仍会空栏：宠物已经共同保存至list3/slot26，客户端却继续提交destination template0，完整实例检查拒绝换宠。存档实例和独立detail均保留，不能通过删除、补发或放宽目标检查掩盖。

匹配AF044客户端034185B2先取当前slot对象，034185BF遇空直接跳过NOTI14创建分支。因此完整Actor Mode1及Mode3包含slot26创建行。033EDC30在PVF装备type26时增加一个有符号I32剩余秒数字段（033EDEBF），033EE454复制到CreateData+0x28，033EE6FB创建对象，033EE873安装端点；033EECD8..033EED28清除完整快照中遗漏的槽。空条件宠物行60字节；普通装备接口仍拒绝slot26。绑定型Mode1保持既有语义。

宠物编号是核心offset6及Actor行offset5，进入CreateData+0，再由03AEA0C9复制到对象+1258，vt+340/03ABDB50返回该数据供0409CBA0关联105详情。**核心0x16与Actor行offset24不是编号**：038F3340读取核心0x16，03AEA491..03AEA52B将CreateData+28复制到对象+1308。03ABD1F0读取该值并扣除本地计时器毫秒/1000；03ABD070按剩余小时/天输出说明，耗尽时取dstr0xADCB。04B016F5调用03ACA850，在0/-1时省略该期限说明。当前永久宠物明确投影-1；有限期实例投影max(0,ExpiresAt-当前Unix秒)，不把绝对日期或编号当倒计时。原实例期限与core56不重写，PVF原本永久也不修改。先前把这两个位置称为serial的说明已纠正。

城镇Mode0的03749D90读取模板、名字和状态字节。旧TownDisplay持久字段默认false且没有请求处理者，不能作为所有宠物的隐藏开关；现在已穿戴且未到期的宠物传递实际模板和名字，卸下清空。没有修改玩家存档里的显示字段；隐藏设置的原生请求仍需独立接入。

REA6.5.0/Ghidra12.1.4的033EDC30与03ABD1F0结果结合原始字节及调用方核对；03ABD1F0切片包含分裂pdata后续代码，记录原地址与一致摘要。115us的N13 list3和其他期限offset不能复制：本版03A6EAD0对list3返回空容器。TCP覆盖首次穿戴、换宠、陈旧目标拒绝、卸下、冷重连Mode3及实例守恒；独立向量区分高位编号、永久-1、有限3600和耗尽0。静态与TCP验证不代替客户端UI验收。

## 宠物用品容器

饲料与宠物换名卡按原生 list7 的216～271格取得，不占普通消耗品格，也不与宠物或宠物装备格混用。商城取得、邮件领取、拆分合并、移动、库存投影与重新登录使用同一容器归属。旧存档通过schema17保留UID、数量、核心及未知JSON字段迁入；容量不足或验证失败整笔回滚。

本版原始字节依据：03A805E0分配272格，03B224F4用品起点216，0396D7B0用品容量56。PetConsumableTests覆盖完整56格、边界拒绝、资产守恒和迁移回滚；PetSupplyWireTests覆盖混合list7完整投影与原生C44来源回显。用户于2026-10-18确认本项游戏测试通过。

## 宠物封印胶囊购买

SKU102237按PVF报价和数量取得完整普通来源2683241，当前为9800点券/1个，放入消耗品背包。原客户端商品注明“每个帐号限购一次”，PVF末列70052是N68购买历史代码；仅为这个已核实来源接账号一次策略，不泛化其他非零代码。账号购买记录、扣款与物品发放同事务保存，失败不占次数；换角色、重登、跨周期及物品移走不重置。重登以N68追加已购代码，不混入N851周期限购。复用现有账号购买记录表，无数据库结构升级。

用户于2026-10-19确认本项购买修复实测通过。`CashPetCapsulePurchaseTests`覆盖PVF完整来源、价格、容量/余额拒绝、数据库回滚、重复请求、账号跨角色、冷重连及通知失败重试。胶囊封印使用流程不在本次购买修复范围。

## 装扮属性调整箱

C451校验实际来源槽及模板、装扮槽及模板、所选能力ID。可选能力由目标PVF显式表或共享ability case读取，并校验来源允许品级；相同属性、过期、锁定和非法能力均拒绝。扣除一份调整箱和修改装扮Core偏移11所表示的能力在同一次事务保存，保留染色、镶嵌和Option等无关数据。提交后按原生成功通知更新目标，重放不重复扣除，重登读同一结果。依据客户端RVA03AFE8D0及匹配PVF，验证入口AvatarAbilityChangeTests；不包含装扮预设或合成器功能。
