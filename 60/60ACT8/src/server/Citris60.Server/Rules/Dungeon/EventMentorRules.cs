using System;
using System.Collections.Generic;
using System.Linq;

namespace Citris60.Server;

/// <summary>
/// s257：活动 24「师徒情深与恩断义绝」配置（存 dnf_event_mentor）。
/// 两人在本轮活动生效期间（设了单独时间段则只在时段内）新形成师徒关系：
///   徒弟获得 3 件自选装备（三个槽都必填、只能选装备，不能留空）；
///   师父获得金币 + 点券（均走系统邮件发放，避免在线余额不同步）。
/// 在活动生效期间解除师徒关系：师徒双方各自向系统（神明）支付 DissolveGold 金币，任何一方金币不足则无法解除；
/// 时间段外解除不收金币、不惩罚（恢复原版免费解除），活动开始前已存在的师徒关系不补发奖励。
/// </summary>
public sealed class EventMentorConfig
{
    public const int EventId = 24;
    public const int ApprenticeSlotCount = 3;
    public const uint MaxGold = 2_000_000_000;

    public ushort Item1 { get; set; }
    public ushort Item2 { get; set; }
    public ushort Item3 { get; set; }
    public ushort[] Items
    {
        get => [Item1, Item2, Item3];
        set
        {
            Item1 = value is { Length: > 0 } ? value[0] : (ushort)0;
            Item2 = value is { Length: > 1 } ? value[1] : (ushort)0;
            Item3 = value is { Length: > 2 } ? value[2] : (ushort)0;
        }
    }
    public uint MasterGold { get; set; }
    public uint MasterCera { get; set; }
    public uint DissolveGold { get; set; }
    /// <summary>本轮保存时间戳（Unix 毫秒），用于系统邮件 source_key 幂等：同一轮同一对师徒只能领一次奖励。</summary>
    public long Stamp { get; set; }

    /// <summary>三个装备槽都必填（不能默认为空）才可用；师父金币/点券和解约金币允许 0（0 按字面生效）。</summary>
    public bool IsUsable => Item1 > 0 && Item2 > 0 && Item3 > 0;

    public EventMentorConfig Clone() => new()
    {
        Item1 = Item1,
        Item2 = Item2,
        Item3 = Item3,
        MasterGold = MasterGold,
        MasterCera = MasterCera,
        DissolveGold = DissolveGold,
        Stamp = Stamp,
    };

    public string Signature() => $"{Stamp}:{Item1},{Item2},{Item3}:{MasterGold}+{MasterCera}:{DissolveGold}";
}

/// <summary>s257：活动 24「师徒情深与恩断义绝」运行态规则（由 EventRuntime.Replace 在生效快照内 Apply）。</summary>
public static class EventMentorRules
{
    public const int EventId = EventMentorConfig.EventId;
    public const string EventName = "师徒情深与恩断义绝";

    private static volatile EventMentorConfig? _current;

    /// <summary>当前生效配置；null = 活动未勾选 / 不在单独时间段 / 未配置，此时不奖励、不收取解约金币。</summary>
    public static EventMentorConfig? Current => _current;

    public static bool Apply(EventMentorConfig? cfg)
    {
        EventMentorConfig? next = cfg is { IsUsable: true } ? cfg.Clone() : null;
        EventMentorConfig? prev = _current;
        _current = next;
        return !Same(prev, next);
    }

    private static bool Same(EventMentorConfig? a, EventMentorConfig? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return a.Item1 == b.Item1 && a.Item2 == b.Item2 && a.Item3 == b.Item3
               && a.MasterGold == b.MasterGold && a.MasterCera == b.MasterCera
               && a.DissolveGold == b.DissolveGold && a.Stamp == b.Stamp;
    }

    public static string FormatSummary(EventMentorConfig cfg, Func<ushort, string> nameOf)
    {
        string items = string.Join("、", new[] { cfg.Item1, cfg.Item2, cfg.Item3 }.Select(id => $"{nameOf(id)}×1"));
        return $"形成师徒：徒弟获得 3 件装备（{items}，三个槽都必填且只能选装备）；师父获得 {cfg.MasterGold} 金币 + {cfg.MasterCera} 点券；" +
               $"解除师徒：师徒双方各自向系统支付 {cfg.DissolveGold} 金币（任一方金币不足则无法解除；填 0 = 不收费）";
    }
}