using System.Globalization;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 2026-12-23 s205 宇宙之眼的源助力自选礼盒（7750）规则常量 + 奖池（s207b 起 = 166 件史诗，原 288 件含稀有/神器）。
///   兑换：赛丽亚物品店 888 个「宇宙之眼」（3216）→ 1 个礼盒（PVF [need material] 3216 888）。
///   开启：右键礼盒 → CMD47 服务端只置 cosmoPending（不扣盒）→ 内辅 act8qol 轮询 cosmo_peek 自动弹出
///         「宇宙之眼的源助力自选礼盒」窗（cosmo_status 下发本表）→ 玩家自选 1 件 → cosmo_apply →
///         /gm qol cosmo idx=N → 扣 1 个礼盒并发放所选物品（自选，不是随机）。
///   奖池口径：1~60 级、PVF 全量引用扫描「未被 etc/stk/quest/dgn/map/mob/shop/npc 引用」的
///         稀有(2) / 神器(3) / 史诗(4) 装备与称号（= 无法从副本、深渊/深渊APC、商城、商城礼包等常规途径获得）。
///   排序：稀有度从高到低 → 需求等级升序 → 道具 id 升序；内辅列表序号 idx 即本表下标。
///   s207：7750 改为「宇宙之眼的源助力袖珍罐」——200 宇宙之眼兑换、右键随机抽取（[legacy] 罐，CMD29 LOTTERY），
///         s207b：奖池按用户要求去掉稀有/神器，只保留史诗，本表 166 件史诗、每件均等 1/166（LotteryHandlers 对 source==BoxId 调 Roll()）；
///         原内辅 cosmoPending 自选路径不再使用（InventoryHandlers 7750 分支已撤）。
/// </summary>
public static class QolCosmoBoxRules
{
    public const uint BoxId = 7750;
    public const uint EyeId = 3216;
    public const int NeedEyes = 200;

    /// <summary>s207b：随机抽取一件（166 件史诗均等 1/166）。返回 LotteryChoice（item, count=1）。</summary>
    public static LotteryChoice Roll()
    {
        Entry e = Pool[Random.Shared.Next(Pool.Length)];
        return new LotteryChoice(e.Id, 1u, 1u, 0u);
    }

    public sealed class Entry
    {
        public uint Id;
        public string Name = string.Empty;
        public byte Rarity;   // 2 稀有 / 3 神器 / 4 史诗
        public byte Level;    // [minimum level]
        public byte Kind;     // 0 装备 / 1 称号
    }

    public static readonly Entry[] Pool =
[
        new Entry { Id = 27546u, Name = "(旧) 邪龙魔剑", Rarity = 4, Level = 1, Kind = 0 },
        new Entry { Id = 33055u, Name = "(旧) 却邪战矛", Rarity = 4, Level = 5, Kind = 0 },
        new Entry { Id = 33956u, Name = "(旧) 埃兹拉庞德的预知", Rarity = 4, Level = 5, Kind = 0 },
        new Entry { Id = 10114u, Name = "(旧) 银月少女T恤衫", Rarity = 4, Level = 10, Kind = 0 },
        new Entry { Id = 12112u, Name = "(旧) 银月少女短裙", Rarity = 4, Level = 10, Kind = 0 },
        new Entry { Id = 14102u, Name = "(旧) 银月少女围巾", Rarity = 4, Level = 10, Kind = 0 },
        new Entry { Id = 16088u, Name = "(旧) 银月少女腰带", Rarity = 4, Level = 10, Kind = 0 },
        new Entry { Id = 18093u, Name = "(旧) 银月少女长靴", Rarity = 4, Level = 10, Kind = 0 },
        new Entry { Id = 29093u, Name = "(旧) 碎霸手套", Rarity = 4, Level = 10, Kind = 0 },
        new Entry { Id = 33355u, Name = "(旧) 月牙龙骨棍", Rarity = 4, Level = 10, Kind = 0 },
        new Entry { Id = 35053u, Name = "(旧) 苍天圣芒十字架", Rarity = 4, Level = 10, Kind = 0 },
        new Entry { Id = 14881u, Name = "(旧) 黑檀木护肩", Rarity = 4, Level = 15, Kind = 0 },
        new Entry { Id = 18887u, Name = "(旧) 黑檀木凉鞋", Rarity = 4, Level = 15, Kind = 0 },
        new Entry { Id = 27092u, Name = "(旧) 碎风乱波剑", Rarity = 4, Level = 15, Kind = 0 },
        new Entry { Id = 27690u, Name = "(旧) 屠戮之刃", Rarity = 4, Level = 15, Kind = 0 },
        new Entry { Id = 31094u, Name = "(旧) 邪灵猎魔者", Rarity = 4, Level = 15, Kind = 0 },
        new Entry { Id = 33360u, Name = "(旧) 格雷安的战棍", Rarity = 4, Level = 15, Kind = 0 },
        new Entry { Id = 39393u, Name = "(旧) 暴躁铁拳", Rarity = 4, Level = 15, Kind = 0 },
        new Entry { Id = 10493u, Name = "(旧) 青龙啸月胸甲", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 12492u, Name = "(旧) 青龙啸月绑腿", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 14481u, Name = "(旧) 青龙啸月护肩", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 14897u, Name = "杰诺的诅咒头盔", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 18488u, Name = "(旧) 青龙啸月长靴", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 20111u, Name = "(旧) 大地之灵项链", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 24119u, Name = "刹秦的一龙珠戒指", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 27093u, Name = "(旧) 炙炎梵天剑", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 27692u, Name = "(旧) 十字斩刀 - 者", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 27990u, Name = "(旧) 地狱邪目", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 29993u, Name = "(旧) 飞龙幻影棍", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 31689u, Name = "(旧) 雷神闪影弩", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 33056u, Name = "(旧) 赤龙守护矛", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 33356u, Name = "(旧) 圣使锁魂棍", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 35651u, Name = "(旧) 古古莱恩的石晶图腾", Rarity = 4, Level = 20, Kind = 0 },
        new Entry { Id = 18883u, Name = "(旧) 彼斯科的寒光长靴", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 22103u, Name = "(旧) 库拉德的魔眼手镯", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 24109u, Name = "(旧) 火精灵之戒", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 24111u, Name = "(旧) 光精灵之戒", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 24112u, Name = "(旧) 暗精灵之戒", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 28264u, Name = "(旧) 天行者", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 31092u, Name = "(旧) 凯丽的念影左轮", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 31392u, Name = "(旧) 苍穹刺客", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 32292u, Name = "(旧) 破极卸甲手炮", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 33655u, Name = "(旧) 切希尔笑脸猫", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 35054u, Name = "(旧) 堕落骑士十字架", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 35351u, Name = "(旧) 虚祖的驱魔珠", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 35652u, Name = "(旧) 罗特斯的触须", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 36251u, Name = "(旧) 萨巫塔的战斧", Rarity = 4, Level = 25, Kind = 0 },
        new Entry { Id = 10116u, Name = "(旧) 希曼的影舞衬衫", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 10889u, Name = "(旧) 地灵绝魂胸甲", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 10891u, Name = "(旧) 极拳胸甲", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 11287u, Name = "(旧) 玄武护魂胸甲", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 12114u, Name = "(旧) 希曼的影舞绑腿", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 12889u, Name = "(旧) 地灵绝魂绑腿", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 13287u, Name = "(旧) 玄武护魂绑腿", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 14882u, Name = "(旧) 暗黑骷髅头盔", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 15278u, Name = "(旧) 玄武护魂肩甲", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 16879u, Name = "(旧) 地灵绝魂腰带", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 18096u, Name = "(旧) 希曼的影舞长靴", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 19283u, Name = "(旧) 盖天战靴", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 20106u, Name = "(旧) 苍穹之影", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 27097u, Name = "(旧) 万剑之王 - 西方之焰", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 27691u, Name = "(旧) 鬼印杀", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 27992u, Name = "(旧) 树魔的巨蟒槌", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 29094u, Name = "(旧) 血祭手套", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 29991u, Name = "(旧) 风神映月棍", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 31393u, Name = "(旧) 绝杀 - 响尾蛇", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 32289u, Name = "(旧) 碎空魔炎", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 33656u, Name = "(旧) 落炎魔杖", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 35352u, Name = "(旧) 米兰的墨珠", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 36252u, Name = "(旧) 落星战斧", Rarity = 4, Level = 30, Kind = 0 },
        new Entry { Id = 15281u, Name = "(旧) 树魔的野熊头盔", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 17279u, Name = "(旧) 树魔的野熊腰带", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 20107u, Name = "(旧) GBL教圣祭项坠", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 22104u, Name = "(旧) GBL教圣祭手镯", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 24106u, Name = "(旧) GBL教圣祭之戒", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 29691u, Name = "(旧) 鲁尔的天目爪", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 33057u, Name = "(旧) 净魂战矛", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 33357u, Name = "(旧) 缠龙圆舞棍", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 33957u, Name = "(旧) 魔女的花妖法杖", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 35055u, Name = "(旧) 神圣的浪人十字架", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 35653u, Name = "(旧) 班图族的五行图腾", Rarity = 4, Level = 35, Kind = 0 },
        new Entry { Id = 10887u, Name = "(旧) 邪龙的脊骨胸甲", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 11288u, Name = "(旧) 承天迫击战甲", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 11656u, Name = "(旧) 幽冥玄铁胸甲", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 12887u, Name = "(旧) 邪龙的脊骨胫甲", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 13288u, Name = "(旧) 伏虎胫甲", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 14482u, Name = "(旧) 吞灵者的火龙肩甲", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 14878u, Name = "(旧) 邪龙的脊骨肩甲", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 15652u, Name = "(旧) 幽冥玄铁头盔", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 16091u, Name = "(旧) 幽灵穿云腰带", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 16481u, Name = "(旧) 吞灵者的火龙腰带", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 16878u, Name = "(旧) 邪龙的脊骨腰带", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 17651u, Name = "(旧) 幽冥玄铁腰带", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 18097u, Name = "(旧) 幽灵穿云长靴", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 18114u, Name = "特里斯家族的长靴", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 18489u, Name = "(旧) 吞灵者的火龙长靴", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 18884u, Name = "(旧) 邪龙的脊骨长靴", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 20108u, Name = "(旧) 波动之魅", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 24107u, Name = "(旧) 引燃者之戒", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 27549u, Name = "(旧) 地灵绝魂剑", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 27550u, Name = "(旧) 子午七星剑", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 27693u, Name = "(旧) 十字斩刀 - 斗", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 27993u, Name = "(旧) 幽灵幻影槌", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 29096u, Name = "(旧) 拉比纳的雪狼手套", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 29992u, Name = "(旧) 雷霆惊日棍", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 31391u, Name = "(旧) 枪械之神 - 闪", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 31692u, Name = "(旧) 无轩之湮魄", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 32291u, Name = "(旧) 地灵绝魂炮", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 32293u, Name = "(旧) 遗忘男爵", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 33058u, Name = "(旧) 地灵绝魂矛", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 33358u, Name = "(旧) 贤者屠魔棍", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 33359u, Name = "(旧) 破极卸刃棍", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 35654u, Name = "(旧) 地灵绝魂图腾", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 36253u, Name = "(旧) 牛头械王的巨斧", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 39395u, Name = "(旧) 耀日雷旋臂铠", Rarity = 4, Level = 40, Kind = 0 },
        new Entry { Id = 10888u, Name = "(旧) 斯扎克的防御胸甲", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 12113u, Name = "(旧) 天翎逐月长裤", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 12888u, Name = "(旧) 斯扎克的防御胫甲", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 14103u, Name = "(旧) 天翎逐月护肩", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 14879u, Name = "(旧) 斯扎克的防御肩甲", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 16089u, Name = "(旧) 天翎逐月腰带", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 16107u, Name = "特里斯家族的腰带", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 18094u, Name = "(旧) 天翎逐月长靴", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 20109u, Name = "(旧) 史苏克的四滴眼泪", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 20117u, Name = "麻痹心脏的常春藤项链", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 22106u, Name = "(旧) 史苏克的三滴眼泪", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 24108u, Name = "(旧) 史苏克的一滴眼泪", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 24121u, Name = "重量分流之戒", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 28265u, Name = "(旧) 天脊乾坤剑", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 29097u, Name = "(旧) 玄冰散灵", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 29693u, Name = "(旧) 魔女残影爪", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 30264u, Name = "(旧) 鲁格的玄冰拳套", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 33657u, Name = "(旧) 精灵之语", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 35056u, Name = "(旧) 无轩之净魄", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 35354u, Name = "(旧) 血影杀戮珠", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 36254u, Name = "(旧) 破极卸甲战斧", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 2680023u, Name = "(旧) 玄冰散灵", Rarity = 4, Level = 45, Kind = 0 },
        new Entry { Id = 10118u, Name = "(旧) 艾丽丝的貂绒长袍", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 10892u, Name = "(旧) 瞬狱胸甲", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 11291u, Name = "(旧) 狂龙赫斯的龙骨胸甲", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 12116u, Name = "(旧) 尼巫的索菲短裙", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 13291u, Name = "(旧) 狂龙赫斯的龙骨胫甲", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 16092u, Name = "(旧) 莫妮卡的复古腰带", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 18098u, Name = "(旧) 凯蒂的魔道短靴", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 20112u, Name = "(旧) 疯狂伊凡的召唤", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 20113u, Name = "(旧) 罗特斯之心", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 20116u, Name = "刹秦的六龙珠项链", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 22108u, Name = "(旧) 罗特斯之触", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 24113u, Name = "(旧) 嗜灵之戒", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 24114u, Name = "(旧) 罗特斯之眼", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 27694u, Name = "(旧) 十字斩刀 - 闪", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 27695u, Name = "(旧) 血舞旋月刀", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 28266u, Name = "(旧) 无轩之散魄", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 28267u, Name = "(旧) 千年之光", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 29098u, Name = "(旧) 千莲护元", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 29099u, Name = "(旧) 飞龙裂日手套", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 29694u, Name = "(旧) 无轩之斩魄", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 29994u, Name = "(旧) 武神断魔棍", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 33059u, Name = "(旧) 焰纹封魔戟", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 33362u, Name = "(旧) 无轩之幻魄", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 33658u, Name = "(旧) 鲁乌格的伏虎魔杖", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 33959u, Name = "(旧) 威利的戒言法杖", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 35057u, Name = "(旧) 悍不畏死之勇气", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 35355u, Name = "(旧) 七龙拱月珠", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 35655u, Name = "(旧) 波尔克因 - 战狼", Rarity = 4, Level = 50, Kind = 0 },
        new Entry { Id = 36255u, Name = "(旧) 泰坦的疾风战斧", Rarity = 4, Level = 50, Kind = 0 },
    ];

    /// <summary>奖池全量字符串（; 分隔，顺序与 Pool 一致）：内辅 cosmo_status 直接下发。</summary>
    public static readonly string IdsCsv;
    public static readonly string NamesCsv;
    public static readonly string RarsCsv;
    public static readonly string LvsCsv;
    public static readonly string KindsCsv;

    static QolCosmoBoxRules()
    {
        var sbIds = new StringBuilder();
        var sbNames = new StringBuilder();
        var sbRars = new StringBuilder();
        var sbLvs = new StringBuilder();
        var sbKinds = new StringBuilder();
        for (int i = 0; i < Pool.Length; i++)
        {
            if (i > 0) { sbIds.Append(';'); sbNames.Append(';'); sbRars.Append(';'); sbLvs.Append(';'); sbKinds.Append(';'); }
            Entry e = Pool[i];
            sbIds.Append(e.Id.ToString(CultureInfo.InvariantCulture));
            sbNames.Append(e.Name);
            sbRars.Append(e.Rarity.ToString(CultureInfo.InvariantCulture));
            sbLvs.Append(e.Level.ToString(CultureInfo.InvariantCulture));
            sbKinds.Append(e.Kind.ToString(CultureInfo.InvariantCulture));
        }
        IdsCsv = sbIds.ToString();
        NamesCsv = sbNames.ToString();
        RarsCsv = sbRars.ToString();
        LvsCsv = sbLvs.ToString();
        KindsCsv = sbKinds.ToString();
    }
}
