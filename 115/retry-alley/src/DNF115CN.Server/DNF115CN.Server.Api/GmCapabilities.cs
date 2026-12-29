using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Server.Api;

public static class GmCapabilities
{
	public const string NotImplementedReason = "115CN 服务端尚未实现该用例";

	public static readonly IReadOnlyList<GmCapability> All = new global::_003C_003Ez__ReadOnlyArray<GmCapability>(new GmCapability[49]
	{
		new GmCapability("account.list", "账号", "账号列表", "GET", "/accounts", Implemented: true, "只读"),
		new GmCapability("account.cash", "账号", "点券充值", "POST", "/accounts/{id}/cash", Implemented: true, "复用带凭据的一次性入账用例，同一请求 ID 重发不会重复到账；**只充值，不提供任意覆写余额**"),
		new GmCapability("account.material", "账号", "晶块 / 灵魂覆写", "POST", "/accounts/{id}/material", Implemented: true, "已确认 17 类共享余额的绝对赋值；写入前先归并背包里的遗留同类物品"),
		new GmCapability("account.progress", "账号", "冒险团等级", "POST", "/accounts/{id}/progress", Implemented: true, "按 PVF 换算，保留角色贡献与已消费余额"),
		new GmCapability("account.honor", "账号", "荣誉等级", "POST", "/accounts/{id}/honor", Implemented: true, "单机独立账号荣誉，非赛季等级"),
        new GmCapability("character.guild-honor", "角色", "公会荣誉点数", "POST", "/characters/{id}/guild-honor", Implemented: true, "单角色荣誉余额"),
        new GmCapability("character.oath", "角色", "迷雾誓约", "POST", "/characters/{id}/oath", Implemented: true, "校验已装备誓约与 PVF 节点"),
        new GmCapability("account.cargo", "账号", "个人 / 账号金库", "GET", "/accounts/{id}/cargo", Implemented: true, "完整实例存取与重登恢复；GM容量、排序、转移和金币存取要求账号所有角色离线、GUID防重与版本校验"),
		new GmCapability("storage.capacity", "仓库", "容量管理", "POST", "/accounts/{id}/cargo/capacity", Implemented: true, "管理赋值，非购买扩容；CN档位校验，缩容不丢物品，账号金币上限按当前PVF"),
		new GmCapability("storage.move", "仓库", "仓库物品转移", "POST", "/accounts/{id}/cargo/move", Implemented: true, "复用游戏内C19事务、绑定与堆叠规则"),
		new GmCapability("storage.sort", "仓库", "仓库排序", "POST", "/accounts/{id}/cargo/sort", Implemented: true, "保留全部实例字段；客户端C20使用CN已核验的长度前缀及protobuf回应"),
		new GmCapability("storage.gold", "仓库", "账号金库存取金币", "POST", "/accounts/{id}/cargo/gold", Implemented: true, "角色钱包与账号金库同事务转移，不增发金币"),
		new GmCapability("character.list", "角色", "角色列表", "GET", "/characters", Implemented: true, "只读"),
		new GmCapability("character.rename", "角色", "角色改名", "POST", "/characters/{id}/name", Implemented: true, "校验重名、字节数、命名规则和保护期"),
		new GmCapability("character.level", "角色", "等级 / 经验", "POST", "/characters/{id}/level", Implemented: true, "按同版本 character/exptable.tbl 换算成该等级的最低经验后绝对赋值；不发任何奖励"),
		new GmCapability("character.growtype", "角色", "转职 / 觉醒", "POST", "/characters/{id}/growtype", Implemented: true, "按当前PVF分支/觉醒阶段与等级校验；实际变化时原子清理两页技能，重入按PVF初始化"),
		new GmCapability("character.unlock", "角色", "解锁特殊装备槽", "POST", "/characters/{id}/unlock-special-slots", Implemented: true, "按115CN已确认的辅助装备、魔法石、耳环位标志解锁，保留其他位"),
		new GmCapability("character.customization", "角色", "增加技能定制点", "POST", "/characters/{id}/add-customization", Implemented: true, "按115CN五槽上限与当前解锁等级校验，持久化且GUID防重"),
		new GmCapability("character.expertjob", "角色", "副职业", "POST", "/characters/{id}/expertjob", Implemented: true, "按 PVF 校验等级与机器；营业中禁止修改"),
		new GmCapability("character.sptp", "角色", "SP / 技能定制点", "POST", "/characters/{id}/add-sp", Implemented: true, "持久化额外SP与115CN技能定制点；GUID防重，定制点不是旧版本TP"),
		new GmCapability("character.stats", "角色", "基础属性表", "GET", "/characters/{id}/stats", Implemented: true, "逐职业、分支、等级按当前PVF计算，不包含装备与被动加成"),
		new GmCapability("inventory.view", "背包", "背包查看", "GET", "/characters/{id}/inventory", Implemented: true, "只读，含共享材料与金币"),
		new GmCapability("inventory.delete", "背包", "单件删除", "POST", "/characters/{id}/inventory-delete", Implemented: true, "离线、完整存档版本校验、同事务删除实例和外观关系并保留操作凭据"),
		new GmCapability("inventory.clear", "背包", "清空分类", "POST", "/characters/{id}/inventory-delete", Implemented: true, "精确提交当前分类的实例ID；整批同事务，全有或全无"),
		new GmCapability("inventory.gold", "背包", "金币覆写", "POST", "/characters/{id}/gold", Implemented: true, "钱包绝对赋值，重放幂等；上限是存档里的 u32"),
		new GmCapability("give.search", "发放", "物品查询", "GET", "/items", Implemented: true, "ID、脚本引用与中文名检索"),
		new GmCapability("give.mail", "发放", "物品发放", "POST", "/mail", Implemented: true, "浏览页每行「发放」直接开发放对话框，确认即发；走既有邮件事务，在线角色可直接领取"),
		new GmCapability("give.browse", "发放", "分类浏览 / 筛选 / 分页", "GET", "/items/browse", Implemented: true, "按种类、类型、职业、品质、等级区间筛选；职业按 [usable job] 标签命中该职业或通用的 [all]；品质名取客户端 common_rarity 表"),
		new GmCapability("give.categories", "发放", "分类 / 品质 / 职业清单", "GET", "/items/categories", Implemented: true, "全部来自派生物品索引里真实出现的取值，前端不另写一份"),
		new GmCapability("give.equipment", "发放", "强化 / 增幅", "POST", "/mail", Implemented: true, "发放对话框里填 reinforce(0-31) 与 amplifyType(1 异次元体力 2 异次元精神 3 异次元力量 4 异次元智力，名称取客户端串表 <20::amplify_*>，不是 amplifyitem.etc 里的内部旧名)，随邮件附件一起入库。目标部位、稀有度、最低等级与属性编号走游戏内增幅的同一份规则（amplifyitem.etc），增幅数值也由 PVF 算出，**不接受任意覆写**"),
		new GmCapability("give.refine", "发放", "武器锻造", "POST", "/mail", Implemented: true, "forging 等级与武器资格按当前 PVF 校验；完整实例随邮件保存，穿戴后投影锻造效果，名望按对应强化等级与强化/增幅取较大值。目录未加载时不开放发放"),
		new GmCapability("give.package", "发放", "礼包组成 / 整套发放", "GET", "/items/{item}/package", Implemented: true, "[package data] 的固定内容与 [booster selection] 的可选搭配；一组就是游戏里能选的一整套。[booster] 与 [cera booster] 用的是另一种未核对的布局，不提取（共 131 件）"),
		new GmCapability("give.preview", "发放", "悬停说明", "GET", "/items/{item}/preview", Implemented: true, "分类、品质、等级、职业加 PVF 脚本里确有的说明段落（已展开串表）。不计算最终面板属性：成长装备、随机词条与套装效果要由战斗计算决定，算出来的会是假的"),
		new GmCapability("give.containers", "发放", "所属礼包反查", "GET", "/items/{item}/containers", Implemented: true, "这件物品出现在哪些礼包的组成里"),
		new GmCapability("give.set", "发放", "同组装扮查询", "GET", "/items/{item}/set", Implemented: true, "按 [part set index] 加同一适用职业收窄。该编号是主题家族（多职业 × 多款式），**不是一套**；要一整套请用「礼包组成」"),
		new GmCapability("give.icon", "发放", "物品图标", "GET", "/items/{item}/icon", Implemented: true, "客户端 IMG 表原样收录，服务端按帧解码；本客户端缺失的 25 张表显示占位"),
		new GmCapability("give.direct", "发放", "直写背包", "POST", "/characters/{id}/inventory/grant", Implemented: false, "本项目不提供该路径：GM 不在线直改玩家物品表，发放一律走邮件事务"),
		new GmCapability("mail.list", "邮箱", "邮件记录", "GET", "/mail", Implemented: true, "含已领取与已撤销"),
		new GmCapability("mail.cancel", "邮箱", "撤销未领取附件", "POST", "/mail/cancel", Implemented: true, "保留发放凭据，不重复发货"),
		new GmCapability("mail.cancel-batch", "邮箱", "批量撤销 / 清空待领取", "POST", "/mail/cancel-batch", Implemented: true, "整批同一事务，保留 gm_mail_request 凭据；已领取与已撤销的不受影响"),
		new GmCapability("mail.delete", "邮箱", "删除邮件记录", "POST", "/characters/{id}/mail-delete", Implemented: true, "墓碑隐藏记录并撤销未领附件，保留发放与领取凭据，重放不会再次发货"),
		new GmCapability("quest.list", "任务", "任务状态", "GET", "/characters/{id}/quests", Implemented: true, "只读，进行中与已完成"),
		new GmCapability("quest.accept", "任务", "接受任务", "POST", "/characters/{id}/quests/{quest}/accept", Implemented: true, "按当前PVF校验职业、序章、等级、前置与冲突，使用通用任务目标处理器的支持范围"),
		new GmCapability("quest.ready", "任务", "标记可交", "POST", "/characters/{id}/quests/{quest}/ready", Implemented: true, "清零目标计数，玩家回城正常交付即可拿到真实奖励"),
		new GmCapability("quest.complete", "任务", "完成当前主线任务", "POST", "/characters/{id}/complete-quest", Implemented: true, "按PVF校验当前等级及以下的主线与真实前置、职业和冲突；仅完成标记，不发奖励"),
		new GmCapability("quest.chain", "任务", "完成当前及低等级主线", "POST", "/characters/{id}/complete-main-quests", Implemented: true, "复用任务手册规划：重复扫描至不动点，不越过职业、前置或冲突，不发奖励"),
		new GmCapability("titlebook.list", "成就", "称号簿", "GET", "/characters/{id}/titlebook", Implemented: true, "角色概览只读，区分登记和簿内实物；不发放、不整理。"),
		new GmCapability("achievement.list", "成就", "成就", "GET", "/characters/{id}/achievements", Implemented: true, "角色概览按所属账号只读进度、已领档数和积分；未启用的存档不初始化。"),
		new GmCapability("wardrobe.lab", "时装", "试衣间与分层预览", "GET", "/wardrobe", Implemented: false, "图层命名已能从 [variation]+[layer variation] 推出（如 393 + cap_a → sm_cap39300a.img），但合成一个人物还缺：图层 z 序语义、_mask 与调色板规则、ANI 帧表、各职业基础体型图层。这些没有 115CN 依据，合出来极可能是错的，因此不做——宁可没有预览，也不给一张错的")
	});

	public static IEnumerable<GmCapability> Unimplemented => All.Where((GmCapability c) => !c.Implemented);
}
