namespace Citris60.Server;

/// <summary>
/// s261：活动 73「勤劳的你」配置（存 dnf_event_diligent）。
/// 活动生效期间，玩家累计完成 NeedTasks 个指定类型（主线/支线/重复/成就/每日，可多选）的任务，
/// 可获得 Gold 金币 + Cera 点券（系统邮件发放）；每角色本轮仅发一次，必须在活动生效期间实际达成才发放。
/// </summary>
public sealed class EventDiligentConfig
{
    public int NeedTasks { get; set; }
    /// <summary>任务类型位掩码：1=主线、2=支线、4=重复、8=成就、16=每日。</summary>
    public int TaskMask { get; set; }
    public uint Gold { get; set; }
    public uint Cera { get; set; }

    public EventDiligentConfig Clone() => new()
    {
        NeedTasks = NeedTasks,
        TaskMask = TaskMask,
        Gold = Gold,
        Cera = Cera,
    };

    public bool IsUsable =>
        NeedTasks >= 1 && NeedTasks <= EventDiligentRules.MaxNeedTasks &&
        (TaskMask & EventDiligentRules.AllMask) != 0 &&
        (TaskMask & ~EventDiligentRules.AllMask) == 0 &&
        Gold <= EventDiligentRules.MaxCurrency && Cera <= EventDiligentRules.MaxCurrency &&
        (Gold > 0 || Cera > 0);

    public string Signature() => $"need={NeedTasks}|mask={TaskMask}|gold={Gold}|cera={Cera}";
}

public static class EventDiligentRules
{
    public const int EventId = 73;
    public const string EventName = "勤劳的你";
    public const int MaxNeedTasks = 65535;
    public const uint MaxCurrency = 999_999_999;

    public const int MainMask = 1;
    public const int SideMask = 2;
    public const int RepeatMask = 4;
    public const int AchievementMask = 8;
    public const int DailyMask = 16;
    public const int AllMask = MainMask | SideMask | RepeatMask | AchievementMask | DailyMask;

    public static readonly (int Bit, string Name)[] TaskTypes =
    [
        (MainMask, "主线"),
        (SideMask, "支线"),
        (RepeatMask, "重复"),
        (AchievementMask, "成就"),
        (DailyMask, "每日"),
    ];

    public static string MaskNames(int mask)
    {
        var names = new List<string>();
        foreach ((int bit, string name) in TaskTypes)
        {
            if ((mask & bit) != 0)
                names.Add(name);
        }
        return names.Count == 0 ? "未选择" : string.Join("/", names);
    }

    public static string FormatSummary(EventDiligentConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
            return "配置不完整（请填写需完成任务数 1~65535、至少勾选 1 种任务类型、金币/点券至少一项大于 0）";
        return $"累计完成 {cfg.NeedTasks} 个任务（{MaskNames(cfg.TaskMask)}），可获得 {cfg.Gold} 金币、{cfg.Cera} 点券（每角色本轮一次）";
    }
}