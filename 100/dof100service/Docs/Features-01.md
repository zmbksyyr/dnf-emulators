# 功能与验收状态 · 账号、城镇与入口

> 返回索引：[Features.md](Features.md)

| 功能ID | 用例 | 代码入口 | 公共自动验证范围 | 当前候选客户端UI |
| --- | --- | --- | --- | --- |
| ADVENTURE | 账号概览、职业候选、登录代币、宝石兑换和佣兵招募 | LocalAdventureModule、LocalMercenaryCatalog，见[协议](Protocols/AdventureRaid.md) | 进城与查询一致、实际 PVF、扣费回滚、重连与重放 | NOT_OBSERVED，未接派遣或实物宝石库存 |
| RAID-LOBBY | 希洛克和奥兹玛准备区建团、队伍查询、退团 | LocalRaidModule、LocalRaid，见[协议](Protocols/AdventureRaid.md) | 四频道 TCP、等级、入口任务标记、商店查询、重复请求、拒绝开战及返回点保护 | NOT_OBSERVED，未接多人入团、战斗或结算 |
| EMBLEM-COMPOUND | 同品质徽章合成256，包含PVF配置的徽章和碎片奖励 | LocalEmblemCompound；[范围](Modules/SpecialAssets-01.md#徽章合成256) | 独立字节、SQLite回滚/冷重连、真实TCP/重放、未知COMMIT；full实际PVF | NOT_OBSERVED；混合品质未接入 |
| ENTRY-ACCOUNT | 本地账号与频道流程 | ChannelEntry/LocalEntry/LocalEntryModule | 合成资源、真实TCP与SQLite；按交付收据记录实际执行 | NOT_OBSERVED |
| ENTRY-CHARACTER | 名称、16个基础职业及资源支持的转职分支创建、列表、选择和退出 | LocalEntry/LocalEntryPackets | 条件拒绝、提交、回滚、断线和恢复；full逐职业/分支实际PVF建角、重新登录与进城 | NOT_OBSERVED |
| PARTY-LEAVE | 普通城镇自身退队、洞察未开始或已结束的单成员队伍退出及重新建队 | LocalPartyLeave/LocalPartyPackets；[范围](Modules/Entry-01.md#主动退出自身队伍) | 原生正文边界、真实TCP包序、重复/拒绝、持久lease及玩家存档不变 | NOT_OBSERVED；进行中的挑战须先结束，不包含多人或踢人 |
| TOWN-PRESENCE | 同频道同城镇区域多人互见、移动广播、切区/进副本隐藏与回城重入、断线/顶号清理 | LocalPartyWorld/LocalPartyWorldModule；[范围](Modules/Entry-02.md#城镇互见与普通组队) | 合成协议与状态机、真实UDP中继/探测端口、N9多人布局、既有单机零差异 | NOT_OBSERVED；真实双账号客户端画面与移动同步待验收 |
| PARTY-MULTI | 2–4人普通城镇组队：邀请/接受/拒绝、建队重放、踢人、转队长、退队、聊天、血蓝条、UDP中继与端点表 | LocalPartyWorld/LocalPartyWorldModule/LocalPartyUdp；[范围](Modules/Entry-02.md#城镇互见与普通组队) | PartyWorldTests协议/状态/顺序/中继；既有Oculus与原生填充24/24；真实外网TCP待验 | NOT_OBSERVED；共享副本、查看装备、公会、重连保留队伍未接入；多人C15/C16拒绝 |
| ENTRY-DUEL-PREFLIGHT | 决斗场195选择、自由13/排位8独立频道、自动选角与大厅投影 | LocalEntry/LocalChannelCatalog/LocalDuelEntryPackets；[范围](Modules/Entry-01.md#决斗场选择入口) | 独立字节、真实TCP往返/重复/拒绝、旧owner、独立端点和存档位置不变 | NOT_OBSERVED；不包含匹配、对战和结算 |
| SOCIAL-GUILD-ENTRY | 社交窗口、添加好友、队伍搜索与公会宣传栏入口请求 | LocalSocialPackets/LocalSocialModule；[协议](Protocols/Entry-02.md#社交与公会窗口入口) | 成品服同形 C2S 解析；公会 1445/1446/365 回包与 0/308 空状态 | NOT_OBSERVED；好友/组队列表仍无成品服成功样本，公会业务未接入 |
| ENTRY-AI-ARCADE | AI按钮、三档单人原生AI建房/回合/重试/退出 | LocalArcadeModule/LocalArcadeExecutor/LocalArcadeCatalog；[范围](Modules/Entry-01.md#单人ai决斗) | 独立字节、三档TCP、拒绝/重复/旧owner、资源解析及存档零写入 | NOT_OBSERVED；客户端委托战斗，无永久消耗和奖励，不包含玩家匹配 |
| ENTRY-DUEL-PRACTICE | 自由/排位主大厅决斗练习、退出及重入 | LocalArcadeExecutor；[范围](Modules/Entry-01.md#决斗练习) | 两频道真实TCP、完整mode6房间与退出包序、重复/拒绝、任务资格隔离及存档零写入 | NOT_OBSERVED；原生本地练习，无奖励，不要求训练任务 |
| TOWN-38 | 38/0↔38/1、38/0↔38/2、38/0↔38/3↔39/0、任务资格与返回点恢复 | LocalTownRoutes/LocalEntry/Town测试 | 动态回环TCP、原生36拒绝保活、完成态资格、共享状态和事务 | 38/0→38/2已实测；新增桥/贝尔玛尔路线及拒绝画面NOT_OBSERVED，由用户验收 |
| TOWN-SERIA-WARP | 赛丽亚传送阵八选项、比拉谢尔号舰长返回旅馆、五陵117/1返回与重连 | LocalTownRoutes/LocalEntry；[规则](Modules/Town.md#赛丽亚房间传送阵) | 独立原生36字节、XUI等级/任务和矩形、SQLite与真实TCP、重复拒绝与恢复 | 用户确认比拉谢尔号入场及舰长返回旅馆；其余目的地待验 |
| TOWN-DOCK-BOARD | 码头地图与比拉谢尔号控制板的资源目的地城镇切换 | LocalTownRoutes/LocalEntry；[规则](Modules/Town.md#码头地图与比拉谢尔号控制板) | 实际36请求、资源阶段和任务、错误落点拒绝、SQLite真实TCP重复与重连 | 客户端修复后待验；特殊频道切换及对应玩法另行验收 |
| TOWN-WEST-COAST | 39/0↔40/0、西海岸全声明区域资格与40/3↔40/7、共用房间和完整返回点 | LocalTownRoutes/TownRouteCatalog/LocalEntry；[规则与边界](Modules/Town.md#西海岸道路与共用房间) | PVF目录、真实TCP和SQLite、重复拒绝保活及重连 | NOT_OBSERVED；3160→3161任务资格保留，选图仍独立验收 |
| TOWN-CATALOG | 全town索引/base/phase图的普通与动画道路、AND/OR/关闭条件和匹配房间入口 | TownRouteCatalog；[缺口与事件边界](Modules/Town.md#剧情地图特殊入口与具体缺口) | 92town/462area盘点、457可读base、601probe、全目录规则及实际PVF与代表TCP | NOT_OBSERVED；缺图、off/in-progress、频道模式、事件差异及其他传送类型明确保留，不能报告全部传送完成 |
