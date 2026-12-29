using System.Text;

namespace Citris60.Server;

/// <summary>
/// s199：GM 活动 12「土罐改版」—— 道具名称关键词匹配 + 多抽奖励 GM 邮件文案。
/// 关键词是「道具名称片段」（子串匹配）：填「土罐的袖珍罐」则所有名称包含它的道具都生效；
/// 填「土罐的袖珍罐 (首饰)」则只对那一件生效（全角括号「（）」/ 半角「()」、全角空格按等价处理）。
/// 适用道具：一切有随机性开启的消耗品（袖珍罐 / 魔盒 / 随机盒 …）。
/// </summary>
public static class EventPotKeywordRules
{
    public const int MaxKeywords = 16;
    public const int MaxKeywordLength = 64;

    /// <summary>多抽奖励邮件的发件人（GM 邮件）。</summary>
    public const string MailSender = "GM";

    /// <summary>多抽奖励邮件标题：「{道具名}额外多抽{N}次活动」。</summary>
    public static string MailSubject(string itemName, int extraRolls) =>
        $"{itemName}额外多抽{extraRolls}次活动";

    /// <summary>多抽奖励邮件正文：「感谢参与{道具名}额外多抽{N}次活动，这是你抽取到的奖品，请查收！」。</summary>
    public static string MailBody(string itemName, int extraRolls) =>
        $"感谢参与{itemName}额外多抽{extraRolls}次活动，这是你抽取到的奖品，请查收！";

    /// <summary>关键词归一化：全角括号→半角、全角空格/制表/换行→空格、连续空白压成一个、去首尾空白、转小写。</summary>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        bool lastSpace = false;
        foreach (char raw in s)
        {
            char c = raw;
            if (c == '（') c = '(';
            else if (c == '）') c = ')';
            else if (c == '　' || c == '\t' || c == '\r' || c == '\n') c = ' ';
            if (c == ' ')
            {
                if (sb.Length == 0 || lastSpace) continue;
                lastSpace = true;
                sb.Append(' ');
                continue;
            }
            lastSpace = false;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString().Trim();
    }

    /// <summary>规范化后裁剪到 64 字上限（空串返回空串）。</summary>
    public static string NormalizeKeyword(string? s)
    {
        string n = Normalize(s);
        return n.Length > MaxKeywordLength ? n[..MaxKeywordLength].TrimEnd() : n;
    }

    /// <summary>匹配用键：在 Normalize 基础上去掉全部空白（「土罐的袖珍罐 (首饰)」与「土罐的袖珍罐(首饰)」等价）。</summary>
    public static string MatchKey(string? s)
    {
        string n = Normalize(s);
        if (n.IndexOf(' ') < 0) return n;
        var sb = new StringBuilder(n.Length);
        foreach (char c in n)
            if (c != ' ') sb.Append(c);
        return sb.ToString();
    }

    /// <summary>道具名是否命中关键词清单（任一关键词是道具名的子串，忽略空白差异）；或命中旧版按物品 ID 配置的清单（s197 兼容）。</summary>
    public static bool Matches(IReadOnlyList<string>? keywords, IReadOnlyList<ushort>? legacyIds, uint sourceId, string? sourceName)
    {
        if (legacyIds is { Count: > 0 } && sourceId <= ushort.MaxValue && legacyIds.Contains((ushort)sourceId))
            return true;
        if (keywords is not { Count: > 0 }) return false;
        string name = Normalize(sourceName);
        if (name.Length == 0) return false;
        string key = MatchKey(sourceName);
        for (int i = 0; i < keywords.Count; i++)
        {
            string kw = Normalize(keywords[i]);
            if (kw.Length == 0) continue;
            if (name.Contains(kw, StringComparison.Ordinal)) return true;
            string kwKey = MatchKey(keywords[i]);
            if (kwKey.Length > 0 && key.Contains(kwKey, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}