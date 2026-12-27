# 时装、宠物与宠物装备（第 1/3 篇）

> 返回索引：[SpecialAssets.md](SpecialAssets.md)

## 徽章合成256

`LocalEmblemCompoundModule/Executor/Catalog`接入原生徽章合成。当前支持同grade、不同颜色或相同堆叠的材料：从`etc/emblemcompound_chn.etc`的`emblem compound info`读取grade、最大数量及2～最大数量的booster。当前PVF的grade1/2/3支持2～5个，grade4/7支持2个；混合grade的`emblem compound upper rate`尚未解释，明确拒绝且不扣材料。

递归读取原始booster抽取次数、候选权重、数量及职业/等级/转职条件，不另写奖励概率。普通叶为徽章，CHN同品级结果还包含材料类“劣化的徽章碎片”，两者一并授予；中间booster不入背包。没有已核实费用声明，当前合成不改金币或点券。资源准备在owner/writer外完成，目录有32768节点/来源上限，图深度8、单次4096步及32种结果上限；抽取使用冻结seed和时刻，写入前复验相同结果。

仅接受存活且已就绪的城镇角色。来源必须为普通徽章背包内的真实模板及槽，完整资源字段和摘要一致、未锁、未过期，重复槽总数不超过实际数量。材料扣除与全部产物、完整实例和角色/账号版本在原有SQLite prepared事务一次保存；容量、重量、资源和持久身份校验失败均不扣材料。普通与礼盒取得物品只保留各自创建策略标志，其他资源字段仍严格核对。未知COMMIT保留原因并退休owner，重连读取事实；提交后发送失败不重抽或再次扣除。

原生回复和通知顺序见[协议](../Protocol-01.md#徽章合成256)。自动验证覆盖独立字节、同叠聚合、非法/不足/锁定材料、同编号产物、计划篡改、SQLite回滚与冷重连、真实TCP及即时重放、COMMIT前后故障；full只读当前PVF核对华丽五材料与白金两材料奖励链及碎片。未逐项观察的UI/动画仍由用户验收；不修改客户端、启动器或PVF。

合成奖励可进入345～360高位徽章格，普通库存共用投影按完整模板的徽章类别设置既有Emblem标记，不再只依赖旧编号白名单；该标记不新增线上字段、不迁移存档，非徽章及越界仍拒绝。真实TCP覆盖合成后奖励进入345格，并继续收取重复请求，确认已提交奖励和连接保持。用户已确认本地候选的游戏内徽章合成测试通过；不扩大到混合品质或全部素材组合。

本模块移植 Serve100 `fd59e68` 已有的普通容器交换、穿戴、卸下与重新加载。实现落在现有五层：[完整 Game 模型](../../Server/src/Serve100.Game/LocalSpecialAssets.cs)、[移动规则](../../Server/src/Serve100.Game/LocalSpecialAssets.Moves.cs)、[会话执行器](../../Server/src/Serve100.Game/LocalSpecialAssetsExecutor.cs)、[显式模板预热](../../Server/src/Serve100.Infrastructure/Resources/LocalPvfSpecialTemplates.cs)、[专用协议](../../Server/src/Serve100.Protocol/LocalSpecialAssetsPackets.cs)和 [Host](../../Server/src/Serve100.Host/LocalSpecialAssetsModule.cs)。没有第二套 owner、独立库或 handler 自行写库。

## 完整身份与共同事务

`LocalCharacter.Gameplay.SpecialAssets` 是同一个角色不可变档案的一部分，每件保存独立实例 GUID、独立 detail GUID、冻结模板及资源 hash、完整属性、完整153B核心和对应专用 detail。时装 detail 保存 socket 字节、color 字节和 option；宠物保存非零原生32bit serial、名称、等级、经验、饱食度及微量累计、mode/evolution/progress/tail；宠物装备 detail 保存原生颜色端点。存量核心尾34B继续持久保留，只在已证实的库存兼容 hook 上投影前119B。未知类别/detail不借普通核心兜底。

宠物 GUID、detail GUID与客户端 native serial 是三种不同身份。schema6 的 `local_asset_sequences` 在同一外层 SQLite 事务内维护 `pet_serial`；只有新 pending pet 的serial0会分配，既有 serial 永远保留，不用 hashGuid 代替永久身份。所有实例/detail GUID也在该事务内分配；失败连同序列、钱包、完整档案与普通库存一起回滚。存储统一核对各角色及普通资产表的身份，拒绝重复 GUID、detail GUID和宠物 serial。

`LocalSpecialAssetsRules.PlanGrant` 是共用实际写入入口的纯规划部分，返回 pending 完整档案，随后调用已有 `PrepareGameplayChangeAsync`。普通新建采用源 `CharacterService.Mailbox.cs` 已有的基础状态：时装空socket/color、option0；宠物level1/exp0/satiety100及完整空演化状态；宠物装备精确颜色。商城永久装扮和宠物蛋购买复用此规划与共同事务，具体资格及协议见[商城](Commerce.md)；业务来源仍须把费用、资格及业务receipt放入同一事务。礼盒新建时装的初始孔由冻结模板的InitialAvatarSocketCount/Type及可选InitialAvatarSocketLayout提供，最多五孔，支持已确认的A/B/C/D/S/M孔及混合布局；新建detail须完全匹配该布局，不允许任意注入孔或徽章。旧模板新增字段缺省为0或null，已有实例detail不被重算。未知raw、借用外观、未声明期限、锁、强化、锻造、增幅或独立附魔仍拒绝，不能仅凭itemId构造特殊实例。

`LocalPvfGiftSpecialResources` 在资源准备阶段冻结时装型号、合法属性表、初始孔、宠物名称及宠物装备颜色；`LocalGiftSpecialRewards` 仅在规划阶段创建完整153B core和专用detail。纯时装选择盒可要求完整类别或正数个候选，不依赖九件套数量或模板ID白名单。绝对期限、已解析为秒的相对期限和已确认的UTC+8 06:00每日/每周删除界在同一次规划中取最早值，冻结到typed ExpiresAt与core56，提交和重连不重新计算。Gift资源的sealing/sealing trade分别保留原生attach3/4；本服明确的新获取政策以InitialSealed创建Binding/Core13为1、Core89为0，不据此声称已观察到原服发放行为，旧商城模板缺省false不改变。PVF原始ResourcePeriod另行保留为有符号值，单位及起点未核实且没有已验证秒数时拒绝创建，不能把限时实例默认为永久。资源目录只准备显式根，最多32768个来源，缓存由该资源owner持有并按其生命周期释放，无后台任务。

普通移动只修改 `Location/Slot`，原实例 GUID、detail GUID、属性、完整 core153 和全部 detail 守恒。下述克隆穿戴通过独立完整移动证明，仅额外改变入槽克隆实例的外观 option。读库与预提交都核对 owner、epoch、selected character、revision、完整旧档案和普通钱包/库存。COMMIT成功后一次发布 actual account/assets，已知回滚返回失败；未知提交保持原异常并结束原 owner，由重连恢复真实事实。零变化不申请写事务。同连接 ImmediateReplay 仅识别完全相同请求及未变化的角色/账号 post-commit revision；重连和新序号不被当作永久去重身份。

## 容器与本版协议

| 类别 | 背包 | 原生穿戴槽 | 已迁移详情 |
| --- | --- | --- | --- |
| 时装 | list1，0..(119+AvatarExpansion)，额外格数0..360且为8的倍数 | list3或17，0..11；aura-skin为11 | socket<=30B、color<=4B、optionU32 |
| 宠物 | list7，0..159 | list3，26；已解锁幻化33 | 独立serial及全部宠物状态，专用actor endpoint |
| 宠物装备 | list7，160..215 | list3，红27/蓝28/绿29 | 颜色、完整属性和core153 |

容器范围按匹配AF044客户端重新核对：03A805E0..03A805F8构造list7共272槽；0398C45F/0396C109将宠物页绑定vtable07F89330，其+58→0396D7B0明确返回宠物160格、装备与消耗品各56格；03B22409/03B224D9/03B224F4和04A89F6C/04A8A111证明各分区起点为0、160、216。旧来源的100..139/140..188不适用于本版。schema16只将旧宠物装备140..188平移到160..208，保留宠物原100..139位置及全部UID/detail/core；已升级档案不重复移动。宠物消耗品216..271另属普通道具使用接入，不与宠物装备混放。

移动流程复用旧 `InventoryMoves.cs:MoveItems` 的守恒合同。已有实例的 bag交换、两种穿脱方向、空包格先行的卸下请求和 FFFF 自动选空槽均支持；独立实例 count只能0/1。交叉类别、错误颜色/类型、缺失来源、过期/持久锁、满包和未知endpoint在变更前拒绝。请求内只用已保存冻结事实，不解析 PVF；`LocalPvfSpecialTemplates.Prepare(ids)` 仅在启动对明确ID预热，不枚举整库资源。

源 `ClientRequests.MoveItemspace` 消费完整28B C2S19；原生4A类移动写入使用FFFFFFFF actor sentinel。当前复用已有 op19完整解析与11B成功ACK、已证实的9B失败envelope（33B21E0、3A4201E/33B397A/33B3B0B），没有复制旧source四字节简化失败包。城镇移动成功后按源 `GameHandler.MoveItemspace` 顺序发送 ACK19、普通完整库存13和 actorMode1，然后相关特殊 bag13、worn14、pet105与Mode0刷新。光环槽 9 和幻化槽 11 直接互换时，两端均为穿戴栏（3 或 17），成功与原请求重放仍同步装扮背包、装扮穿戴和 Mode0。

原生 153 字节模式由完整 Mode1 和换装 ACK19 建立光环、武器装扮及光环幻化。成品服 20261219-011113 第 95、100 帧在 Mode0/1 中携带光环 401590137，第 102 帧的 N14 未重写装扮槽。本服整体同步时的装扮 N14 只更新 0 至 8 共 9 行，防止重新写入光环或清空幻化槽覆盖已有外观。单独镶嵌徽章没有 Mode1，仍用 N14 更新光环孔位。兼容模式的 N14 保留全部 12 行。

时装 list1 的库存行不能只有119B：`ScenePackets.Inventory` 注释的3402625/3402647无条件读socket/color RawBlock，3402661再读optionU32。穿戴 NOTI14 在有物品的avatar行后也写这三段，空行以templateFFFFFFFF显式清旧槽，来源 `AvatarPackets/NativeEquipmentFields.AvatarUpdate`；5692700/5692730的容量为30/4。宠物装备的14写三条27..29完整119B视图与空标记，原生3761B30/3AB477B/3CB4D02直接按PVF颜色type索引actor；不套旧slot偏移。

### 穿戴宠物附魔

原生 N13 宠物栏和 N14 穿戴栏在物品行 +14..17 写卡片 ID、+18 写升级数。后到的 N2 Mode1/3 会重建穿戴实例，`LocalEquipmentPackets.NativeActorCore` 将这五字节映射到角色行 +22..26。槽 26 和 33 分别读取自身的核心，宠物行保持 107 字节，剩余秒数在 +30，绝对到期时间在 +35。时装不参与映射。C272 仍只对宠物栏及穿戴槽 26 开放宠物附魔。

### 副本内穿脱

C19 的穿戴、脱下和占用槽交换与普通装备共用副本资格。需当前角色存活、房间已加载且与副本定义一致，回城恢复、死亡、演出层和加载中均拒绝。未清怪也能换装。时装包含装扮栏 17、光环及幻化，宠物包含 26、33 和宠物装备 27～29。纯背包整理和仓库操作不随穿脱开放。空背包格在请求前端或后端时均按实际落位回复。槽位、克隆外观、职业等级、锁、期限、容量和原实例校验沿用同一移动规划与事务。

副本成功或即时重放先回 ACK19。原生光环、武器装扮和光环幻化由确认包直接完成交换。其他时装随后发送 N13 列表 1 和 N14 装扮，宠物发送 N13 列表 7、N105 和 N14 宠物，宠物装备发送 N13 列表 7 和 N14 宠物装备。已占用的宠物槽若被报为空，拒绝交换并按副本顺序恢复宠物数据。以上路径不发送城镇外观或重建角色，城镇换装保留原有通知顺序。

### 装扮剩余期限

匹配 AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E 客户端的装扮 Core+6 是有符号剩余秒，不能复用装备品质值。038EEBB5 读取该字段，经03AEA0C9保存到装扮对象+1258；虚表+1C8→03ACAD80以非零判断是否有期限，+3A8→03ABC830按本地已过秒数倒计时并有符号钳制到0。UI的04B1B217按该期限标记决定是否显示，03ABC6A0在剩余0时选择“已超过使用期限”，否则按整小时/24+1显示天数。因此482811653会显示5589天，不能通过调整持久化到期时间掩盖错误字段。

Host对永久实例（ExpiresAt为空）投影0，对有效限时实例投影`ExpiresAt - 当前Unix秒`。已到期但仍保留的实例投影-1，使原生非零期限判断与剩余0分支保留“已到期”语义；-1是本服选用的兼容投影值，不声称原服采用特定哨兵。N13背包、N14穿戴和N2 Mode1/3 Actor行都使用同一投影。Actor行第二U32由033EDD48读取，经033EE334写回Core+6再交038EE5B0，含义相同。永久0不与宠物的永久-1混用。

仅发送视图覆盖此字段；存档QualitySeed、Core153、Core56绝对期限、UID及装扮详情保持原值。重登、移动和穿戴从原期限重新计算剩余秒，不延长期限，不更改PVF；普通装备及宠物装备继续发送品质值，宠物保留独立serial和期限协议。

宠物105由独立33F6E90读取serial、satiety、mode、exp、可选evolution/progress、level、GB18030 name和tail。宠物 serial 在库存核心 +6、Actor 行 +5，库存核心 +0x16 和 Actor 放大字段后的额外四字节是剩余秒数，详见[宠物穿戴创建与刷新](SpecialAssets-02.md#宠物穿戴创建与刷新)。宠物独立验证，不套用普通装备quality范围；其余有界Actor行字段沿保存的核心投影。本版重新核对后，0374B1C0的专用Raw8实际是名称装饰卡 `{template,absolute expiry}`，不再写入宠物serial；宠物level仍位于其独立尾字段；Mode0的3749D90读取town显示模板、名称和alive。actorMode1另写两个实际已学技能树（U8 count + U16 id/U8 level）；快捷slot在独立NOTI19 protobuf，不能为Mode1自造12slot尾。

`Decorate(character,basicView)` 组合普通装备、特殊穿戴、宠物和技能。`BuildProjection` 构造特殊容器及穿戴通知。选角进城和穿脱刷新共用 [Mode0、Mode1](../../Server/src/Serve100.Protocol/LocalEntryPackets.cs) 和[装备行](../../Server/src/Serve100.Protocol/LocalEquipmentPackets.cs)。Mode1 和 Mode3 的包体预算各为 8192 字节，角色列表为 65536 字节，可容纳 100 个全装扮角色。装扮背包按每件核心行和最多 46 字节后缀计算上限，原生 480 格全部带满孔和染色时为 95525 字节。

### 37.9.13 原生 N2 装扮行

启用 `NativeGameCodec` 时按以下布局投影。偏移均从零开始，块由 U32 字节数和对应数据组成，空块也写长度。旧兼容模式的摘要、装备行和背包装扮后缀各有独立布局。

- Mode0 和选角列表 Mode2 共用外观行，发送槽 0～11 的时装和槽 12 的武器。无染色且无借用光环附加块时，每行 25 字节。依次写槽号、模板、染色块、外观标记、两个保留字节、借用模板、保留 U32、可选光环块、保留 U32 和 U8。Mode0 的角色尾部从最后一行结束处算起。当前无公会名和宠物名的布局中，变身类型和模板在偏移 71 和 72，标记在 94、102、108。
- Mode1 每行固定部分 103 字节。耐久后有两个保留字节，借用模板在偏移 14，后接保留 U32。槽 9 且借用模板非零时在偏移 22 插入光环附加块。时装在固定部分偏移 30 处依次插入徽章孔块和染色块，起点随前面的光环块顺延。无借用、无染色时，无孔行共 111 字节，带 30 字节孔数据的行共 141 字节。其他装备不插入这两个块。普通装备行（槽 12 以上）还要投影附魔、增幅与锻造：偏移 22..25 为附魔卡片 U32、26 为卡片升级数 U8、27 为增幅类型 U8、28..29 为增幅数值 U16、39 为锻造等级 U8，与库存核心 raw119[14..18]、[19..21]、[87] 同义；时装行保持这些位置为零。`0340A040` 在耐久后依次读取这些字段，成品服 20261219-011113、20261219-031623 批次的 Mode1 行与 N14 库存核心逐字段对应。

匹配客户端 `F8AAF5D94DEA0D2AFB33CDD48530683EDB156585042D2B1FC83393584432BE60` 的外观读取入口为 RVA `03766E60`，装备读取入口为 `0340A040`。[原生协议回归](../../Server/tests/Serve100.Tests/NativePaddedRequestTests.cs)覆盖多件连续穿戴、双 M 孔皮肤、武器装扮、染色、光环附加块、完整装备、两页技能、选角时连续角色边界及满装扮背包。

## 验证与边界

[SpecialAssetsTests](../../Server/tests/Serve100.Tests/SpecialAssetsTests.cs) 包含独立时装suffix、宠物serial105及artifact向量、实际两树Mode1向量、类型/锁/期限/满包/自动卸下/完整detail守恒、明确PVF subtype解析和普通pending materialization；装扮期限用固定时钟核对永久、7天、30天、剩余1秒、恰好到期和已过期在背包/穿戴/Actor中的字节及原档案不变。[SpecialAssetsIntegrationTests](../../Server/tests/Serve100.Tests/SpecialAssetsIntegrationTests.cs) 的2项用隔离真实文件SQLite与真实TCP：失败注入验证wallet/UID/detail/pet序列同事务回滚，保存已有socket/color/pet状态与core153未知尾字节后穿脱重启保全，28B请求成功/失败与完整必要包序，以及重连后完整投影。夹具只修改独立离线合成数据库，不碰玩家库和在线进程。

当前独立Release harness包含原Commerce8项和Special6项，实际14/14通过；受影响Host及依赖项目0warning/0error。完整真实PVF、统一候选BuildId与主任务恢复链验收由root串行执行，不把本检出结果冒充最终候选。原生/UI实际点击、动画、提示和外观显示为 **NOT_OBSERVED**；本模块未运行整库PVF或在线游戏验证。

未迁移的其他专用改造、商城未接入的特殊商品、特殊邮件附件及跨角色转移继续按各自模块的来源和完整detail约束拒绝，普通移动成功不表示这些功能或官方特殊属性效果已经实现。

## 克隆装扮穿戴外观

原生选角（N2 Mode2）开头为模式、区服、实际频道，角色数在 +7、+13 两处 U16。与城镇 Mode0 一样，区服和频道必须匹配 CHANNELINFO；客户端在读取外观开关时校验这两个字段，不匹配会跳过觉醒装扮等显示位，即使武器幻化仍能显示。每角色 68 字节尾部的 +36 为选角基础位 04 与账号显示选项的组合，+63 为角色配置中光环显示值（U16），+65 仍为收藏。C7 返回后客户端再发 C8 取得新列表，不重发整套登录推送。

选角按当前角色重新生成预览：0～7 槽有借用款式时把款式作为预览模板，12 槽有实际武器时优先显示已选武器幻化；取消幻化后显示原武器。9 槽仍按光环借用块写入。选角、城镇的外观摘要不含过期装扮，永久及尚有效的装扮照常显示。完整装备和库存保留真实模板与期限。

八个普通装扮部位的C19穿戴，经PVF `item category` 的完整 `clear avatar` token识别克隆类别，普通／稀有／神器使用同一规则，不按名称或固定编号判断。入槽时复制事务前同部位装扮的模板；原穿戴件也是克隆时复制其已保存的实际外观option，空槽或未带外观的克隆来源得到0。克隆物品卸到背包保留该字段，下次入槽按当时同部位重新选择；背包内交换不复制外观。复制不消耗原款式物品、不复制属性、能力、徽章、染色或UID，不使克隆装扮获得原款式的套装特效资格。

Host在owner队列外只准备本次两个端点及其option引用，最多4个模板；资源目录最多32768项，随DI owner释放，无后台工作。Game核对完整实例冻结hash、原生部位和引用款式资源，沿原移动规则保留职业、等级、锁、期限和容量拒绝。`PrepareAvatarCloneMoveAsync`在现有SQLite外层事务重验完整计划后，才允许该次移动的精确option变化；普通通用保存仍不能任意改写外观、detail、资产或角色事实。已知回滚不移动或修改外观，未知COMMIT退休原owner并从实际持久事实恢复；发送失败不撤销或重跑已提交复制。

N13／N14沿用原有avatar suffix的optionU32；角色Mode0／1／3把同一option投影到既有借用模板字段，其他核心字节保留。无数据库schema升级，不修改DNF.exe、启动器或PVF。`AvatarCloneMoveTests`核对三类、八部位、克隆间换装、空槽、完整身份守恒、独立字节、真实TCP、伪造证明、回滚、旧owner、即时重放、发送失败、未知提交与冷恢复。实际资源检查使用显式外部PVF。2026-10-25用户确认本次克隆装扮穿戴复制修复游戏内测试通过；未逐一记录的其他职业、全部款式及跨场景表现不扩大验收范围。

角色投影适配器必须显式把八个普通部位已保存的Avatar.Option映射到LinkedTemplateId，不能仅在背包detail中保留该值；否则复制和保存成功，城镇及完整角色刷新仍会收到0而失去复制外观。该映射与主线可见强化／增幅字段分别投影，保留后者规则；其他部位和未知Option最大值不冒充普通克隆外观。回归同时检查三类八部位的两个角色布局字段及真实TCP通知中的借用模板值。


## 装扮染色

`LocalAvatarDyeCatalog`预热商城、礼包奖励、已有库存及GM明确来源的染色剂与装扮目标；只读解析发生在会话命令和数据库writer之外。目录上限32768个明确ID，生命周期跟随资源服务，不轮询或后台写入。商城`avatar dye`九字段支持数量1、CERA价格、角标1/0且无未知限购/优惠条件的已证来源；取得与使用仍是独立事务。

礼盒依赖准备完成后，染色与宠物孵化预热同时纳入已解析的特殊奖励模板，包括嵌套礼盒中的宠物蛋和装扮；不以商城单卖或启动前已持有为条件。特殊奖励仍由独立资产owner发放，不混入普通物品模板目录，不扫描无关装备，也不放宽染色许可或宠物输出资格。后续明确准备新礼盒时再次调用预热入口，同样补齐其新增特殊产物。

`LocalAvatarDyeRules`核对普通背包来源、完整冻结模板、UID、数量、锁、期限及可用槽，目标必须是list1装扮实例、原资源摘要匹配、允许染色且无借用外观。品级使用PVF grade：染料grade1用于装扮grade1/2，grade2用于grade3，grade3通用；缺grade的stackable原生派生reset将默认值设为0，比较函数同样允许全部目标grade（仍须通过enable dye等条件）。当前完整来源是dye type1且dye info单一颜色0..47/权重1000；颜色0是洗色，要求已有第一层颜色。当前仅接第二颜色层为0的完整4B或初始空detail；未知第二层变换明确拒绝并保留原值。

颜色写入两个I16组成的Raw4，第一个为实际颜色编号，第二个为0。实例GUID、detail GUID、Core153、属性、孔和option全部保留。在同一prepared SQLite事务扣1个染料并保存新颜色，存储重新规划并校验仅该实例颜色和来源数量变化；失败整体回滚，未知COMMIT结束原owner，重连读实际结果。同owner、同完整请求及提交后角色/账号revision的即时重放不再次扣除。回复先ACK490更新原客户端对象，再发送普通背包13和装扮背包13。

依据为AF044客户端原生action55 `0498AEAD`、grade读取链`052CF124/052F4973→03AB3D79/03B0800A→02BF8640`、颜色选择`05328130`及预览`03883630`；具体wire见[Protocol](../Protocol-03.md#装扮染色490)。合成资源、独立SQLite和真实TCP回归在[AvatarDyeTests](../../Server/tests/Serve100.Tests/AvatarDyeTests.cs)。游戏内颜色、预览和提示由用户验收，NOT_OBSERVED。

## 装扮栏扩容与名称装饰卡

`AvatarExpansion`保存角色额外格数，原生容量为120+extra、每档8格、最高480格。N13/list1头U16直接传extra；移动、自动空槽、商城/礼盒/GM发放、染色及重连统一读取这份事实。schema15为旧缺失字段存档补extra96，保留旧210格权益并向上对齐原生216；这是本服旧档兼容政策，不伪造过去的购买记录。新角色extra0，购买45档严格按相邻阶段扣CERA。

名称装饰卡使用角色`NameTag`独立服务状态（模板、绝对到期秒、来源摘要），没有背包实例或detail。N2 Mode0/1/3原生专尾均为两个U32：模板和绝对到期秒；slot30专属消费者安装或替换显示，零模板移除。其位置不再混用宠物模板及serial，宠物105和城镇显示仍按各自消费者投影。按匹配PVF的同款延期、异款覆盖说明，本服用max(购买时刻,同款有效到期)+购买天数计算；客户端只负责接受绝对期限，算式不冒充原服服务端反编译。过期投影为空，保存历史期限，重连不续期；来源包含的属性效果仍需单独验收。

本版42个名称装饰报价只接受单品即时购买，C64 行与普通商品一致，接受 00/FF/00 和 00/FF/FF。天数和价格由 SKU 决定，仍拒绝装扮属性、装扮型号和混购。两种型号都做了测试输入，未采到玩家首购失败的原始报文。原生02C00AA1用`cmp byte [rdi],11h`拒绝visual类别17进入购物篮；即使普通商品排在首行，含名称装饰的多行请求也整单拒绝。成功共同保存期限和扣款后，按ACK64、钱包53、普通背包13、N2 Mode1及Mode0同步。资源、SQLite故障回滚、同款延期/异款替换、重放、冷重连与宠物字段隔离由`CashNameTagTests`和`CashNameTagIntegrationTests`验证，游戏UI仍为NOT_OBSERVED。
