# 功能与验收状态

按具体用例登记；一个子功能完成不代表整个模块完成。2026-10-11匹配客户端实测已确认艾尔文防线→格兰入口→幽暗密林普通难度首房间，以及两把已保存武器的显示和物攻面板。对应原始帧与诊断材料保留在私有验收目录，源码包只保留当前行为和验证边界。

| 功能ID | 用例 | 代码入口 | 公共自动验证范围 | 当前候选客户端UI |
| --- | --- | --- | --- | --- |
| ENTRY-ACCOUNT | 本地账号与频道流程 | ChannelEntry/LocalEntry/LocalEntryModule | 合成资源、真实TCP与SQLite；按交付收据记录实际执行 | NOT_OBSERVED |
| ENTRY-CHARACTER | 名称、创建、列表、选择和退出 | LocalEntry/LocalEntryPackets | 条件拒绝、提交、回滚、断线和恢复 | NOT_OBSERVED |
| ENTRY-DUEL-PREFLIGHT | 决斗场195选择、自由13/排位8独立频道、自动选角与大厅投影 | LocalEntry/LocalChannelCatalog/LocalDuelEntryPackets；[范围](Modules/Entry.md#决斗场选择入口) | 独立字节、真实TCP往返/重复/拒绝、旧owner、独立端点和存档位置不变 | NOT_OBSERVED；不包含匹配、对战和结算 |
| ENTRY-AI-ARCADE | AI按钮、三档单人原生AI建房/回合/重试/退出 | LocalArcadeModule/LocalArcadeExecutor/LocalArcadeCatalog；[范围](Modules/Entry.md#单人ai决斗) | 独立字节、三档TCP、拒绝/重复/旧owner、资源解析及存档零写入 | NOT_OBSERVED；客户端委托战斗，无永久消耗和奖励，不包含玩家匹配 |
| TOWN-38 | 38/0↔38/1、38/0↔38/2、38/0↔38/3↔39/0、任务资格与返回点恢复 | LocalTownRoutes/LocalEntry/Town测试 | 动态回环TCP、原生36拒绝保活、完成态资格、共享状态和事务 | 38/0→38/2已实测；新增桥/贝尔玛尔路线及拒绝画面NOT_OBSERVED，由用户验收 |
| TOWN-SERIA-WARP | 赛丽亚传送阵八选项、比拉谢尔号舰长返回旅馆、五陵117/1返回与重连 | LocalTownRoutes/LocalEntry；[规则](Modules/Town.md#赛丽亚房间传送阵) | 独立原生36字节、XUI等级/任务和矩形、SQLite与真实TCP、重复拒绝与恢复 | 用户确认比拉谢尔号入场及舰长返回旅馆；其余目的地待验 |
| TOWN-DOCK-BOARD | 码头地图与比拉谢尔号控制板的资源目的地城镇切换 | LocalTownRoutes/LocalEntry；[规则](Modules/Town.md#码头地图与比拉谢尔号控制板) | 实际36请求、资源阶段和任务、错误落点拒绝、SQLite真实TCP重复与重连 | 客户端修复后待验；特殊频道切换及对应玩法另行验收 |
| TOWN-WEST-COAST | 39/0↔40/0、西海岸全声明区域资格与40/3↔40/7、共用房间和完整返回点 | LocalTownRoutes/TownRouteCatalog/LocalEntry；[规则与边界](Modules/Town.md#西海岸道路与共用房间) | PVF目录、真实TCP和SQLite、重复拒绝保活及重连 | NOT_OBSERVED；3160→3161任务资格保留，选图仍独立验收 |
| TOWN-CATALOG | 全town索引/base/phase图的普通与动画道路、AND/OR/关闭条件和匹配房间入口 | TownRouteCatalog；[缺口与事件边界](Modules/Town.md#剧情地图特殊入口与具体缺口) | 92town/462area盘点、457可读base、601probe、全目录规则及实际PVF与代表TCP | NOT_OBSERVED；缺图、off/in-progress、频道模式、事件差异及其他传送类型明确保留，不能报告全部传送完成 |
| DUNGEON-GRAN-ENTRY | 格兰普通选图、入图和首房间加载 | LocalDungeon/LocalDungeonCatalog/LocalDungeonFlow | 独立字节、真实TCP、实际PVF、重复请求、旧owner、断线与正常重启 | 幽暗密林普通难度首房间ACCEPTED；其他副本UI未验收 |
| EQUIPMENT-WEAPON-PROJECTION | 已保存普通武器的读取、外观与穿戴投影 | LocalEquippedWeapon/LocalEntry存储/LocalEntryPackets | 独立字节、升级/回滚/约束、城镇与副本TCP、替换owner和重启 | 生锈的武士刀、屠戮之刃的穿戴及物攻面板已观察；背包、在线穿脱及全部特殊效果未验收 |
| ASSET-WEAPON-MOVE | 已保存普通武器包格9..64↔穿戴槽12，穿脱、交换与恢复 | LocalAssets/LocalAssetsPackets/LocalAssetsModule；[合同](Modules/Assets.md) | 独立请求/成功/拒绝字节、实例和opaque守恒、SQLite回滚、真实TCP、取消/未知COMMIT/发送失败和重启；实际执行见候选收据 | NOT_OBSERVED，原有武器显示观察不能代替在线穿脱验收 |
| GAMEPLAY-ASSETS | 普通装备、完整背包、钱包与个人/账号仓库 | LocalAssets/LocalItemAssets；[合同](Modules/Assets.md) | 完整实例守恒、材料化、共同事务及恢复 | NOT_OBSERVED |
| POTION-RECOVERY | 普通自身HP/MP固定与百分比药剂、单次扣除和持久化公共组冷却 | LocalPotion/LocalPvfPotionCatalog；[范围](Modules/Potions.md) | 独立44字节、真实SQLite回滚/重启、TCP包序与重放、实际PVF专项 | NOT_OBSERVED；双击、快捷栏、实际恢复和持续时间由用户验收 |
| NPC-EQUIPMENT-REPAIR | 普通NPC单件/全部修理、基础PVF费用、金币与耐久共同保存 | LocalEquipmentRepair/LocalCommerce；[范围](Modules/Equipment.md#npc装备修理) | 独立23字节、单精度费用、目录资格、SQLite原子扣费/回滚/恢复和真实TCP；已知改造字段仅准入已核对全1倍率，不含契约/快捷或耐久消耗 | 单件护肩修理已由用户验收：扣87金币、恢复48/48、重新选角保留；全部修理及其他入口UI_PENDING |
| EQUIPMENT-CRAFT | 标准强化、增幅、普通武器锻造和单颗宝珠附魔 | LocalEquipmentCraft/LocalEquipmentCraftCatalog；[范围](Modules/Equipment.md#标准装备打造) | 原生80/430/272、实际本版费用/概率/返还、完整实例和共同资产事务；不含升级券/保护券、净化、卡片升级或附魔师店铺 | 标准增幅及重选保存已由用户于2026-10-16验收；强化、锻造、附魔及其余UI项目仍为UI_PENDING，锻造按用户要求暂缓 |
| INVENTORY-DISCARD | 城镇普通自由交易装备、药剂和材料的整件/指定数量丢弃 | LocalInventoryDiscard/LocalCommerce；[范围](Modules/Assets.md#普通背包丢弃) | 原生C18与完整ACK、来源UID/数量/锁/冻结资源许可、共同事务和背包同步；不含任务/特殊容器或地面扔物 | 单件护肩丢弃ACCEPTED：用户确认物品删除、重选后仍消失且无断线；堆叠指定数量和批量UI_PENDING |
| ITEM-QUICK-SLOTS | 普通消耗品快捷格3～8、双向移动、交换/拆分合并及保存，接通药剂使用和丢弃 | LocalItemQuickSlots/LocalAssets；[范围](Modules/Assets.md#消耗品快捷栏) | 同UID完整实例、类别/锁/容量、SQL回滚/恢复、原op19/44/18组合及奖励合并 | UI_PENDING；原客户端移动拒绝已捕获，修复后的实际显示和快捷使用待用户验收 |
| SPECIAL-ASSETS | 时装、宠物和宠物装备的完整实例移动与投影 | LocalSpecialAssets；[合同](Modules/SpecialAssets.md) | 独立原生详情、事务序号、真实SQLite/TCP与重载 | NOT_OBSERVED |
| COMMERCE | NPC购买、销售、普通分解、CERA购物车（永久装扮/复活币/宠物蛋/完整金秋外箱/变身咒书及赠品）、金秋佳期礼盒及永恒的辉煌圣启礼包固定开箱和系统邮件 | LocalCommerce；[合同](Modules/Commerce.md) | 费用/材料/附件与奖励共同提交、资格拒绝及重放 | NOT_OBSERVED |
| GIFT-BOX-USE | PVF固定510、自选与随机160；普通/时装/宠物/宠物装备/钱包混合奖励，材料、冷却、限次及完整期限；未闭合改造和服务效果仍拒绝 | LocalGiftBoxRules/LocalPvfGiftBoxCatalog；[合同与全库边界](Modules/Commerce.md#pvf-固定礼盒与普通自选礼盒) | 独立协议、真实TCP、SQLite回滚/重连、随机抽前资格和容量预检、全礼盒索引资源矩阵 | NOT_OBSERVED；资源工厂覆盖不等于所有盒子或客户端已验收 |
| PLAYER-MAIL | 同账号跨角色寄信、邮费/额度/资格、邮箱展示/管理/未读、附件自动合堆 | LocalPlayerMail/LocalMailbox；[合同](Modules/Mailbox.md) | 双角色共同事务、历史ID与UID、独立协议/真实TCP、回滚、重连和未知COMMIT恢复 | NOT_OBSERVED；由用户验收寄信、分页、提示和领取 |
| ASSET-CARRY-CAPACITY | 普通背包重量/携带金币上限、金币4亿至12亿付费扩充、开放格位、三阶段商城扩容 | LocalAssetCarrying/LocalGoldExpansion/LocalInventoryExpansion；[资产](Modules/Assets.md)、[商城](Modules/Commerce.md) | 普通业务入口与SQL复验、旧超限可减量、schema7保留、扩容费用与容量共同提交 | NOT_OBSERVED；由用户验收金币扩充按钮/额度、扩容后格位、余额及重连 |
| MAGIC-SEAL-UNSEAL | 城镇金币解除魔法封印、PVF词条池和费用、明确临时抽取策略1 | LocalMagicSeal/LocalPvfMagicSealCatalog；[装备](Modules/Equipment.md#魔法封印解除) | 对应资源、字段、SQLite原子扣费/回滚/恢复及TCP393用例；卷轴与再次改造未接入 | NOT_OBSERVED；由用户验收解封窗口、词条、费用与重连 |
| SKILLS-QUESTS | 普通SP与TP强化技能、快捷栏、城镇与空闲决斗大厅普通自动加点、有限任务/成长及当前副本已完成战斗目标领取 | LocalSkills/LocalQuests；[技能](Modules/Skills.md)、[任务](Modules/Quests.md) | 实际资源、最终资格、材料与奖励事务、永久领取收据；大厅及副本用例覆盖场景限制、回滚、真实TCP和重连 | NOT_OBSERVED；道场专用训练见QUEST-DUEL-TRAINING行 |
| QUEST-PAST | 17级起按当前等级完成过去主线1422/1449；保留已有答案、不补发奖励 | [任务范围与本服政策](Modules/Quests.md#完成过去的任务) | 独立协议字段、资源资格、SQLite回滚/恢复和真实TCP状态刷新 | NOT_OBSERVED；确认后任务刷新及重连由用户验收 |
| QUEST-DUEL-DIALOGUE | 无双大厅爱莎2670、风铃2671/2675对话确认与领奖 | LocalQuestDuelDialogue/LocalQuests；[范围](Modules/Quests.md) | 实际PVF目标及NPC区域、真实TCP、错误场景拒绝、SQLite回滚、领取防重和重连 | NOT_OBSERVED；不包含后续连续技、对练胜利或秘籍任务 |
| QUEST-DUEL-TRAINING | 风云崛起2672～2674：临时道场技能、连续技12/13、训练80/81/82、秘籍及终点2TP | [任务合同与本服政策](Modules/Quests.md#风云崛起第35步)、LocalDuelTrainingSkills/LocalArcade | 精确PVF、独立字节、真实TCP、SQLite共同提交/回滚/重连、永久奖励防重 | NOT_OBSERVED；用户验收三步实际训练和领奖，复制角色选择不属于本次实现 |
| ADVANCEMENT-CORE | 首次转职1880、未觉醒普通分支更换777、三阶段觉醒奖励、100级U64经验、资源技能授予与三觉NPC城镇往返；四轮武斗大会、两种三觉脚本终点；印章按A21参考算法读取本版世界/独立表 | [任务](Modules/Quests.md)、[技能](Modules/Skills.md)、[副本](Modules/Dungeon.md)、[城镇](Modules/Town.md) | 实际16职业/63路线、技能304分支阶段组合；大会领奖/回城、脚本终结及印章叠加拾取的事务/TCP回归（A21适配，不证明官方100抽样一致），实际PVF与Host启动恢复；不代表完整任务链游戏内已通关 | NOT_OBSERVED |
| FATE-CHOICE | 命运的抉择Ⅱ：准入、阵营/增益、节点推进、拾取与收藏、死亡/放弃/回城、结算邮件、阶段礼盒和账号材料兑换 | LocalFate/LocalFateExchange；[命运模块](Modules/Fate.md)、[协议](Protocols/Fate.md)、[资产](Modules/Assets.md) | 原生请求、资源目录、SQLite/TCP、owner隔离、永久收据和重连恢复；明示活动重开政策及未实现物品效果 | UI_PENDING；来源实例已报告阵营/增益、拾取穿戴、回城与奖励邮件可用，未完成五阶段通关；集成分支仍需复测 |
| QUEST-TOWN-RANGE | 城镇范围任务先行回调、合法移动持久到达及离开/重连后领取 | LocalQuestTownRange/LocalEntry/LocalQuests；[合同](Modules/Quests.md#城镇范围到达与先行回调) | 原生33单任务增量、位置和进度共同事务、旧hash/owner拒绝及真实TCP/SQLite恢复 | NOT_OBSERVED；3160门前达标、完成提示及后继任务由用户验收 |
| QUEST-MAINLINE-QUESTION | 85级阵营问答3868/3869的五个答案分支及3875后继入口 | LocalQuestQuestions/LocalQuestQuestionModule；[规则](Modules/Quests.md#85级阵营问答) | 独立六字节33、Host分流、五种选择的SQLite事务/回滚/重连/领取防重及实际PVF分支 | NOT_OBSERVED；问答菜单、取消和后续剧情由用户验收 |
| QUEST-NPC-RANGE-3162 | 接取「接受考验」、靠近当前场景诺顿后保存到达、正常领取解锁3163 | LocalQuestTownRange/LocalQuestCatalog/TownRouteCatalog；[范围](Modules/Quests.md#3162的npc范围条件) | 独立33向量、闭区间与阶段资格、实际PVF绑定、SQLite失败回滚及重连防重 | NOT_OBSERVED；任务文字与NPC13条件存在原资源错配，接取与完成画面由用户验收 |
| DUNGEON-REVIVAL | 疲劳、全普通房间数据、自身死亡、复活币和真实回城确认 | LocalDungeon/LocalRevival；[合同](Modules/Revival.md) | 共同扣费、独立字节、实际十秒时钟、真实TCP恢复 | NOT_OBSERVED |
| DUNGEON-SKY-QUEST | 西海岸gate185的3163/3164龙人之塔；完成3167后的人偶玄关和石巨人塔普通图及3168..3171任务地图、对应AIC生成与同伴参与击杀 | LocalDungeonCatalog/LocalDungeon/LocalDungeonPackets；[范围](Modules/Dungeon.md#天空之城当前主线入口) | 实际PVF、资格复验、真实TCP、独立类别5字节及不重复疲劳 | NOT_OBSERVED；当前任务入图、同行与清图由用户验收 |
| QUEST-MAINLINE-CLOSURE | 主线依赖子任务3511/3817/3759/3832、混合前置父任务3492/3494，以及12122通讯器使用与飞艇会面 | LocalQuestChildNpcRanges/LocalQuestMixedDungeonParents/LocalCommunicator；[任务规则](Modules/Quests.md#米娅通讯器与主线12122) | 实际PVF资源、独立507字节、SQLite原子提交/回滚/收据/重连与Host发送失败 | NOT_OBSERVED；逐段剧情与通讯器使用由用户验收 |
| DUNGEON-MAINLINE | 按 epic 任务目的地及实际城镇入口准备后续主线普通/任务迷宫，保留前置与进行中资格；100级经验和掉落池、地图敌友APC、已接入电影及NPC范围目标 | LocalMainlineDungeonCatalog/LocalDungeon/LocalProgression；[范围与缺口](Modules/Dungeon.md#后续主线资源目录) | 资源目录与失败分支、独立APC/经验字节、SQLite回滚/重放/重连；实际PVF覆盖报告明确列出未准备迷宫 | NOT_OBSERVED；地图开放不表示全部剧情机制完成，特殊任务与缺失资源仍拒绝；经验需要配套资源兼容工具 |
| DUNGEON-GHENT-PALACE | 根特皇宫普通/冒险入口、四套迷宫、入场8疲劳、每日六次特殊翻牌、剩余次数同步及惊喜付费牌 | LocalDungeonCatalog.Farming/LocalDungeonSpecialRewards；[范围](Modules/Dungeon.md#根特每日特殊翻牌) | 资格/拒绝、实际PVF四套40房、两难度奖励资源、六次上限/次日重置、共同事务/回滚/冷读、次数只读及真实TCP | 用户确认通关回城、冒险两种文书27/29；2026-10-17确认选难度及副本内次数可见、免费领取减一且重选保留。惊喜付费牌待客户端验收；智能装备卡面、地面专属掉落、Boss机制和挑战模式仍未完成 |
| DUNGEON-MEMORY-LAND | 记忆之地普通/冒险、入场8疲劳、每日3次特殊翻牌、材料/智能传说/史诗分支、独立次数同步及惊喜付费牌 | LocalDungeonCatalog.Farming/LocalDungeonSpecialRewards；[范围](Modules/Dungeon.md#记忆之地每日特殊翻牌与专属奖励) | 资格/拒绝、实际PVF、独立每日收据、06点重置、共同事务/回滚/冷读及两副本次数真实TCP | 2026-10-17用户确认入口、通关及特殊奖励次数正常；领取后当前次数同步为2。根特与记忆之地统一追加领取后剩余次数文字，新增文字位置与显示待验收；奖励卡面和惊喜牌UI另行观察 |
| DUNGEON-LOS-CHEST-FARMING | 无底坑道、痛苦地下室、暗黑神殿三变体的合法难度、8疲劳入场、每日特殊奖励、共享次数及惊喜付费牌 | LocalDungeonCatalog.Farming/LocalDungeonSpecialRewards；[范围](Modules/Dungeon.md#无底坑道痛苦地下室与暗黑神殿) | 实际PVF定义/奖励权重、两档击杀到免费及惊喜牌共同事务和冷读；普通入口回滚、过门与重连另核 | 2026-10-18用户确认三处日常副本可正常运行；各难度、奖励卡面、惊喜牌、计数重置及重连的逐项客户端验收未记录。洞察之眼独立流程未完成 |
| DUNGEON-OCULUS | 洞察之眼三模式资源、可选频道与真实成员队伍、共享入场、单人四层布局、仪式超时／放弃、暂退继续、限量复活及正式通关周奖励事务 | LocalOculusCatalog/LocalOculusPackets；[范围](Modules/Dungeon.md#洞察之眼资源与接入边界) | 独立字节、场景来源、SQLite与真实TCP测试；实际PVF47房；引导／单人四层普通及GM击杀、结算、领取与回城自动验证 | 2026-10-18用户确认建队、等候、倒数入图、刷至第四层及修复后的结算和免费翻牌；反馈翻牌后缺少返回按钮。按钮兼容、游戏内回城及实际奖励额度仍待验收，救援商人与专用物品还有接入边界，不能据此宣称完整支持 |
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
