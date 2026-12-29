namespace Citris60.Server;

/// <summary>
/// 2026-12-23 s206 宇宙之眼的庇佑袖珍罐（7751）规则常量 + 精确权重表。
///   兑换：赛丽亚物品店 60 个「宇宙之眼」（3216）→ 1 个罐（PVF [need material] 3216 60）。
///   开启：PVF `[legacy]` 罐（右键 CMD29 LOTTERY）→ LotteryHandlers.Handle_LOTTERY。
///   权重：PVF [int data] 只能写 100000 整数权重，表示不了 0.000001% 档（100000×0.000001% = 0.001 权重）；
///         故 7751 的抽取改走本表 10^10 权重（0.000001% = 100 权重，2.999999% = 299999900 权重）；
///         PVF 里的 [int data] 只是同清单的 100000 近似表（让 LotteryRules.ReadLotteryRule 判规则有效）。
///   8 档概率（合计 100%）：
///     30%   藤蔓种子、哥布林地雷2、哥布林地雷3、哥布林地雷4
///     30%   无限猫头鹰、昌盛之红色旗帜、繁荣之金色旗帜
///     20%   17 种 COS 变身道具
///     10%   混沌王牌 6 种稀有品质无限消耗品
///     5%    戮蛊的蛹、大地之神的愤怒、子弹霸体
///     2%    混沌王牌·魔剑阿波菲斯、成长之幸运光环、财富之幸运光环、成功之幸运光环
///     0.000001%  服务器喇叭 (GM) 1120
///     2.999999%  GM 工具专用消耗品 28 件（PVF 全量引用扫描：无任何常规获取途径的消耗品，去掉复活币 42）
///   无限霸体药水 7748 不在奖池内。
/// </summary>
public static class QolBlessPotRules
{
    public const uint BoxId = 7751;
    public const uint EyeId = 3216;
    public const int NeedEyes = 60;
    /// <summary>权重分母：10^10 = 100%，最小步进 = 0.00000001%</summary>
    public const ulong TotalWeight = 10_000_000_000UL;

    public readonly struct Entry
    {
        public readonly uint Item;
        public readonly uint Count;
        public readonly ulong Weight;
        public Entry(uint item, uint count, ulong weight) { Item = item; Count = count; Weight = weight; }
    }

    public static readonly Entry[] Table =
    [
        new Entry(1073u, 1u, 750000000UL),   // 30% 藤蔓种子/哥布林地雷2·3·4
        new Entry(6044u, 1u, 750000000UL),   // 30% 藤蔓种子/哥布林地雷2·3·4
        new Entry(6045u, 1u, 750000000UL),   // 30% 藤蔓种子/哥布林地雷2·3·4
        new Entry(6046u, 1u, 750000000UL),   // 30% 藤蔓种子/哥布林地雷2·3·4
        new Entry(51u, 1u, 1000000000UL),   // 30% 无限猫头鹰/昌盛之红色旗帜/繁荣之金色旗帜
        new Entry(2680337u, 1u, 1000000000UL),   // 30% 无限猫头鹰/昌盛之红色旗帜/繁荣之金色旗帜
        new Entry(2680338u, 1u, 1000000000UL),   // 30% 无限猫头鹰/昌盛之红色旗帜/繁荣之金色旗帜
        new Entry(7432u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7433u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7434u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7435u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7436u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7457u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7458u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7459u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7460u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7461u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7462u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7494u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7495u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7496u, 1u, 117647059UL),   // 20% 17 种 COS 变身道具
        new Entry(7552u, 1u, 117647058UL),   // 20% 17 种 COS 变身道具
        new Entry(7578u, 1u, 117647058UL),   // 20% 17 种 COS 变身道具
        new Entry(7579u, 1u, 117647058UL),   // 20% 17 种 COS 变身道具
        new Entry(1143u, 1u, 166666667UL),   // 10% 混沌王牌 6 种稀有品质无限消耗品
        new Entry(1144u, 1u, 166666667UL),   // 10% 混沌王牌 6 种稀有品质无限消耗品
        new Entry(1145u, 1u, 166666667UL),   // 10% 混沌王牌 6 种稀有品质无限消耗品
        new Entry(1146u, 1u, 166666667UL),   // 10% 混沌王牌 6 种稀有品质无限消耗品
        new Entry(1147u, 1u, 166666666UL),   // 10% 混沌王牌 6 种稀有品质无限消耗品
        new Entry(80002u, 1u, 166666666UL),   // 10% 混沌王牌 6 种稀有品质无限消耗品
        new Entry(1125u, 1u, 166666667UL),   // 5% 戮蛊的蛹/大地之神的愤怒/子弹霸体
        new Entry(1126u, 1u, 166666667UL),   // 5% 戮蛊的蛹/大地之神的愤怒/子弹霸体
        new Entry(1127u, 1u, 166666666UL),   // 5% 戮蛊的蛹/大地之神的愤怒/子弹霸体
        new Entry(1198u, 1u, 50000000UL),   // 2% 混沌王牌·魔剑阿波菲斯/成长·财富·成功之幸运光环
        new Entry(7451u, 1u, 50000000UL),   // 2% 混沌王牌·魔剑阿波菲斯/成长·财富·成功之幸运光环
        new Entry(7452u, 1u, 50000000UL),   // 2% 混沌王牌·魔剑阿波菲斯/成长·财富·成功之幸运光环
        new Entry(7453u, 1u, 50000000UL),   // 2% 混沌王牌·魔剑阿波菲斯/成长·财富·成功之幸运光环
        new Entry(1120u, 1u, 100UL),   // 0.000001% 服务器喇叭 (GM)
        new Entry(80001u, 1u, 10714283UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(80008u, 1u, 10714283UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680331u, 1u, 10714283UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680352u, 1u, 10714283UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680353u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680354u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680358u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680366u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680368u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680369u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680370u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680386u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680393u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680400u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680405u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680410u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680414u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680416u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680417u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680418u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680422u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680423u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680424u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680425u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680426u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680427u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680428u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
        new Entry(2680429u, 1u, 10714282UL),   // 2.999999% GM 工具专用消耗品 28 件
    ];

    /// <summary>按 10^10 精确权重摇 1 次（总权重校验：Table 之和必须 == TotalWeight）。</summary>
    public static LotteryChoice Roll()
    {
        ulong roll = (ulong)Random.Shared.NextInt64(0, (long)TotalWeight);
        ulong acc = 0;
        for (int i = 0; i < Table.Length; i++)
        {
            acc += Table[i].Weight;
            if (roll < acc) return new LotteryChoice(Table[i].Item, Table[i].Count, 0, 0);
        }
        return new LotteryChoice(Table[0].Item, Table[0].Count, 0, 0);
    }

    /// <summary>权重表自检（服务端启动/调试用）：返回表内权重之和。</summary>
    public static ulong SumWeights()
    {
        ulong s = 0;
        for (int i = 0; i < Table.Length; i++) s += Table[i].Weight;
        return s;
    }
}
