# 功能与验收状态 · 成长、任务与活动

> 返回索引：[Features.md](Features.md)

| 功能ID | 用例 | 代码入口 | 公共自动验证范围 | 当前候选客户端UI |
| --- | --- | --- | --- | --- |
| LEVEL-CAPSULE | 原生193按来源目标升至85/95/96/100级，保留职业与任务 | [目标等级胶囊](Modules/LevelCapsules.md) | U64成长、SQLite共同提交及恢复、完整507和重放拒绝；实际19模板中14定义接入、5拒绝，期限资格仍有效 | NOT_OBSERVED；不自动觉醒或完成任务 |
| POTION-RECOVERY | 普通自身HP/MP药剂、异常解除和已证自身临时属性，单次扣除和持久化公共组冷却 | LocalPotion/LocalPvfPotionCatalog；[范围](Modules/Potions.md) | 独立44字节、真实SQLite回滚/重启、TCP包序与重放、实际PVF专项 | NOT_OBSERVED；双击、快捷栏、实际恢复和持续时间由用户验收 |
| GM-PVF-ACQUISITION | 按PVF获取装备、称号、完整装扮/宠物/宠物装备及完整stk来源，包含期限与零耐久武器 | [本地GM](Modules/Gm.md) | 实际PVF的111个传送药剂与多类别TCP保存、期限重放、完整detail和schema26回滚 | NOT_OBSERVED；获取不代表对应使用/穿戴玩法全部实现 |
| POTION-TELEPORT | 490701707瞬间移动药剂的目标资格、一次扣源、落点及10秒冷却共同提交 | [药剂](Modules/Potions.md#瞬间移动药剂) | 独立237字节、真实SQLite回滚/重读、TCP包序与重放 | NOT_OBSERVED；菜单、加载与实际落点由用户验收 |
| APC-ITEM-28 | 8008活动人偶的C44使用准入、一次扣源和15分钟组100冷却，原生5409召唤及已授权APC参与的死亡确认 | LocalPotion；[范围与原生分析边界](Modules/Potions.md#28号活动人偶) | 实际PVF、场景拒绝、SQLite回滚/重连、授权到期与重放；真实TCP覆盖44→39→38/37及未知提交 | NOT_OBSERVED；原生内部生成分支受保护，实际出现、辅助战斗、换房与到期由用户验收 |
| DIRECT-EXP-ITEM | 普通固定、百分比及等级表经验道具，同族111个登记模板 | LocalExperienceItem；[范围](Modules/ExperienceItems.md) | 原生44消费者、三公式、全111资源、真实SQLite回滚/重连、TCP包序与重放 | NOT_OBSERVED；城镇/副本经验条、跨级成长与快捷使用由用户验收 |
| LEVEL-TICKET | 按PVF类型与属性识别的普通升一级券 | LocalLevelTicket；[范围](Modules/LevelTickets.md) | 原生410及完整经验/SP/TP增量回复、扣券/成长/普通外传/冷却共同事务；未知和特殊效果仍拒绝 | NOT_OBSERVED；游戏内升级、数量、外传和重登由用户验收 |
| FATIGUE-ITEM | 有限来源疲劳恢复及按角色/模板的每日使用次数，含魔界100点秘药10164964 | LocalFatigueItem；[范围与计数显示边界](Modules/FatigueItems.md) | 实际PVF、原生507真实TCP、156边界、SQLite共同扣源/恢复/计数、回滚及重连 | NOT_OBSERVED；100点恢复、道具扣除及游戏内提示由用户验收；未接N528全量次数初始化 |
| SKILLS-QUESTS | 普通SP与TP强化技能、快捷栏、城镇与空闲决斗大厅普通自动加点、有限任务/成长及当前副本已完成战斗目标领取 | LocalSkills/LocalQuests；[技能](Modules/Skills.md)、[任务](Modules/Quests.md) | 实际资源、最终资格、材料与奖励事务、永久领取收据；大厅及副本用例覆盖场景限制、回滚、真实TCP和重连 | NOT_OBSERVED；道场专用训练见QUEST-DUEL-TRAINING行 |
| QUEST-PAST | 17级起按当前等级完成过去主线1422/1449；保留已有答案、不补发奖励 | [任务范围与本服政策](Modules/Quests-01.md#完成过去的任务) | 独立协议字段、资源资格、SQLite回滚/恢复和真实TCP状态刷新 | NOT_OBSERVED；确认后任务刷新及重连由用户验收 |
| QUEST-DPL-TICKETS | 频道券完成现存6225～6229；觉醒上篇券完成6413、技能效果及领悟者卷轴，保留二觉阶段 | [完成券兼容范围](Modules/Quests-01.md#任务完成券) | 原生130候选投影、实际PVF、资格/重复拒绝、SQLite扣券与卷轴共同提交/回滚/重连 | NOT_OBSERVED；旧强者之路8725/8726资源缺失，不包含该活动恢复或专属频道玩法 |
| QUEST-EPISODE-ACCEPT | 事件分类6225～6229按前置普通接取；精确旧资源6413兼容缺失前置后接取 | [普通接受资格](Modules/Quests-01.md#目录与接受资格) | 实际PVF、等级/阶段/互斥/顺序拒绝、SQLite接取回滚/重复/重连；不提前发奖或完成目标 | NOT_OBSERVED；普通接取不等于完成券资格，副本流程另行验收 |
| QUEST-DUEL-DIALOGUE | 无双大厅爱莎2670、风铃2671/2675对话确认与领奖 | LocalQuestDuelDialogue/LocalQuests；[范围](Modules/Quests.md) | 实际PVF目标及NPC区域、真实TCP、错误场景拒绝、SQLite回滚、领取防重和重连 | NOT_OBSERVED；不包含后续连续技、对练胜利或秘籍任务 |
| QUEST-DUEL-TRAINING | 风云崛起2672～2674：临时道场技能、连续技12/13、训练80/81/82、秘籍及终点2TP | [任务合同与本服政策](Modules/Quests-01.md#风云崛起第35步)、LocalDuelTrainingSkills/LocalArcade | 精确PVF、独立字节、真实TCP、SQLite共同提交/回滚/重连、永久奖励防重 | NOT_OBSERVED；用户验收三步实际训练和领奖，复制角色选择不属于本次实现 |
| ADVANCEMENT-CORE | 首次转职1880、未觉醒普通分支更换777、三阶段觉醒奖励、100级U64经验、资源技能授予与三觉NPC城镇往返；四轮武斗大会、两种三觉脚本终点；印章按A21参考算法读取本版世界/独立表 | [任务](Modules/Quests.md)、[技能](Modules/Skills.md)、[副本](Modules/Dungeon.md)、[城镇](Modules/Town.md) | 实际16职业/63路线、技能304分支阶段组合；大会领奖/回城、脚本终结及印章叠加拾取的事务/TCP回归（A21适配，不证明官方100抽样一致），实际PVF与Host启动恢复；不代表完整任务链游戏内已通关 | NOT_OBSERVED |
| FATE-CHOICE | 命运的抉择Ⅱ：准入、阵营/增益、节点推进、拾取与收藏、死亡/放弃/回城、结算邮件、阶段礼盒和账号材料兑换 | LocalFate/LocalFateExchange；[命运模块](Modules/Fate.md)、[协议](Protocols/Fate.md)、[资产](Modules/Assets.md) | 原生请求、资源目录、SQLite/TCP、owner隔离、永久收据和重连恢复；明示活动重开政策及未实现物品效果 | UI_PENDING；来源实例已报告阵营/增益、拾取穿戴、回城与奖励邮件可用，未完成五阶段通关；集成分支仍需复测 |
| QUEST-TOWN-RANGE | 城镇范围任务先行回调、合法移动持久到达及离开/重连后领取 | LocalQuestTownRange/LocalEntry/LocalQuests；[合同](Modules/Quests-02.md#城镇范围到达与先行回调) | 原生33单任务增量、位置和进度共同事务、旧hash/owner拒绝及真实TCP/SQLite恢复 | NOT_OBSERVED；3160门前达标、完成提示及后继任务由用户验收 |
| QUEST-MAINLINE-QUESTION | 85级阵营问答3868/3869的五个答案分支及3875后继入口 | LocalQuestQuestions/LocalQuestQuestionModule；[规则](Modules/Quests-04.md#85级阵营问答) | 独立六字节33、Host分流、五种选择的SQLite事务/回滚/重连/领取防重及实际PVF分支 | NOT_OBSERVED；问答菜单、取消和后续剧情由用户验收 |
| QUEST-NPC-RANGE-3162 | 接取「接受考验」、靠近当前场景诺顿后保存到达、正常领取解锁3163 | LocalQuestTownRange/LocalQuestCatalog/TownRouteCatalog；[范围](Modules/Quests-02.md#3162的npc范围条件) | 独立33向量、闭区间与阶段资格、实际PVF绑定、SQLite失败回滚及重连防重 | NOT_OBSERVED；任务文字与NPC13条件存在原资源错配，接取与完成画面由用户验收 |
| QUEST-MAINLINE-CLOSURE | 主线依赖子任务3511/3817/3759/3832、混合前置父任务3492/3494，以及12122通讯器使用与飞艇会面 | LocalQuestChildNpcRanges/LocalQuestMixedDungeonParents/LocalCommunicator；[任务规则](Modules/Quests-04.md#米娅通讯器与主线12122) | 实际PVF资源、独立507字节、SQLite原子提交/回滚/收据/重连与Host发送失败 | NOT_OBSERVED；逐段剧情与通讯器使用由用户验收 |
