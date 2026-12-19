# 功能与验收状态

按具体用例登记；一个子功能完成不代表整个模块完成。2026-10-11匹配客户端实测已确认艾尔文防线→格兰入口→幽暗密林普通难度首房间，以及两把已保存武器的显示和物攻面板。对应原始帧与诊断材料保留在私有验收目录，源码包只保留当前行为和验证边界。

| 功能ID | 用例 | 代码入口 | 公共自动验证范围 | 当前候选客户端UI |
| --- | --- | --- | --- | --- |
| ADVENTURE | 账号概览、职业候选、登录代币、宝石兑换和佣兵招募 | LocalAdventureModule、LocalMercenaryCatalog，见[协议](Protocols/AdventureRaid.md) | 进城与查询一致、实际 PVF、扣费回滚、重连与重放 | NOT_OBSERVED，未接派遣或实物宝石库存 |
| RAID-LOBBY | 希洛克和奥兹玛准备区建团、队伍查询、退团 | LocalRaidModule、LocalRaid，见[协议](Protocols/AdventureRaid.md) | 四频道 TCP、等级、入口任务标记、商店查询、重复请求、拒绝开战及返回点保护 | NOT_OBSERVED，未接多人入团、战斗或结算 |
| EMBLEM-COMPOUND | 同品质徽章合成256，包含PVF配置的徽章和碎片奖励 | LocalEmblemCompound；[范围](Modules/SpecialAssets.md#徽章合成256) | 独立字节、SQLite回滚/冷重连、真实TCP/重放、未知COMMIT；full实际PVF | NOT_OBSERVED；混合品质未接入 |
| ENTRY-ACCOUNT | 本地账号与频道流程 | ChannelEntry/LocalEntry/LocalEntryModule | 合成资源、真实TCP与SQLite；按交付收据记录实际执行 | NOT_OBSERVED |
| ENTRY-CHARACTER | 名称、16个基础职业及资源支持的转职分支创建、列表、选择和退出 | LocalEntry/LocalEntryPackets | 条件拒绝、提交、回滚、断线和恢复；full逐职业/分支实际PVF建角、重新登录与进城 | NOT_OBSERVED |
| PARTY-LEAVE | 普通城镇自身退队、洞察未开始或已结束的单成员队伍退出及重新建队 | LocalPartyLeave/LocalPartyPackets；[范围](Modules/Entry.md#主动退出自身队伍) | 原生正文边界、真实TCP包序、重复/拒绝、持久lease及玩家存档不变 | NOT_OBSERVED；进行中的挑战须先结束，不包含多人或踢人 |
| TOWN-PRESENCE | 同频道同城镇区域多人互见、移动广播、切区/进副本隐藏与回城重入、断线/顶号清理 | LocalPartyWorld/LocalPartyWorldModule；[范围](Modules/Entry.md#城镇互见与普通组队) | 合成协议与状态机、真实UDP中继/探测端口、N9多人布局、既有单机零差异 | NOT_OBSERVED；真实双账号客户端画面与移动同步待验收 |
| PARTY-MULTI | 2–4人普通城镇组队：邀请/接受/拒绝、建队重放、踢人、转队长、退队、聊天、血蓝条、UDP中继与端点表 | LocalPartyWorld/LocalPartyWorldModule/LocalPartyUdp；[范围](Modules/Entry.md#城镇互见与普通组队) | PartyWorldTests协议/状态/顺序/中继；既有Oculus与原生填充24/24；真实外网TCP待验 | NOT_OBSERVED；共享副本、查看装备、公会、重连保留队伍未接入；多人C15/C16拒绝 |
| ENTRY-DUEL-PREFLIGHT | 决斗场195选择、自由13/排位8独立频道、自动选角与大厅投影 | LocalEntry/LocalChannelCatalog/LocalDuelEntryPackets；[范围](Modules/Entry.md#决斗场选择入口) | 独立字节、真实TCP往返/重复/拒绝、旧owner、独立端点和存档位置不变 | NOT_OBSERVED；不包含匹配、对战和结算 |
| SOCIAL-GUILD-ENTRY | 社交窗口、添加好友、队伍搜索与公会宣传栏入口请求 | LocalSocialPackets/LocalSocialModule；[协议](Protocols/Entry.md#社交与公会窗口入口) | 成品服同形 C2S 解析；公会 1445/1446/365 回包与 0/308 空状态 | NOT_OBSERVED；好友/组队列表仍无成品服成功样本，公会业务未接入 |
| ENTRY-AI-ARCADE | AI按钮、三档单人原生AI建房/回合/重试/退出 | LocalArcadeModule/LocalArcadeExecutor/LocalArcadeCatalog；[范围](Modules/Entry.md#单人ai决斗) | 独立字节、三档TCP、拒绝/重复/旧owner、资源解析及存档零写入 | NOT_OBSERVED；客户端委托战斗，无永久消耗和奖励，不包含玩家匹配 |
| ENTRY-DUEL-PRACTICE | 自由/排位主大厅决斗练习、退出及重入 | LocalArcadeExecutor；[范围](Modules/Entry.md#决斗练习) | 两频道真实TCP、完整mode6房间与退出包序、重复/拒绝、任务资格隔离及存档零写入 | NOT_OBSERVED；原生本地练习，无奖励，不要求训练任务 |
| TOWN-38 | 38/0↔38/1、38/0↔38/2、38/0↔38/3↔39/0、任务资格与返回点恢复 | LocalTownRoutes/LocalEntry/Town测试 | 动态回环TCP、原生36拒绝保活、完成态资格、共享状态和事务 | 38/0→38/2已实测；新增桥/贝尔玛尔路线及拒绝画面NOT_OBSERVED，由用户验收 |
| TOWN-SERIA-WARP | 赛丽亚传送阵八选项、比拉谢尔号舰长返回旅馆、五陵117/1返回与重连 | LocalTownRoutes/LocalEntry；[规则](Modules/Town.md#赛丽亚房间传送阵) | 独立原生36字节、XUI等级/任务和矩形、SQLite与真实TCP、重复拒绝与恢复 | 用户确认比拉谢尔号入场及舰长返回旅馆；其余目的地待验 |
| TOWN-DOCK-BOARD | 码头地图与比拉谢尔号控制板的资源目的地城镇切换 | LocalTownRoutes/LocalEntry；[规则](Modules/Town.md#码头地图与比拉谢尔号控制板) | 实际36请求、资源阶段和任务、错误落点拒绝、SQLite真实TCP重复与重连 | 客户端修复后待验；特殊频道切换及对应玩法另行验收 |
| TOWN-WEST-COAST | 39/0↔40/0、西海岸全声明区域资格与40/3↔40/7、共用房间和完整返回点 | LocalTownRoutes/TownRouteCatalog/LocalEntry；[规则与边界](Modules/Town.md#西海岸道路与共用房间) | PVF目录、真实TCP和SQLite、重复拒绝保活及重连 | NOT_OBSERVED；3160→3161任务资格保留，选图仍独立验收 |
| TOWN-CATALOG | 全town索引/base/phase图的普通与动画道路、AND/OR/关闭条件和匹配房间入口 | TownRouteCatalog；[缺口与事件边界](Modules/Town.md#剧情地图特殊入口与具体缺口) | 92town/462area盘点、457可读base、601probe、全目录规则及实际PVF与代表TCP | NOT_OBSERVED；缺图、off/in-progress、频道模式、事件差异及其他传送类型明确保留，不能报告全部传送完成 |
| DUNGEON-GRAN-ENTRY | 格兰普通选图、入图和首房间加载 | LocalDungeon/LocalDungeonCatalog/LocalDungeonFlow | 独立字节、真实TCP、实际PVF、重复请求、旧owner、断线与正常重启 | 幽暗密林普通难度首房间ACCEPTED；其他副本UI未验收 |
| EQUIPMENT-WEAPON-PROJECTION | 已保存普通武器的读取、外观与穿戴投影 | LocalEquippedWeapon/LocalEntry存储/LocalEntryPackets | 独立字节、升级/回滚/约束、城镇与副本TCP、替换owner和重启 | 生锈的武士刀、屠戮之刃的穿戴及物攻面板已观察；背包、在线穿脱及全部特殊效果未验收 |
| ASSET-WEAPON-MOVE | 已保存普通武器包格9..64↔穿戴槽12，穿脱、交换与恢复 | LocalAssets/LocalAssetsPackets/LocalAssetsModule；[合同](Modules/Assets.md) | 独立请求/成功/拒绝字节、实例和opaque守恒、SQLite回滚、真实TCP、取消/未知COMMIT/发送失败和重启；实际执行见候选收据 | NOT_OBSERVED，原有武器显示观察不能代替在线穿脱验收 |
| GAMEPLAY-ASSETS | 普通装备、完整背包、钱包与个人/账号仓库 | LocalAssets/LocalItemAssets；[合同](Modules/Assets.md) | 完整实例守恒、材料化、共同事务及恢复 | NOT_OBSERVED |
| INVENTORY-SORT | 城镇普通背包当前分类按槽位压紧（C20参数0） | LocalInventorySort；[范围](Modules/Assets.md#普通背包排列) | 完整实例/锁/快捷栏保护、SQLite回滚、真实TCP和重复/重连；其他排序参数未接入 | UI_PENDING |
| ITEM-PROTECTION | 普通栏非空装备的装备锁267与位置锁705设置、ACK/251推送及持久化 | LocalItemProtection/LocalAssetsModule；[范围](Modules/Assets.md#装备锁与位置锁设置)、[字节](Protocol.md#物品锁设置267与705) | 抓包体/ACK/251字节、合法/空槽/非法/重复不写、state/sort_lock重读、整理保留与移动阻断；仅设置 | NOT_OBSERVED；解锁/取消/倒计时/重登/整理/换槽无语义 |
| LEVEL-CAPSULE | 原生193按来源目标升至85/95/96/100级，保留职业与任务 | [目标等级胶囊](Modules/LevelCapsules.md) | U64成长、SQLite共同提交及恢复、完整507和重放拒绝；实际19模板中14定义接入、5拒绝，期限资格仍有效 | NOT_OBSERVED；不自动觉醒或完成任务 |
| POTION-RECOVERY | 普通自身HP/MP药剂、异常解除和已证自身临时属性，单次扣除和持久化公共组冷却 | LocalPotion/LocalPvfPotionCatalog；[范围](Modules/Potions.md) | 独立44字节、真实SQLite回滚/重启、TCP包序与重放、实际PVF专项 | NOT_OBSERVED；双击、快捷栏、实际恢复和持续时间由用户验收 |
| GM-PVF-ACQUISITION | 按PVF获取装备、称号、完整装扮/宠物/宠物装备及完整stk来源，包含期限与零耐久武器 | [本地GM](Modules/Gm.md) | 实际PVF的111个传送药剂与多类别TCP保存、期限重放、完整detail和schema26回滚 | NOT_OBSERVED；获取不代表对应使用/穿戴玩法全部实现 |
| POTION-TELEPORT | 490701707瞬间移动药剂的目标资格、一次扣源、落点及10秒冷却共同提交 | [药剂](Modules/Potions.md#瞬间移动药剂) | 独立237字节、真实SQLite回滚/重读、TCP包序与重放 | NOT_OBSERVED；菜单、加载与实际落点由用户验收 |
| APC-ITEM-28 | 8008活动人偶的C44使用准入、一次扣源和15分钟组100冷却，原生5409召唤及已授权APC参与的死亡确认 | LocalPotion；[范围与原生分析边界](Modules/Potions.md#28号活动人偶) | 实际PVF、场景拒绝、SQLite回滚/重连、授权到期与重放；真实TCP覆盖44→39→38/37及未知提交 | NOT_OBSERVED；原生内部生成分支受保护，实际出现、辅助战斗、换房与到期由用户验收 |
| DIRECT-EXP-ITEM | 普通固定、百分比及等级表经验道具，同族111个登记模板 | LocalExperienceItem；[范围](Modules/ExperienceItems.md) | 原生44消费者、三公式、全111资源、真实SQLite回滚/重连、TCP包序与重放 | NOT_OBSERVED；城镇/副本经验条、跨级成长与快捷使用由用户验收 |
| LEVEL-TICKET | 按PVF类型与属性识别的普通升一级券 | LocalLevelTicket；[范围](Modules/LevelTickets.md) | 原生410及完整经验/SP/TP增量回复、扣券/成长/普通外传/冷却共同事务；未知和特殊效果仍拒绝 | NOT_OBSERVED；游戏内升级、数量、外传和重登由用户验收 |
| FATIGUE-ITEM | 有限来源疲劳恢复及按角色/模板的每日使用次数，含魔界100点秘药10164964 | LocalFatigueItem；[范围与计数显示边界](Modules/FatigueItems.md) | 实际PVF、原生507真实TCP、156边界、SQLite共同扣源/恢复/计数、回滚及重连 | NOT_OBSERVED；100点恢复、道具扣除及游戏内提示由用户验收；未接N528全量次数初始化 |
| NPC-EQUIPMENT-REPAIR | 普通NPC单件/全部修理、基础PVF费用、金币与耐久共同保存 | LocalEquipmentRepair/LocalCommerce；[范围](Modules/Equipment.md#npc装备修理) | 独立23字节、单精度费用、目录资格、SQLite原子扣费/回滚/恢复和真实TCP；已知改造字段仅准入已核对全1倍率，不含契约/快捷或耐久消耗 | 单件护肩修理已由用户验收：扣87金币、恢复48/48、重新选角保留；全部修理及其他入口UI_PENDING |
| EQUIPMENT-CRAFT | NPC 与便携强化、增幅、武器锻造、固定等级券和单颗宝珠附魔 | LocalEquipmentCraft/LocalEquipmentCraftCatalog；[范围](Modules/Equipment.md#标准装备打造) | 原生80/430/272、实际本版费用/概率/返还、完整实例和共同资产事务；不含保护券、随机等级券、净化、卡片升级或附魔师店铺 | 标准增幅及重选保存已由用户于2026-10-16验收；便携器、固定等级券、强化、锻造和附魔仍待游戏内验收 |
| INVENTORY-DISCARD | 城镇普通自由交易装备、药剂和材料的整件/指定数量丢弃 | LocalInventoryDiscard/LocalCommerce；[范围](Modules/Assets.md#普通背包丢弃) | 原生C18与完整ACK、来源UID/数量/锁/冻结资源许可、共同事务和背包同步；不含任务/特殊容器或地面扔物 | 单件护肩丢弃ACCEPTED：用户确认物品删除、重选后仍消失且无断线；堆叠指定数量和批量UI_PENDING |
| ITEM-QUICK-SLOTS | 装备/消耗品快捷格3～8、双向移动、交换/拆分合并及保存；获取先堆叠、消耗品优先空快捷格，接入原生新增分类提示 | LocalItemQuickSlots/LocalAssets；[范围](Modules/Assets.md#物品快捷栏与获取落位) | 同UID完整实例、类别/锁/容量、SQL回滚/恢复、原op19/44/18组合及奖励合并 | UI_PENDING；原客户端移动拒绝已捕获，修复后的实际显示和快捷使用待用户验收 |
| AVATAR-COMPOUND | 普通、黄金、巨匠、稀有克隆与原生钻石装扮合成 | [合同及PVF前置条件](Modules/SpecialAssets.md#装扮合成器99) | 自动回归与原分支游戏验收 | 新发布组合UI待验收 |
| AVATAR-ABSOLUTE | 指定套装部位与追忆合成 | [合同](Modules/SpecialAssets.md#指定套装部位合成1113与追忆合成99) | 自动回归与PVF | 新发布组合UI待验收 |
| AVATAR-UNIQUE | 神器升级、合成与账号能量 | [合同](Modules/SpecialAssets.md#神器装扮制作1787) | 自动回归与PVF | 原生10B ACK与权威背包；按钮初始化和结果预览兼容暂不纳入 |
| AVATAR-DYE | 单色染色剂/洗色剂购买与C490使用，保持装扮完整身份 | LocalAvatarDye；[合同](Modules/SpecialAssets.md#装扮染色) | 70商城SKU/176来源解析、grade与颜色校验、SQLite回滚/未知提交/重连和真实TCP | NOT_OBSERVED；第二颜色层非0的目标未接入 |
| CASH-AVATAR-PERIOD | 7天、30天和永久装扮按原型号售价取得，原生重复能力块与缺省none选项 | LocalCashAvatar；[合同](Modules/Commerce.md#时装购买与固定期限) | 全量资源、一次冻结期限、混合购物车原子性、重放/重连及TCP | NOT_OBSERVED；未新增到期自动删除任务 |
| PET-HATCH | 永久宠物蛋按PVF输出映射孵化，保留完整实例身份 | LocalPetHatch；[合同](Modules/SpecialAssets.md#宠物蛋孵化102) | 实际PVF映射、SQLite回滚、TCP包序与冷重连 | NOT_OBSERVED；喂食改名另行接入 |
| SPECIAL-ASSETS | 时装、宠物和宠物装备的完整实例移动与投影 | LocalSpecialAssets；[合同](Modules/SpecialAssets.md) | 独立原生详情、事务序号、真实SQLite/TCP与重载 | NOT_OBSERVED |
| COMMERCE | NPC金币/静态材料及共用栏货币购买、角色/账号日周月永久限购、销售、普通分解、CERA与已核实金币购物车、优惠券26/79/80；完整礼盒、装扮、宠物及容量服务 | LocalCommerce；[合同](Modules/Commerce.md) | 费用、优惠券、限购及完整产物共同提交；资源、SQLite回滚、真实TCP、重放与冷重连 | NOT_OBSERVED；具体支持边界见模块文档，未宣称全部商城功能完成 |
| GIFT-BOX-USE | PVF固定510、自选与随机160；普通/时装/宠物/宠物装备/钱包混合奖励，冷却、限次及完整期限；装备获取标记及禁分解限制；售价与NPC购买材料不重复收取；未闭合改造和契约服务仍拒绝 | LocalGiftBoxRules/LocalPvfGiftBoxCatalog；[合同与全库边界](Modules/Commerce.md#pvf-固定礼盒与普通自选礼盒) | 独立协议、真实TCP、SQLite回滚/重连、随机抽前资格和容量预检、全礼盒候选矩阵与真实装备盒 | NOT_OBSERVED；资源工厂覆盖不等于所有盒子或客户端已验收 |
| PLAYER-MAIL | 同账号跨角色寄信、邮费/额度/资格、邮箱展示/管理/未读、附件自动合堆 | LocalPlayerMail/LocalMailbox；[合同](Modules/Mailbox.md) | 双角色共同事务、历史ID与UID、独立协议/真实TCP、回滚、重连和未知COMMIT恢复 | NOT_OBSERVED；由用户验收寄信、分页、提示和领取 |
| ASSET-CARRY-CAPACITY | 普通背包重量/携带金币上限、金币4亿至12亿付费扩充、开放格位、三阶段商城扩容 | LocalAssetCarrying/LocalGoldExpansion/LocalInventoryExpansion；[资产](Modules/Assets.md)、[商城](Modules/Commerce.md) | 普通业务入口与SQL复验、旧超限可减量、schema7保留、扩容费用与容量共同提交 | NOT_OBSERVED；由用户验收金币扩充按钮/额度、扩容后格位、余额及重连 |
| MAGIC-SEAL-UNSEAL | 城镇金币解除魔法封印、PVF词条池和费用、明确临时抽取策略1 | LocalMagicSeal/LocalPvfMagicSealCatalog；[装备](Modules/Equipment.md#魔法封印解除) | 对应资源、字段、SQLite原子扣费/回滚/恢复及TCP393用例；卷轴与再次改造未接入 | NOT_OBSERVED；由用户验收解封窗口、词条、费用与重连 |
| SKILLS-QUESTS | 普通SP与TP强化技能、快捷栏、城镇与空闲决斗大厅普通自动加点、有限任务/成长及当前副本已完成战斗目标领取 | LocalSkills/LocalQuests；[技能](Modules/Skills.md)、[任务](Modules/Quests.md) | 实际资源、最终资格、材料与奖励事务、永久领取收据；大厅及副本用例覆盖场景限制、回滚、真实TCP和重连 | NOT_OBSERVED；道场专用训练见QUEST-DUEL-TRAINING行 |
| QUEST-PAST | 17级起按当前等级完成过去主线1422/1449；保留已有答案、不补发奖励 | [任务范围与本服政策](Modules/Quests.md#完成过去的任务) | 独立协议字段、资源资格、SQLite回滚/恢复和真实TCP状态刷新 | NOT_OBSERVED；确认后任务刷新及重连由用户验收 |
| QUEST-DPL-TICKETS | 频道券完成现存6225～6229；觉醒上篇券完成6413、技能效果及领悟者卷轴，保留二觉阶段 | [完成券兼容范围](Modules/Quests.md#任务完成券) | 原生130候选投影、实际PVF、资格/重复拒绝、SQLite扣券与卷轴共同提交/回滚/重连 | NOT_OBSERVED；旧强者之路8725/8726资源缺失，不包含该活动恢复或专属频道玩法 |
| QUEST-EPISODE-ACCEPT | 事件分类6225～6229按前置普通接取；精确旧资源6413兼容缺失前置后接取 | [普通接受资格](Modules/Quests.md#目录与接受资格) | 实际PVF、等级/阶段/互斥/顺序拒绝、SQLite接取回滚/重复/重连；不提前发奖或完成目标 | NOT_OBSERVED；普通接取不等于完成券资格，副本流程另行验收 |
| QUEST-DUEL-DIALOGUE | 无双大厅爱莎2670、风铃2671/2675对话确认与领奖 | LocalQuestDuelDialogue/LocalQuests；[范围](Modules/Quests.md) | 实际PVF目标及NPC区域、真实TCP、错误场景拒绝、SQLite回滚、领取防重和重连 | NOT_OBSERVED；不包含后续连续技、对练胜利或秘籍任务 |
| QUEST-DUEL-TRAINING | 风云崛起2672～2674：临时道场技能、连续技12/13、训练80/81/82、秘籍及终点2TP | [任务合同与本服政策](Modules/Quests.md#风云崛起第35步)、LocalDuelTrainingSkills/LocalArcade | 精确PVF、独立字节、真实TCP、SQLite共同提交/回滚/重连、永久奖励防重 | NOT_OBSERVED；用户验收三步实际训练和领奖，复制角色选择不属于本次实现 |
| ADVANCEMENT-CORE | 首次转职1880、未觉醒普通分支更换777、三阶段觉醒奖励、100级U64经验、资源技能授予与三觉NPC城镇往返；四轮武斗大会、两种三觉脚本终点；印章按A21参考算法读取本版世界/独立表 | [任务](Modules/Quests.md)、[技能](Modules/Skills.md)、[副本](Modules/Dungeon.md)、[城镇](Modules/Town.md) | 实际16职业/63路线、技能304分支阶段组合；大会领奖/回城、脚本终结及印章叠加拾取的事务/TCP回归（A21适配，不证明官方100抽样一致），实际PVF与Host启动恢复；不代表完整任务链游戏内已通关 | NOT_OBSERVED |
| FATE-CHOICE | 命运的抉择Ⅱ：准入、阵营/增益、节点推进、拾取与收藏、死亡/放弃/回城、结算邮件、阶段礼盒和账号材料兑换 | LocalFate/LocalFateExchange；[命运模块](Modules/Fate.md)、[协议](Protocols/Fate.md)、[资产](Modules/Assets.md) | 原生请求、资源目录、SQLite/TCP、owner隔离、永久收据和重连恢复；明示活动重开政策及未实现物品效果 | UI_PENDING；来源实例已报告阵营/增益、拾取穿戴、回城与奖励邮件可用，未完成五阶段通关；集成分支仍需复测 |
| QUEST-TOWN-RANGE | 城镇范围任务先行回调、合法移动持久到达及离开/重连后领取 | LocalQuestTownRange/LocalEntry/LocalQuests；[合同](Modules/Quests.md#城镇范围到达与先行回调) | 原生33单任务增量、位置和进度共同事务、旧hash/owner拒绝及真实TCP/SQLite恢复 | NOT_OBSERVED；3160门前达标、完成提示及后继任务由用户验收 |
| QUEST-MAINLINE-QUESTION | 85级阵营问答3868/3869的五个答案分支及3875后继入口 | LocalQuestQuestions/LocalQuestQuestionModule；[规则](Modules/Quests.md#85级阵营问答) | 独立六字节33、Host分流、五种选择的SQLite事务/回滚/重连/领取防重及实际PVF分支 | NOT_OBSERVED；问答菜单、取消和后续剧情由用户验收 |
| QUEST-NPC-RANGE-3162 | 接取「接受考验」、靠近当前场景诺顿后保存到达、正常领取解锁3163 | LocalQuestTownRange/LocalQuestCatalog/TownRouteCatalog；[范围](Modules/Quests.md#3162的npc范围条件) | 独立33向量、闭区间与阶段资格、实际PVF绑定、SQLite失败回滚及重连防重 | NOT_OBSERVED；任务文字与NPC13条件存在原资源错配，接取与完成画面由用户验收 |
| DUNGEON-REVIVAL | 疲劳、全普通房间数据、自身死亡、复活币和真实回城确认 | LocalDungeon/LocalRevival；[合同](Modules/Revival.md) | 共同扣费、独立字节、实际十秒时钟、真实TCP恢复 | NOT_OBSERVED |
| DUNGEON-STORM-LANE | 风暴航路132条普通及12条隐藏路线、近期7条避重、固定难度与脚本清场 | LocalStormLane/LocalDungeonCatalog；[合同](Modules/StormLane.md) | 合成资源、实际PVF、SQLite回滚/重复/冷读及真实TCP普利昂清场/结算/翻牌/返回 | NOT_OBSERVED；物品爆率未调整 |
| DUNGEON-RUBY-CURSE | 红玉普通60层及11条隐藏路线、跳层／隐藏返回、持久进度、宝箱累计与每周5箱选择领取、红玉匣合成、既有开箱、无板退出与禁复活币 | LocalRubyCurse/LocalRubyRoutes/LocalRubyTreasure/LocalRubyCompound；[合同](Modules/RubyCurse.md)、[协议](Protocols/RubyCurse.md) | 实际PVF611定义与完整奖池、SQLite回滚/未知提交/重放/冷读及真实TCP合成领取 | NOT_OBSERVED；怪物物品爆率及原箱内权重未调整；合成抽样、周界及选路明确为本服政策，称号抽取未新增 |
| DUNGEON-WISDOM | 智慧的引导普通／冒险准入、门票与疲劳、柱内分组及演出初始化、末阶段出货、单件碎片／引导石、通关退出和阶段依赖 | LocalWisdom/LocalDungeonCatalog；[合同](Modules/Wisdom.md)、[协议](Protocols/Dungeon.md) | 实际PVF32种分组、独立协议向量、SQLite回滚／重放／冷读、普通／授权GM真实TCP及提前破柱拒绝 | NOT_OBSERVED；使用用户选定旧兼容抽样，原生概率未还原；40／30／30测试开关默认关闭；多人、愿望单及SSR史诗关联待实现 |
| DUNGEON-ABADDON | 无相冥渊五狱资格、绑定／首次疲劳、固定逐层与结算邮件、专属用时结果窗、原生计时事件／失败回城、三色完成记录、第4狱传送和免费复活 | LocalAbaddon/LocalDungeonCatalog；[合同](Modules/Abaddon.md)、[协议](Protocols/Abaddon.md) | 合成资源、只读PVF、SQLite失败／重放／冷读及真实TCP专项 | NOT_OBSERVED；精确HP加时、冷却与增益由客户端执行；物品爆率／原生概率还原暂停，前四层装备选择未新增 |
| DUNGEON-VALLEY-TOWER-ALTAR | 亡者峡谷 gate100：眩惑之塔 7601 静态首层目录许可与通用副本进入（两房、无疲劳）；无尽祭坛 11006／极限的祭坛 11007 只读目录元数据且不可进入 | LocalValleyTower/LocalDungeonCatalog；[合同](Modules/ValleyTower.md) | 合成规则、实际 PVF 目录/拒绝向量、现有 LocalDungeonExecutor 选择→进入→加载→清两房→通关 | NOT_OBSERVED；仅本服按资源推断，无 7601/11006/11007 线上抓包；无逐层、无祭坛波次、无眩惑专属奖励；真实 TCP 未跑 |
| DUNGEON-SPIRIT-HEAVEN | 灵魂之冢337（100cn）：gate100普通选图、5×5种子棋盘与24怪、换房、原生120秒计时、死亡不触发10秒自动回城、超时零值结果与既有C42回城 | LocalSpiritHeaven/LocalDungeon/LocalDungeonCatalog/LocalDungeonFlow；[合同](Modules/SpiritHeaven.md)、[协议](Protocols/SpiritHeaven.md) | 合成与100cn协议字节、种子棋盘与采集逐格一致、真实PVF选择行、Game层全流程、真实TCP进图/棋盘/移动/计时 | NOT_OBSERVED；仅超时闭环；成功清层到4档的结果/奖励领取、再次挑战与选择其它地下城未实现，其他塔类未接入 |
| DUNGEON-GRIEF-TOWER | 悲叹之塔5115～5214百层单人入场、每日两次免费与邀请函扣券、持久通关与再次进入映射下一层、通用死亡／C42回城、禁复活币；清层结算与奖励暂未接入 | LocalGrief/LocalDungeonCatalog.Grief/LocalDungeon/LocalDungeonCombat/LocalRevival；[合同](Modules/GriefTower.md) | 合成百层资源与完整流程、只读PVF百层准备、收据篡改与缺券拒绝 | NOT_OBSERVED；清层结果板／奖励／客户端下一层显示及清层后包序待抓包和游戏内验收；其余亡者峡谷塔未接入 |
| DUNGEON-GRAVE-TOWER | 冥灵之塔100002473 gate100单人入口、100层结构／怪物／品质按持久清层收据逐层进入、周名册6角色、通用房间战斗与C42死亡回城、禁复活币；局内下一层、计时、奖励与结算未接入 | LocalGrave/LocalDungeonCatalog.Grave/LocalDungeon/LocalDungeonCombat/LocalRevival；[合同](Modules/GraveTower.md) | 合成百层目录与完整流程、实际PVF100层地图／怪物／品质准备、收据篡改与周名册拒绝 | NOT_OBSERVED；一局一层为本服适配，无100002473进场／清层抓包，客户端下一层交互、计时、奖励和结算待验收 |
| DUNGEON-SKY-QUEST | 西海岸gate185的3163/3164龙人之塔；完成3167后的人偶玄关和石巨人塔普通图及3168..3171任务地图、对应AIC生成与同伴参与击杀 | LocalDungeonCatalog/LocalDungeon/LocalDungeonPackets；[范围](Modules/Dungeon.md#天空之城当前主线入口) | 实际PVF、资格复验、真实TCP、独立类别5字节及不重复疲劳 | NOT_OBSERVED；当前任务入图、同行与清图由用户验收 |
| QUEST-MAINLINE-CLOSURE | 主线依赖子任务3511/3817/3759/3832、混合前置父任务3492/3494，以及12122通讯器使用与飞艇会面 | LocalQuestChildNpcRanges/LocalQuestMixedDungeonParents/LocalCommunicator；[任务规则](Modules/Quests.md#米娅通讯器与主线12122) | 实际PVF资源、独立507字节、SQLite原子提交/回滚/收据/重连与Host发送失败 | NOT_OBSERVED；逐段剧情与通讯器使用由用户验收 |
| DUNGEON-MAINLINE | 按 epic 任务目的地及实际城镇入口准备后续主线普通/任务迷宫，保留前置与进行中资格；100级经验和掉落池、地图敌友APC、已接入电影及NPC范围目标 | LocalMainlineDungeonCatalog/LocalDungeon/LocalProgression；[范围与缺口](Modules/Dungeon.md#后续主线资源目录) | 资源目录与失败分支、独立APC/经验字节、SQLite回滚/重放/重连；实际PVF覆盖报告明确列出未准备迷宫 | NOT_OBSERVED；地图开放不表示全部剧情机制完成，特殊任务与缺失资源仍拒绝；经验需要配套资源兼容工具 |
| DUNGEON-GHENT-PALACE | 根特皇宫普通/冒险入口、四套迷宫、入场8疲劳、每日六次特殊翻牌、剩余次数同步及惊喜付费牌 | LocalDungeonCatalog.Farming/LocalDungeonSpecialRewards；[范围](Modules/Dungeon.md#根特每日特殊翻牌) | 资格/拒绝、实际PVF四套40房、两难度奖励资源、六次上限/次日重置、共同事务/回滚/冷读、次数只读及真实TCP | 用户确认通关回城、冒险两种文书27/29；2026-10-17确认选难度及副本内次数可见、免费领取减一且重选保留。惊喜付费牌待客户端验收；智能装备卡面、地面专属掉落、Boss机制和挑战模式仍未完成 |
| DUNGEON-MEMORY-LAND | 记忆之地普通/冒险、入场8疲劳、每日3次特殊翻牌、材料/智能传说/史诗分支、独立次数同步及惊喜付费牌 | LocalDungeonCatalog.Farming/LocalDungeonSpecialRewards；[范围](Modules/Dungeon.md#记忆之地每日特殊翻牌与专属奖励) | 资格/拒绝、实际PVF、独立每日收据、06点重置、共同事务/回滚/冷读及两副本次数真实TCP | 2026-10-17用户确认入口、通关及特殊奖励次数正常；领取后当前次数同步为2。根特与记忆之地统一追加领取后剩余次数文字，新增文字位置与显示待验收；奖励卡面和惊喜牌UI另行观察 |
| DUNGEON-LOS-CHEST-FARMING | 无底坑道、痛苦地下室、暗黑神殿三变体的合法难度、8疲劳入场、每日特殊奖励、共享次数及惊喜付费牌 | LocalDungeonCatalog.Farming/LocalDungeonSpecialRewards；[范围](Modules/Dungeon.md#无底坑道痛苦地下室与暗黑神殿) | 实际PVF定义/奖励权重、两档击杀到免费及惊喜牌共同事务和冷读；普通入口回滚、过门与重连另核 | 2026-10-18用户确认三处日常副本可正常运行；各难度、奖励卡面、惊喜牌、计数重置及重连的逐项客户端验收未记录。洞察之眼独立流程未完成 |
| DUNGEON-OCULUS | 本地账号Host发布洞察type63频道；真实成员引导／单人队伍、共享入场与四角色周绑定、四层布局、仪式、暂退继续、复活、通关周奖励及Boss材料／装备 | LocalOculusCatalog/LocalOculusPackets；[范围](Modules/Dungeon.md#洞察之眼资源与接入边界) | 独立字节、场景来源、SQLite与真实TCP；实际PVF47房、奖励池和神话变体；引导／单人四层普通及GM击杀、结算、领取与回城验证 | 用户确认引导四层、结算、免费翻牌及拾取后回城；最新分堆／装备、其他模式、救援商人与CG仍未分别完成客户端验收，专用物品仍有接入边界；多人同步后续处理，不能宣称全面验收 |
| DUNGEON-WISDOM | 原生地图／阶段、PVF装备池与旧兼容抽样，柱子末阶段出货／单件分堆、普通／冒险单人入口及无翻牌退出 | LocalDungeonCatalog.Wisdom/LocalWisdomEquipmentCatalog；[规则与概率边界](Modules/Wisdom.md) | 实际PVF32组合、旧概率边界及材料；独立SQLite、普通及授权GM击杀到C46真实TCP和失败无扣费回归 | 按用户选择恢复旧概率和入口；原生概率未还原；客户端UI为NOT_OBSERVED |
| DUNGEON-LOCAL-COMBAT | 本地委托怪物死亡、经验/任务共同提交、清房过门与Boss结算 | LocalDungeonCombat/LocalDungeonSettlement；[合同](Modules/Dungeon.md) | 独立字节、完整永久收据、隔离SQLite、合成真实TCP全流程；实际资源由Full另核 | NOT_OBSERVED；合成TCP不代表原生刷图UI通过 |
| DUNGEON-ORDINARY-DROPS | 本服有限池普通装备/金币地面资格、完整43拾取、永久防重及实际资产入库 | LocalDungeonDrops/LocalDungeonDropCatalog；[规则与边界](Modules/Dungeon.md#普通装备与金币掉落) | 独立38/39/43向量、SQLite失败恢复和合成真实TCP；实际PVF由Full另核 | NOT_OBSERVED；落地显示、拾取反馈和重连背包由用户验收 |
| DUNGEON-FREE-GOLD-CARD | 通关免费金币计划、成员选牌、永久单次领取、旧零价下排兼容及按钮预选 | LocalDungeonSettlement/LocalDungeonCardRewardCatalog；[规则](Modules/Dungeon.md#免费翻牌金币) | 独立35/71/72字节、冻结与领取共同事务、两排独立收据、旧空计划兼容、失败恢复及合成真实TCP；实际资源由Full另核 | NOT_OBSERVED；窗口停留、两排视觉反馈、免费金币和回城由用户验收 |
| DUNGEON-PAID-ORDINARY-CARD | 1～100级普通副本付费金币与普通装备；不支持抽样免收费用 | LocalDungeonSettlement/LocalDungeonPaidCardRewardCatalog；[规则](Modules/Dungeon.md#普通付费翻牌) | 原生消费者字节、完整奖池权重、冻结计划、同事务扣费/UID/永久领取、回滚/未知提交/重放及真实TCP；实际PVF专项 | NOT_OBSERVED；价格、付费卡面、实际装备及失败后的窗口操作由用户验收；活动专属、封装/随机词条及特殊detail未覆盖 |
| AVATAR-BOX-620 | 金秋九件套及资源声明的八件克隆套装、光环、武器装扮自选；保留属性、孔位及完整实例 | LocalAvatarBox/LocalGiftSpecialRewards；[商城](Modules/Commerce.md#金秋装扮套装自选领取) | 通用160向量、实际PVF、SQL回滚、容量拒绝、重放与重连UID/detail | NOT_OBSERVED；选择窗口、穿戴及属性由用户验收 |
| STORAGE-MIGRATION | 模块结构版本、连续历史升级和统一武器资产 | SqliteSchemaMigrations；[存储](Modules/Storage.md) | 冻结历史DDL、整链事务、版本/结构拒绝、v4数据与兼容视图、失败重试 | NOT_APPLICABLE，内部结构升级没有独立UI |
| PVF-CACHE | 有界文本/块缓存、并发加载与关闭等待 | PvfResourceProvider/ResourceReadCache；[资源](Modules/Resources.md) | 合成多块PVF的预算、同键共享/异键进度、源变化拒绝、故障重试及释放；实际资源由full单独核验 | NOT_APPLICABLE，读取机制没有独立UI |
| FRAMEWORK-BOUNDARY | 队列、状态owner、取消、事务和日志 | GameSession/TcpServer/SqliteStateStore | 正常和故障边界、启停、端口与长路径 | 无客户端UI用例，NOT_APPLICABLE |

原来源7f33f79对两个区域特定操作的客户端观察属于历史来源，不能套成当前候选的UI通过。新增玩法的精确支持范围见[迁移能力表](GameplayMigration.md)。本地委托战斗明确沿用客户端计算，服务端逐击裁决、特殊战利品、特殊属性翻牌、攻坚、同账号伴随者、交易和多人仍有依赖缺口；代码接入及自动测试不能替代原生完整流程观察。

客户端首房间普通攻击的实际公式、血量变化及伤害压缩已作局部核对，见[伤害诊断边界](Modules/Combat.md)。这是匹配客户端的运行观察，不能登记为服务端战斗模块完成。新建账号默认没有测试角色、55级存档或赠送武器。

新任务包括修复、小扩展、客户端已有功能补齐与新玩法，登记功能ID、依赖、状态owner、协议/规则依据、成功与拒绝条件、代码/测试入口及实际报告。状态使用PROPOSED、EVIDENCE_PENDING、READY、IMPLEMENTING、AUTO_VERIFIED、UI_PENDING、ACCEPTED或BLOCKED。实验性合入与正式启用分开。

公共测试与外部兼容的具体执行身份见上传交付收据；实际公开发布和远端CI未执行。

- 稀有装扮镶孔、克隆升级券与装扮分解的范围及限制见[特殊资产](Modules/SpecialAssets.md)。新发布组合的自动验证与客户端UI验收分别记录。

- 装扮属性调整箱451：高级/稀有/神器三个级别及当前PVF的9个同名来源，按目标自身可选属性表原子扣箱并保存，保留完整装扮实例；见[特殊资产](Modules/SpecialAssets.md#装扮属性调整箱451)。原开发版本已通过用户游戏测试；新上游组合的界面验收尚未执行。
