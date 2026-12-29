using System.Text;

namespace Citris60.Server;

/// <summary>
/// s209：66 号活动「骑士源助力活动」（原「成长礼包」改版）规则常量与纯算法。
///
/// 玩法概要：8 位骑士各对应 1 枚骑士币（物品 7753..7760，8 枚币分别对应「冷门之王·理查德骑士币」…
/// 「无面黑马·神秘骑士币」），活动窗口内在游侠凯莉（shop 11 / EquipmentShop5.shp）的商店以 50,000 金币出售，
/// 购买后不可交易/不可出售（PVF `[attach type] `[trade delete]``），单角色最多持有 999 枚。
/// · 时间段：GM 在 WebGM 配置 enabled + [start_time, end_time)，时长 10 分钟 ~ 2 小时；
/// · 开窗 ~ 结束前 60 秒（[start, end-60)）：可购买、统计 16 个据点频道的怪物击杀；
/// · 结束前 60 秒（end-60）：快照各角色持币数（dnf_knight_duel_snapshot）并停售；
/// · 结束时刻（end）：按「各骑士据点频道击杀总数」排名（前 4 名涨胜率、后 4 名扣胜率，区间 10%~20%）
///   加权抽取 1 位获胜骑士，删除全部骑士币，按快照给持有获胜骑士币的角色邮件发奖：
///   每枚 = 6 × 47,500 = 285,000 金币（RewardMultiplier × CoinValue）；
/// · 窗口内每 10 分钟（短场次自适应）测算一次排名与胜率并全服播报（GM 喇叭）。
/// </summary>
public static class KnightDuelRules
{
    public const int KnightCount = 8;
    public const uint FirstCoinItemId = 7753;
    public const uint LastCoinItemId = 7760;

    /// <summary>商店售价（PVF [price]）。</summary>
    public const uint CoinPrice = 50000;
    /// <summary>道具标价 / 发奖基数（PVF [value]）。</summary>
    public const uint CoinValue = 47500;
    /// <summary>单角色持币上限（等于 [stack limit]）。</summary>
    public const int MaxHoldPerCharacter = 999;
    /// <summary>每枚获胜骑士币的奖励倍数：6 × 47,500 = 285,000 金币。</summary>
    public const int RewardMultiplier = 6;
    public const uint RewardGoldPerCoin = CoinValue * RewardMultiplier;
    /// <summary>每角色每小时最多计入的击杀数（按角色跨骑士汇总，防刷）。</summary>
    public const int KillsPerCharacterHourCap = 3600;

    /// <summary>活动最短 / 最长时长（秒）：10 分钟 ~ 2 小时。</summary>
    public const int MinDurationSeconds = 600;
    public const int MaxDurationSeconds = 7200;
    /// <summary>结束前多少秒快照并停售。</summary>
    public const int SnapshotLeadSeconds = 60;

    /// <summary>基础胜率 12.5%（单位 0.1%，即 125‰ = 12.5%）。</summary>
    public const int BaseRateTenths = 125;
    public const int MinRateTenths = 100;
    public const int MaxRateTenths = 200;

    /// <summary>
    /// 排名偏差（0.1% 单位）：第 1~4 名涨、第 5~8 名扣，合计为 0（保证 8 位骑士胜率之和恒为 100.0%）。
    /// 满档（m=1）时：第 1 名 12.5+7.5 = 20.0%、第 2 名 14.0%、第 3 名 13.2%、第 4 名 12.8%、
    /// 后 4 名统一 12.5-2.5 = 10.0%（区间下限）；m=0（无击杀）时全员 12.5%。
    /// </summary>
    public static readonly int[] RankDeltaTenths = [75, 15, 7, 3, -25, -25, -25, -25];

    /// <summary>全部据点击杀总数达到该值时偏差吃满（m=1）；可按需调整。</summary>
    public const int FullBiasKills = 6000;

    public const string MailSender = "骑士源助力";
    public const string MailSubject = "骑士源助力活动奖励";
    public const string MailBody = "感谢勇士参与骑士决斗源助力活动";
    public const string BroadcastSenderName = "骑士源助力";

    /// <summary>s210：购买被拒时给玩家的提示文本（NOTI 12 系统消息，客户端聊天栏显示）。</summary>
    public const string BuyBlockedNotStartedText = "抱歉，活动暂未开始，请耐心等待！";
    public const string BuyBlockedEndedText = "活动已结束，准备结算奖励！";

    /// <summary>按购买被拒原因（KnightDuelCanBuy 的 reason）返回要给玩家显示的提示；空串 = 不提示（如持币上限 / 非法请求）。</summary>
    public static string BuyBlockedNoticeText(string reason) => reason switch
    {
        "inactive" or "not_started" => BuyBlockedNotStartedText,
        "sale_stopped" or "ended" => BuyBlockedEndedText,
        _ => string.Empty,
    };
    /// <summary>GM 喇叭类型（15 = GM 喇叭，全服可见、客户端以金色/橙色呈现）。</summary>
    public const byte MegaphoneType = 15;

    /// <summary>骑士名（与 PVF name_775x 一致）。</summary>
    public static readonly string[] KnightNames =
    [
        "理查德", "爱德华", "伊萨尔", "莱奥", "贝奥武夫", "吉利特", "罗兰", "神秘骑士",
    ];

    /// <summary>称号（与 PVF name_775x 一致）。</summary>
    public static readonly string[] KnightTitles =
    [
        "冷门之王", "踏雪无痕", "一呼万应", "三息焚天", "万钧不动", "听风逐影", "无悔湖光", "无面黑马",
    ];

    /// <summary>s237：骑士完整显示名（称号·姓名，如「踏雪无痕·爱德华」）；WebGM 等处展示骑士名称时统一用这个。</summary>
    public static readonly string[] KnightDisplayNames =
    [
        "冷门之王·理查德", "踏雪无痕·爱德华", "一呼万应·伊萨尔", "三息焚天·莱奥",
        "万钧不动·贝奥武夫", "听风逐影·吉利特", "无悔湖光·罗兰", "无面黑马·神秘骑士",
    ];

    /// <summary>骑士币物品名（与 PVF name_775x 完全一致；第 8 位为「无面黑马·神秘骑士币」）。</summary>
    public static readonly string[] CoinNames =
    [
        "冷门之王·理查德骑士币",
        "踏雪无痕·爱德华骑士币",
        "一呼万应·伊萨尔骑士币",
        "三息焚天·莱奥骑士币",
        "万钧不动·贝奥武夫骑士币",
        "听风逐影·吉利特骑士币",
        "无悔湖光·罗兰骑士币",
        "无面黑马·神秘骑士币",
    ];

    public static bool IsCoinItem(uint itemKey) => itemKey >= FirstCoinItemId && itemKey <= LastCoinItemId;

    public static int KnightIndexOf(uint itemKey) =>
        IsCoinItem(itemKey) ? (int)(itemKey - FirstCoinItemId) : -1;

    public static uint CoinItemIdOf(int knightIdx) => FirstCoinItemId + (uint)knightIdx;

    /// <summary>活动时间跨度是否合法：10 分钟 ≤ end - start ≤ 2 小时。</summary>
    public static bool ValidWindow(long startTime, long endTime)
    {
        if (startTime <= 0 || endTime <= startTime)
            return false;
        long duration = endTime - startTime;
        return duration >= MinDurationSeconds && duration <= MaxDurationSeconds;
    }

    /// <summary>16 个据点频道是否合法：每个在 1..255 且 16 个互不重复（0 = 未配置，视为非法）。</summary>
    public static bool ChannelsValid(int[]? channels)
    {
        if (channels is null || channels.Length != KnightCount * 2)
            return false;
        Span<bool> seen = stackalloc bool[256];
        for (int i = 0; i < channels.Length; i++)
        {
            int ch = channels[i];
            if (ch < 1 || ch > 255 || seen[ch])
                return false;
            seen[ch] = true;
        }
        return true;
    }

    /// <summary>
    /// 按各骑士据点击杀总数计算 8 位骑士的胜率（单位 0.1%，总和恒为 1000 = 100.0%）。
    /// 规则：击杀降序排名（并列按骑士序号升序）；m = min(1, 总击杀 / FullBiasKills)；
    /// rate = clamp(125 + delta[rank] × m, 100, 200)。由于 RankDeltaTenths 合计为 0 且每档不会越界，无需再归一化。
    /// </summary>
    public static int[] ComputeRates(IReadOnlyList<int> kills)
    {
        int n = KnightCount;
        int[] k = new int[n];
        long total = 0;
        for (int i = 0; i < n; i++)
        {
            k[i] = i < kills.Count ? Math.Max(0, kills[i]) : 0;
            total += k[i];
        }

        int[] order = new int[n];
        for (int i = 0; i < n; i++)
            order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            int cmp = k[b].CompareTo(k[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        double m = FullBiasKills <= 0 ? 1.0 : Math.Min(1.0, total / (double)FullBiasKills);
        int[] rates = new int[n];
        for (int rank = 0; rank < n; rank++)
        {
            int idx = order[rank];
            int bias = (int)Math.Round(RankDeltaTenths[rank] * m, MidpointRounding.AwayFromZero);
            rates[idx] = Math.Clamp(BaseRateTenths + bias, MinRateTenths, MaxRateTenths);
        }
        return rates;
    }

    /// <summary>按胜率加权抽取获胜骑士（返回 0..7）。</summary>
    public static int DrawWinner(Random rng, IReadOnlyList<int> ratesTenths)
    {
        long total = 0;
        for (int i = 0; i < ratesTenths.Count; i++)
            total += Math.Max(0, ratesTenths[i]);
        if (total <= 0)
            return rng.Next(0, KnightCount);

        long roll = rng.NextInt64(total);
        long acc = 0;
        for (int i = 0; i < ratesTenths.Count; i++)
        {
            acc += Math.Max(0, ratesTenths[i]);
            if (roll < acc)
                return i;
        }
        return ratesTenths.Count - 1;
    }

    /// <summary>胜率文本：125 → "12.5%"，200 → "20.0%"，100 → "10.0%"。</summary>
    public static string FormatRate(int tenths) => $"{tenths / 10}.{tenths % 10}%";

    /// <summary>
    /// 排行播报间隔（秒）：窗口 ≥ 10 分钟时每 10 分钟一次；短场次（10 分钟活动 → 窗口 9 分钟）
    /// 按 窗口/3 自适应（最短 60 秒）。
    /// </summary>
    public static long BroadcastInterval(long windowSeconds)
    {
        if (windowSeconds >= 600)
            return 600;
        return Math.Max(60, windowSeconds / 3);
    }

    /// <summary>GM 喇叭单条文本上限（编码后字节数，客户端 WireString 缓冲 256）。</summary>
    public const int MegaphoneTextByteLimit = 250;

    private static readonly Lazy<Encoding> Cp936 = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
    });

    /// <summary>客户端代码页（CP936）下的字节数，用于 GM 喇叭按字节切分。</summary>
    public static int ClientByteCount(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;
        try
        {
            return Cp936.Value.GetByteCount(text);
        }
        catch
        {
            return text.Length * 2;
        }
    }

    /// <summary>
    /// 把「标题 + 若干条目」的播报文本按 CP936 字节数切成多条（每条 &lt; 256 字节），
    /// 首条带标题，续条带「标题(续)」；条目之间用空格分隔（单行显示，不依赖换行符渲染）。
    /// </summary>
    public static List<string> SplitBroadcastLines(string header, string continuedHeader, IReadOnlyList<string> lines)
    {
        var messages = new List<string>();
        string currentHeader = header;
        var sb = new StringBuilder();
        int len = 0;

        void Flush()
        {
            if (sb.Length == 0)
                return;
            messages.Add(currentHeader + " " + sb.ToString().TrimEnd(' '));
            sb.Clear();
            len = 0;
            currentHeader = continuedHeader;
        }

        foreach (string line in lines)
        {
            int lineLen = ClientByteCount(line) + 1; // 分隔空格
            int headerLen = ClientByteCount(currentHeader) + 1;
            if (len > 0 && headerLen + len + lineLen >= MegaphoneTextByteLimit)
                Flush();
            sb.Append(line).Append(' ');
            len += lineLen;
        }
        Flush();
        return messages;
    }
}