namespace Citris60.Server;

/// <summary>
/// s258：活动 43「暗夜使者升级活动 / 越战越勇」配置（名称保持不变，存 dnf_event_thief_level）。
/// 暗夜使者（job=6，含转职/一次觉醒职业）每升 Step 级，发一次金币 + 点券 + 随机 1~60 级指定品质装备。
/// </summary>
public sealed class EventThiefLevelConfig
{
    public int Step { get; set; }
    public uint Gold { get; set; }
    public uint Cera { get; set; }
    /// <summary>PVF [rarity] 位掩码：bit0 普通 / bit1 高级 / bit2 稀有 / bit3 神器 / bit4 史诗 / bit5 勇者；0x3F = 全。</summary>
    public int RarityMask { get; set; }
    /// <summary>规范化后的品质文本，如「全」「普通/高级/神器」。</summary>
    public string Qualities { get; set; } = string.Empty;

    public EventThiefLevelConfig Clone()
    {
        var copy = (EventThiefLevelConfig)MemberwiseClone();
        copy.Qualities = Qualities;
        return copy;
    }

    public bool HasAnyReward => Gold > 0 || Cera > 0 || RarityMask != 0;
    public bool IsUsable => Step > 0 && HasAnyReward;

    public string Signature() => $"step={Step}|gold={Gold}|cera={Cera}|qual={Qualities}";
}

public static class EventThiefLevelRules
{
    public const int EventId = 43;
    public const int ThiefJob = 6;
    public const int MinLevel = 1;
    public const int MaxLevel = 60;
    public const int MaxStep = 60;
    public const uint MaxCurrency = 2000000000u;
    public const string EventName = "暗夜使者升级活动 / 越战越勇";

    public static readonly string[] RarityNames = ["普通", "高级", "稀有", "神器", "史诗", "勇者"];
    public const int AllRarityMask = 0x3F;

    public static List<string> SplitTokens(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;
        string[] parts = text.Split([',', '，', ';', '；', '、', '/', '\\', ' ', '\t', '\r', '\n', '|'],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (string raw in parts)
        {
            string token = raw.Trim();
            if (token.Length == 0) continue;
            if (token == "全部") token = "全";
            if (!result.Exists(x => string.Equals(x, token, StringComparison.Ordinal)))
                result.Add(token);
            if (result.Count >= 16) break;
        }
        return result;
    }

    /// <summary>解析品质文本 → 位掩码 + 规范化文本；unknown 返回无法识别的词。</summary>
    public static int ParseQualities(string? text, out string normalized, out List<string> unknown)
    {
        unknown = [];
        List<string> tokens = SplitTokens(text);
        if (tokens.Count == 0)
        {
            normalized = string.Empty;
            return 0;
        }
        if (tokens.Exists(t => t == "全"))
        {
            normalized = "全";
            return AllRarityMask;
        }
        int mask = 0;
        var chosen = new List<string>();
        foreach (string token in tokens)
        {
            int idx = Array.IndexOf(RarityNames, token);
            if (idx < 0)
            {
                if (!unknown.Contains(token)) unknown.Add(token);
                continue;
            }
            int bit = 1 << idx;
            if ((mask & bit) != 0) continue;
            mask |= bit;
            chosen.Add(RarityNames[idx]);
        }
        normalized = string.Join("/", chosen);
        return mask;
    }

    public static string RarityLabel(int rarity)
    {
        if (rarity < 0 || rarity >= RarityNames.Length) return "未知";
        return RarityNames[rarity];
    }

    public static string FormatSummary(EventThiefLevelConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
            return "配置不完整（需设置每升等级，并至少配置金币/点券/装备品质之一）";
        var parts = new List<string> { $"暗夜使者（含转职/觉醒）每升 {cfg.Step} 级" };
        if (cfg.Gold > 0) parts.Add($"{cfg.Gold} 金币");
        if (cfg.Cera > 0) parts.Add($"{cfg.Cera} 点券");
        if (cfg.RarityMask != 0)
            parts.Add($"随机 1 件 1~60 级{(cfg.RarityMask == AllRarityMask ? "全品质" : cfg.Qualities)}装备");
        return string.Join(" + ", parts);
    }
}