namespace Citris60.Server;

/// <summary>
/// 发布版 V（原版纯净版）编译开关：由 csproj 属性 VanillaEdition=true 定义 VANILLA。
/// 对照发布版 V1.0（魔改版）：V 版不提供 MOD 开关、不开放 ACT8 原版之外的隐藏副本，
/// GM 活动目录只保留 ACT8 原版客户端登记且有官方名称的游戏活动（31 个中剔除被魔改复用/带专属魔改面板的 8 个）。
/// </summary>
public static class Edition
{
#if VANILLA
    public const bool Vanilla = true;
#else
    public const bool Vanilla = false;
#endif

    /// <summary>V 版 GM 活动目录（ACT8 原版游戏活动，名称取自客户端 dnf.str 横幅文案）。</summary>
    public static readonly (ushort Id, string Name, string Desc, ushort DefaultParameter, string ParamText, string Summary)[] VanillaActivities =
    [
        (1, "无限疲劳值", "进副本不消耗疲劳值，经验照常结算", 0, "", "无限疲劳，畅爽刷图！活动期间进入副本不消耗疲劳值，经验与掉落照常结算。"),
        (2, "最大疲劳值", "全角色最大疲劳值 +参数（默认 156）", 156, "疲劳上限加成 1-300", "疲劳上限提升！活动期间全角色最大疲劳值增加，刷图更尽兴。"),
        (3, "加倍经验值", "击杀 / 通关经验 +参数%（默认 100%）", 100, "经验加成 %", "升级加速！活动期间击杀怪物与通关结算均可获得额外经验。"),
        (4, "复活币每日赠送", "每日免费复活币可领至 参数 个（默认 3）", 3, "每日上限 1-10", "活动期间每天可免费领取复活币，角色倒下时可使用复活币原地复活。"),
        (5, "新建角色赠送物品", "新建角色赠送复活币×参数（默认 3）+ 10,000 金币", 3, "复活币数量 1-10", "新手福利！活动期间新建角色将收到新人礼包。"),
        (6, "引导频道", "指定频道内通关经验 +参数%（默认 20%）", 20, "经验加成 %", "频道集结，经验飙升！活动期间在引导频道通关副本可获得额外经验加成。"),
        (7, "物品掉落率提升", "掉落判定概率 ×参数（默认 1，即 1 倍）", 1, "掉率倍率", "活动期间怪物掉落物品的概率提升，装备、材料与消耗品更易掉落。"),
        (8, "PVP 排名", "决斗场胜利额外 +参数 胜点（默认 2）", 2, "胜利胜点 1-20", "决斗场热血对决！活动期间取得胜利可在原有胜点之外额外获得胜点。"),
        (10, "网吧无限疲劳值", "网吧用户进入地下城不消耗疲劳值", 0, "", "网吧无限疲劳！活动期间进入副本不消耗疲劳值。"),
        (13, "继续投币", "每日免费复活币可领至 参数 个（默认 1）", 1, "每日上限 1-10", "继续投币！活动期间每日可免费领取复活币。"),
        (15, "疯狂疲劳值（燃烧疲劳）", "累计疲劳触发阶段经验加成（燃烧疲劳）", 0, "", "疲劳燃烧，经验狂飙！活动期间疲劳值燃烧阶段触发额外经验加成。"),
        (17, "商城奖励", "点券商城消费按 参数% 返还点券（默认 5%）", 5, "返还比例 %", "消费有回馈！活动期间在点券商城消费可按比例获得点券返还。"),
        (19, "黄金卡牌活动", "通关结算的黄金翻牌免费", 0, "", "翻牌不花金币！活动期间通关结算时的黄金翻牌免费。"),
        (25, "快速组队奖励经验", "2 人及以上组队时经验 +参数%（默认 20%）", 20, "经验加成 %", "组队出击，经验加倍！活动期间 2 人及以上组队通关可获得额外经验。"),
        (32, "武侠剧 - 实战格斗家的规则活动", "决斗场胜利额外 +参数 胜点（默认 1）", 1, "胜利胜点 1-20", "以武会友！活动期间在决斗场获胜可额外获得胜点奖励。"),
        (33, "公会战活动", "通关发放的公会经验 +参数%（默认 50%）", 50, "公会经验加成 %", "公会成长加速！活动期间通关副本发放的公会经验提升。"),
        (36, "黄金哥布林", "副本房间乱入活动怪物（黄金哥布林）", 0, "", "黄金哥布林出没！活动期间副本房间内会随机乱入黄金哥布林。"),
        (38, "免费创建公会", "创建公会手续费为 0 金币", 0, "", "召集伙伴，建立公会！活动期间创建公会免收金币手续费。"),
        (39, "死亡/迷妄之塔胜点活动", "亡者峡谷塔 APC 胜点 +参数%（默认 50%）", 50, "胜点加成 %", "勇闯亡者峡谷！活动期间挑战死亡之塔、迷妄之塔可获得额外胜点。"),
        (40, "COF 指数活动", "通关经验的 COF 指数惩罚减免 参数%（默认 50%）", 50, "减免 %", "组队带新更划算！活动期间 COF 指数造成的经验惩罚降低。"),
        (41, "角色活动", "当日指定职业角色每消耗 30 点疲劳邮件发奖", 6, "当日职业 0-6（6=全职业）", "角色专属好礼！活动期间当日指定职业角色消耗疲劳可分阶段领取奖励。"),
        (42, "禁止街头争霸活动", "决斗场胜利的决斗经验 +参数%（默认 50%）", 50, "决斗经验加成 %", "决斗场风云再起！活动期间决斗场获胜可额外获得决斗经验。"),
        (53, "与圣职者组队", "队伍中有圣职者时经验 +参数%（默认 20%）", 20, "经验加成 %", "与圣光同行！活动期间与圣职者组队通关，全队可获得额外经验。"),
    ];

    public static bool IsVanillaActivity(ushort id)
    {
        foreach (var a in VanillaActivities)
            if (a.Id == id) return true;
        return false;
    }

    public static string VanillaName(ushort id)
    {
        foreach (var a in VanillaActivities)
            if (a.Id == id) return a.Name;
        return string.Empty;
    }

    public static string VanillaDesc(ushort id)
    {
        foreach (var a in VanillaActivities)
            if (a.Id == id) return a.Desc;
        return string.Empty;
    }

    public static ushort VanillaDefaultParam(ushort id)
    {
        foreach (var a in VanillaActivities)
            if (a.Id == id) return a.DefaultParameter;
        return 0;
    }

    public static string VanillaParamText(ushort id)
    {
        foreach (var a in VanillaActivities)
            if (a.Id == id) return a.ParamText;
        return string.Empty;
    }

    public static string VanillaSummary(ushort id)
    {
        foreach (var a in VanillaActivities)
            if (a.Id == id) return a.Summary;
        return string.Empty;
    }
}
