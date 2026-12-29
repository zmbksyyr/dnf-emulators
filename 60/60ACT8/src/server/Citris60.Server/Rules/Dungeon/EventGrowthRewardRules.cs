namespace Citris60.Server;

/// <summary>s254：活动 30「升级成长有礼活动」配置（WebGM 写入 dnf_event_growth / dnf_event_growth_milestones，服务端发奖时读取）。</summary>
public sealed class EventGrowthConfig
{
    /// <summary>职业过滤（GM 填写的职业名，如 全职业 / 鬼剑士 / 剑魂 / 阿修罗 / 剑圣；空 = 不生效）。</summary>
    public List<string> Classes { get; set; } = [];
    /// <summary>六组「升至 X 级赠送奖励」（slot 1..6；Level 0 或 ItemId 0 / Count 0 表示该组未配置）。</summary>
    public List<EventGrowthMilestone> Milestones { get; set; } = [];
    /// <summary>每升 N 级赠送一次奖励（Step 0 = 不触发）。</summary>
    public int RecurringStep { get; set; }
    public ushort RecurringItemId { get; set; }
    public ushort RecurringItemCount { get; set; }
    /// <summary>完成初次转职赠送奖励（Count 0 = 不发放）。</summary>
    public ushort JobChangeItemId { get; set; }
    public ushort JobChangeItemCount { get; set; }
    /// <summary>完成一次觉醒赠送奖励（Count 0 = 不发放）。</summary>
    public ushort AwakenItemId { get; set; }
    public ushort AwakenItemCount { get; set; }

    public EventGrowthConfig Clone()
    {
        var copy = new EventGrowthConfig
        {
            Classes = [.. Classes],
            Milestones = [.. Milestones],
            RecurringStep = RecurringStep,
            RecurringItemId = RecurringItemId,
            RecurringItemCount = RecurringItemCount,
            JobChangeItemId = JobChangeItemId,
            JobChangeItemCount = JobChangeItemCount,
            AwakenItemId = AwakenItemId,
            AwakenItemCount = AwakenItemCount,
        };
        return copy;
    }

    public bool HasAnyReward =>
        Milestones.Exists(m => m.Level > 0 && m.ItemId > 0 && m.Count > 0) ||
        (RecurringStep > 0 && RecurringItemId > 0 && RecurringItemCount > 0) ||
        (JobChangeItemId > 0 && JobChangeItemCount > 0) ||
        (AwakenItemId > 0 && AwakenItemCount > 0);

    public bool HasAnyTarget =>
        Milestones.Exists(m => m.Level > 0) ||
        RecurringStep > 0 ||
        JobChangeItemCount > 0 ||
        AwakenItemCount > 0;

    /// <summary>状态签名（用于会话端判断是否需要重新核对角色等级/职业/觉醒，避免每秒钟重复发奖查询）。</summary>
    public string Signature()
    {
        var ms = new List<string>(Milestones.Count);
        foreach (EventGrowthMilestone m in Milestones)
            ms.Add($"{m.Slot}:{m.Level}:{m.ItemId}x{m.Count}");
        return $"cls={string.Join(",", Classes)}|ms={string.Join(";", ms)}|rec={RecurringStep}:{RecurringItemId}x{RecurringItemCount}" +
               $"|job={JobChangeItemId}x{JobChangeItemCount}|awk={AwakenItemId}x{AwakenItemCount}";
    }
}

/// <summary>s254：活动 30「升级成长有礼活动」里程碑条目（slot 1..6）。</summary>
public readonly record struct EventGrowthMilestone(int Slot, int Level, ushort ItemId, ushort Count);

/// <summary>
/// s254：活动 30「升级成长有礼活动」规则助手：职业名解析 / 过滤匹配 / 职业选项列表。
/// 职业名沿用 PVF character/character.chn.str 的 growtype_name_*：
///   基础职业（鬼剑士 / 格斗家 / 神枪手 / 魔法师 / 圣职者 / 女神枪手 / 暗夜使者）
///   转职名（剑魂 / 鬼泣 / 狂战士 / 阿修罗 / 街霸 …）
///   一次觉醒名（剑圣 / 狱血魔神 / 大暗黑天 / 弑魂 …）
/// 过滤语义（任一命中即生效）：
///   · 全职业 = 任意职业；
///   · 基础职业名 = job 匹配；
///   · 转职名 = job + grow 匹配（转职后的觉醒角色也可以命中其转职名）；
///   · 一次觉醒名 = job + grow + awakening&gt;0 匹配（只命中已一次觉醒的角色）。
/// </summary>
public static class EventGrowthRewardRules
{
    public const int EventId = 30;
    public const int MaxMilestones = 6;
    public const int MinLevel = 1;
    public const int MaxLevel = 60;
    public const string AllJobsName = "全职业";

    private enum ClassKind
    {
        Base,
        Grow,
        Awaken,
    }

    private readonly record struct ClassRule(string Name, ClassKind Kind, int Job, int Grow);

    public static List<string> SplitTokens(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;
        string[] parts = text.Split([',', '，', ';', '；', '、', '/', '\\', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string raw in parts)
        {
            string token = raw.Trim();
            if (token.Length == 0)
                continue;
            // 去掉常见的多余后缀（如「剑魂(鬼剑士)」→ 剑魂）；不改变纯职业名
            int paren = token.IndexOfAny(['(', '（']);
            if (paren > 0)
                token = token[..paren].Trim();
            if (token.Length == 0)
                continue;
            if (!result.Exists(x => string.Equals(x, token, StringComparison.Ordinal)))
                result.Add(token);
            if (result.Count >= 32)
                break;
        }
        return result;
    }

    private static List<ClassRule> BuildRules(PvfReader? pvf, ServerConfig? config)
    {
        var rules = new List<ClassRule>();
        void Add(string? name, ClassKind kind, int job, int grow)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;
            string n = name.Trim();
            if (n.Length == 0 || n == AllJobsName)
                return;
            if (rules.Exists(r => string.Equals(r.Name, n, StringComparison.Ordinal) && r.Kind == kind && r.Job == job && r.Grow == grow))
                return;
            rules.Add(new ClassRule(n, kind, job, grow));
        }

        for (int job = 0; job <= 6; job++)
        {
            QolPeakRules.CareerNames(pvf, config, job, out string baseName, out string[] growNames, out string[] awakenNames);
            string fallback = job >= 0 && job < QolPeakRules.BaseJobFallback.Length ? QolPeakRules.BaseJobFallback[job] : string.Empty;
            Add(baseName, ClassKind.Base, job, 0);
            Add(fallback, ClassKind.Base, job, 0);
            // 兼容别名：暗夜使者 / 盗贼，女神枪手 / 女枪手
            if (job == 6) Add("盗贼", ClassKind.Base, job, 0);
            if (job == 5) { Add("女枪手", ClassKind.Base, job, 0); Add("女神枪手", ClassKind.Base, job, 0); }

            for (int grow = 1; grow <= 4; grow++)
            {
                string? gname = grow - 1 < growNames.Length ? growNames[grow - 1] : null;
                string? aname = grow - 1 < awakenNames.Length ? awakenNames[grow - 1] : null;
                Add(gname, ClassKind.Grow, job, grow);
                if (!string.IsNullOrWhiteSpace(aname) && !string.Equals(aname, gname, StringComparison.Ordinal))
                    Add(aname, ClassKind.Awaken, job, grow);
            }
        }
        return rules;
    }

    /// <summary>全部可选职业名（供 WebGM 下拉 / 校验）：全职业 + 基础职业 + 转职名 + 一次觉醒名。</summary>
    public static List<string> KnownClassNames(PvfReader? pvf, ServerConfig? config)
    {
        var names = new List<string> { AllJobsName };
        foreach (ClassRule rule in BuildRules(pvf, config))
        {
            if (rule.Name != AllJobsName && !names.Exists(x => string.Equals(x, rule.Name, StringComparison.Ordinal)))
                names.Add(rule.Name);
        }
        return names;
    }

    /// <summary>校验职业过滤 tokens；返回未知职业列表（空 = 全部合法）。</summary>
    public static List<string> UnknownTokens(IReadOnlyList<string> tokens, PvfReader? pvf, ServerConfig? config)
    {
        var unknown = new List<string>();
        List<ClassRule> rules = BuildRules(pvf, config);
        foreach (string token in tokens)
        {
            if (string.Equals(token, AllJobsName, StringComparison.Ordinal))
                continue;
            if (!rules.Exists(r => string.Equals(r.Name, token, StringComparison.Ordinal)) &&
                !unknown.Exists(x => string.Equals(x, token, StringComparison.Ordinal)))
            {
                unknown.Add(token);
            }
        }
        return unknown;
    }

    /// <summary>角色是否命中职业过滤。classes 为空 = 不命中（灯灭不生效）。</summary>
    public static bool MatchesCareer(EventGrowthConfig? cfg, PvfReader? pvf, ServerConfig? config, int job, int grow, int awakening)
    {
        if (cfg is null || cfg.Classes.Count == 0)
            return false;
        List<ClassRule> rules = BuildRules(pvf, config);
        foreach (string token in cfg.Classes)
        {
            if (string.Equals(token, AllJobsName, StringComparison.Ordinal))
                return true;
            foreach (ClassRule rule in rules)
            {
                if (!string.Equals(rule.Name, token, StringComparison.Ordinal))
                    continue;
                if (rule.Job != job)
                    continue;
                switch (rule.Kind)
                {
                    case ClassKind.Base:
                        return true;
                    case ClassKind.Grow:
                        if (rule.Grow == grow)
                            return true;
                        break;
                    case ClassKind.Awaken:
                        if (rule.Grow == grow && awakening > 0)
                            return true;
                        break;
                }
            }
        }
        return false;
    }

    /// <summary>构造活动 30 的 WebGM 摘要文本。</summary>
    public static string FormatSummary(EventGrowthConfig? cfg, Func<ushort, string> itemName)
    {
        if (cfg is null)
            return "未配置";
        string classes = cfg.Classes.Count > 0 ? string.Join("、", cfg.Classes) : "未填职业（不生效）";
        var parts = new List<string> { $"职业：{classes}" };
        var ms = new List<string>();
        foreach (EventGrowthMilestone m in cfg.Milestones.OrderBy(m => m.Slot))
        {
            if (m.Level <= 0)
                continue;
            string reward = m.ItemId > 0 && m.Count > 0 ? $"{itemName(m.ItemId)}×{m.Count}" : "未配置奖励";
            ms.Add($"升至 Lv.{m.Level} → {reward}");
        }
        if (ms.Count > 0)
            parts.Add($"升至等级奖励 {ms.Count} 组：" + string.Join("；", ms));
        if (cfg.RecurringStep > 0)
            parts.Add($"每升 {cfg.RecurringStep} 级 → {(cfg.RecurringItemId > 0 && cfg.RecurringItemCount > 0 ? $"{itemName(cfg.RecurringItemId)}×{cfg.RecurringItemCount}" : "未配置奖励")}");
        if (cfg.JobChangeItemId > 0 && cfg.JobChangeItemCount > 0)
            parts.Add($"完成初次转职 → {itemName(cfg.JobChangeItemId)}×{cfg.JobChangeItemCount}");
        if (cfg.AwakenItemId > 0 && cfg.AwakenItemCount > 0)
            parts.Add($"完成一次觉醒 → {itemName(cfg.AwakenItemId)}×{cfg.AwakenItemCount}");
        return string.Join("；", parts);
    }
}