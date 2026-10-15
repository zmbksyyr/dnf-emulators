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
| 时装 | list1，0..209 | list3或17，0..11；aura-skin为11 | socket<=30B、color<=4B、optionU32 |
| 宠物 | list7，100..139 | list3，26 | 独立serial及全部宠物状态，专用actor endpoint |
| 宠物装备 | list7，140..188 | list3，红27/蓝28/绿29 | 颜色、完整属性和core153 |

源规则在 `CharacterService.Avatars.cs/PetMoves.cs/PetArtifacts.cs` 和 `InventoryMoves.cs:MoveItems`。已有实例的 bag交换、两种穿脱方向、空包格先行的卸下请求和 FFFF 自动选空槽均支持；独立实例 count只能0/1。交叉类别、错误颜色/类型、缺失来源、过期/持久锁、满包和未知endpoint在变更前拒绝。请求内只用已保存冻结事实，不解析 PVF；`LocalPvfSpecialTemplates.Prepare(ids)` 仅在启动对明确ID预热，不枚举整库资源。

源 `ClientRequests.MoveItemspace` 消费完整28B C2S19；原生4A类移动写入使用FFFFFFFF actor sentinel。当前复用已有 op19完整解析与11B成功ACK、已证实的9B失败envelope（33B21E0、3A4201E/33B397A/33B3B0B），没有复制旧source四字节简化失败包。移动成功后按源 `GameHandler.MoveItemspace` 顺序发送 ACK19、普通完整库存13和 actorMode1，然后相关特殊 bag13、worn14、pet105与Mode0刷新。

时装 list1 的库存行不能只有119B：`ScenePackets.Inventory` 注释的3402625/3402647无条件读socket/color RawBlock，3402661再读optionU32。穿戴 NOTI14 在有物品的avatar行后也写这三段，空行以templateFFFFFFFF显式清旧槽，来源 `AvatarPackets/NativeEquipmentFields.AvatarUpdate`；5692700/5692730的容量为30/4。宠物装备的14写三条27..29完整119B视图与空标记，原生3761B30/3AB477B/3CB4D02直接按PVF颜色type索引actor；不套旧slot偏移。

宠物105由独立33F6E90读取serial、satiety、mode、exp、可选evolution/progress、level、GB18030 name和tail。宠物serial也投影在其库存核心offset6。宠物不作为普通actor装备行：源 `CharacterPackets.Mode1` 的374B1C0读取专用Raw8 `{template,serial}`，尾部还带level；Mode0的3749D90读取town显示模板、名称和alive。actorMode1另写两个实际已学技能树（U8 count + U16 id/U8 level）；快捷slot在独立NOTI19 protobuf，不能为Mode1自造12slot尾。

`Decorate(character,basicView)` 纯组合普通worn、特殊worn、pet和实际skill，不会回调root View。`BuildProjection(character)` 一次构造特殊container/105/worn全部body，供原有Host恢复流程在发送前合并。公共Mode1/3预算已从旧256B扩大到8192B，Roster为32768B，容纳现有32穿戴行/255技能/32角色的有限字段；TCP已验证avatar+artifact多行不再提交后因writer预算断开。

## 验证与边界

[SpecialAssetsTests](../../Server/tests/Serve100.Tests/SpecialAssetsTests.cs) 的4项包含独立时装suffix、宠物serial105及artifact向量、实际两树Mode1向量、类型/锁/期限/满包/自动卸下/完整detail守恒、明确PVF subtype解析和普通pending materialization。[SpecialAssetsIntegrationTests](../../Server/tests/Serve100.Tests/SpecialAssetsIntegrationTests.cs) 的2项用隔离真实文件SQLite与真实TCP：失败注入验证wallet/UID/detail/pet序列同事务回滚，保存已有socket/color/pet状态与core153未知尾字节后穿脱重启保全，28B请求成功/失败与完整必要包序，以及重连后完整投影。夹具只修改独立离线合成数据库，不碰玩家库和在线进程。

当前独立Release harness包含原Commerce8项和Special6项，实际14/14通过；受影响Host及依赖项目0warning/0error。完整真实PVF、统一候选BuildId与主任务恢复链验收由root串行执行，不把本检出结果冒充最终候选。原生/UI实际点击、动画、提示和外观显示为 **NOT_OBSERVED**；本模块未运行整库PVF或在线游戏验证。

未迁移宠物喂养、改名、进化、计时消耗、专用改造、avatar借用/clone外观、商城未接入的其他特殊商品、宠物蛋孵化使用、特殊邮件附件及跨角色转移。不存在可靠来源/消费者/完整detail的操作继续拒绝，普通移动成功不表示这些功能或官方特殊属性效果已经实现。
