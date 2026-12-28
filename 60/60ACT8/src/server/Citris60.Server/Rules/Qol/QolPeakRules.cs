using System.Text;

namespace Citris60.Server;

/// <summary>
/// 2026-12-22 s161 「巅峰模式」（内辅第 7 个页签，位于上帝模式旁）规则与职业名表：
///   模块1 快速练级（升级/降级 1–10 级整级跳、经验清零；即刻满级；等级 1..60）
///   模块2 瞬间专职（按当前基础职业检索 4 个转职分支，勾选后一键转职；不勾选=保持/回到基础职业；需等级≥18）
///   模块3 完成一次觉醒（剑圣/狱血魔神/大暗黑天/弑魂 等 = 所选转职对应的一次觉醒名；需已转职且等级≥48）
///   模块4 完成任务（全部/主线/支线/每日/重复/成就，走 /gm questclear 同一实现）
///   模块5 强化必成（s171：装备强化 100% 成功长期生效；勾选保存后一直有效，取消勾选并保存才关闭）
/// 职业名表读取 PVF character/character.chn.str 的 growtype_name_*：
///   表结构 base + 5*grow = 转职名，+1 = 一次觉醒名（同 WebGmApi.GrowTypeBaseByJob）。
/// </summary>
public static class QolPeakRules
{
    public const int MinLevel = 1;
    public const int MaxLevel = 60;
    /// <summary>模块2 瞬间专职最低等级（2026-12-22 s168 用户要求：不满 18 级无法进行转职）。</summary>
    public const int JobChangeMinLevel = 18;
    /// <summary>模块3 完成一次觉醒最低等级（用户要求：不到 48 级无法使用一次觉醒）。</summary>
    public const int AwakenMinLevel = 48;
    /// <summary>副职业（附魔/炼金/分解/控偶）最低等级：s221 用户要求低于 60 级角色必须是待转职状态。</summary>
    public const int ExpertJobMinLevel = 60;

    /// <summary>
    /// s221 等级调整联动职业：目标等级允许保留的最高职业档（只回退不提升）。
    ///   1–17 级：只能基础职业（grow=0, awakening=0），如鬼剑士；
    ///   18–47 级：保留转职分支、退回未觉醒（如阿修罗），觉醒清零；
    ///   ≥48 级：转职与觉醒都允许保留（48 级可保留阿修罗，也可保留大暗黑天）。
    /// </summary>
    public static void DowngradeCareerForLevel(int targetLevel, int grow, int awakening, out byte newGrow, out byte newAwakening)
    {
        newGrow = (byte)(grow is >= 0 and <= 4 ? grow : 0);
        newAwakening = newGrow == 0 ? (byte)0 : (byte)(awakening is >= 0 and <= 2 ? awakening : 0);
        if (targetLevel < JobChangeMinLevel)
        {
            newGrow = 0;
            newAwakening = 0;
        }
        else if (targetLevel < AwakenMinLevel)
        {
            newAwakening = 0;
        }
    }

    /// <summary>角色表 job(0..6) → growtype_name_* 段首号（与 WebGmApi.GrowTypeBaseByJob 一致）。</summary>
    public static readonly int[] GrowTypeBaseByJob = [75, 0, 25, 50, 100, 125, 140];

    /// <summary>基础职业兜底名（PVF 名字表读不到时使用）。</summary>
    public static readonly string[] BaseJobFallback = ["鬼剑士", "格斗家", "神枪手", "魔法师", "圣职者", "女神枪手", "暗夜使者"];

    private static readonly Lazy<Encoding> Gbk936 = new(() => Encoding.GetEncoding(936, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback));
    private static Dictionary<int, string>? _names;
    private static string _namesKey = string.Empty;

    private static Dictionary<int, string> LoadNames(PvfReader pvf, string pvfPath)
    {
        string key = pvfPath ?? string.Empty;
        if (_names is not null && _namesKey == key) return _names;
        var map = new Dictionary<int, string>();
        try
        {
            byte[] raw = pvf.Read("character/character.chn.str");
            if (raw is { Length: > 0 })
            {
                string text = Gbk936.Value.GetString(raw);
                foreach (string rawLine in text.Split('\n'))
                {
                    string line = rawLine.Trim();
                    int gt = line.IndexOf('>');
                    if (gt <= 0) continue;
                    string k = line[..gt].Trim();
                    if (!k.StartsWith("growtype_name_", StringComparison.Ordinal)) continue;
                    if (!int.TryParse(k["growtype_name_".Length..], out int idx)) continue;
                    string v = line[(gt + 1)..].Trim();
                    if (v.Length == 0 || v.StartsWith("((", StringComparison.Ordinal) || v == "未定") continue;
                    map[idx] = v;
                }
            }
        }
        catch { }
        _names = map;
        _namesKey = key;
        return map;
    }

    private static string BaseNameOf(Dictionary<int, string> names, int job)
    {
        if (job >= 0 && job < GrowTypeBaseByJob.Length)
        {
            if (names.TryGetValue(GrowTypeBaseByJob[job], out string? n)) return n;
            return BaseJobFallback[job];
        }
        return job.ToString();
    }

    /// <summary>当前基础职业(job)的 4 个转职名 + 4 个一次觉醒名（缺失项为空串）。</summary>
    public static void CareerNames(PvfReader? pvf, ServerConfig? config, int job, out string baseName, out string[] growNames, out string[] awakenNames)
    {
        growNames = new string[4];
        awakenNames = new string[4];
        Dictionary<int, string> names;
        try { names = pvf is null ? [] : LoadNames(pvf, config?.PvfPath ?? string.Empty); }
        catch { names = []; }
        baseName = BaseNameOf(names, job);
        for (int g = 1; g <= 4; g++)
        {
            growNames[g - 1] = "";
            awakenNames[g - 1] = "";
            if (job < 0 || job >= GrowTypeBaseByJob.Length) continue;
            int baseNo = GrowTypeBaseByJob[job];
            if (names.TryGetValue(baseNo + 5 * g, out string? gn)) growNames[g - 1] = gn;
            if (names.TryGetValue(baseNo + 5 * g + 1, out string? an)) awakenNames[g - 1] = an;
        }
    }

    /// <summary>职业链路文本：鬼剑士 → 阿修罗 → 大暗黑天（只列已到达的层级）。</summary>
    public static string CareerLine(PvfReader? pvf, ServerConfig? config, int job, int grow, int awakening)
    {
        CareerNames(pvf, config, job, out string baseName, out string[] gn, out string[] an);
        var parts = new List<string> { baseName };
        if (grow is >= 1 and <= 4)
        {
            string gname = gn[grow - 1].Length > 0 ? gn[grow - 1] : ("分支" + grow);
            parts.Add(gname);
            if (awakening == 1 && an[grow - 1].Length > 0 && an[grow - 1] != gname) parts.Add(an[grow - 1]);
        }
        return string.Join(" → ", parts);
    }

    /// <summary>任务清理模式（/gm questclear 参数）→ 中文标签。</summary>
    public static readonly (string Mode, string Label)[] QuestModes =
    [
        ("all", "全部任务"),
        ("main", "主线任务"),
        ("sub", "支线任务"),
        ("daily", "每日任务"),
        ("repeat", "重复任务"),
        ("achieve", "成就任务"),
    ];

    public static bool IsQuestMode(string mode)
    {
        foreach (var q in QuestModes) if (q.Mode == mode) return true;
        return false;
    }
}