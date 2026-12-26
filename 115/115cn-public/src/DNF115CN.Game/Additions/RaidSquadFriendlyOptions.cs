#nullable enable
using System;

namespace DNF115CN.Game.SpecialDungeons;

/// <summary>
/// Configurable relaxed rules across ALL raids (solo / AI companion runs):
/// Michaela (Single/Match/Normal/Hard), Diregie (Single/Normal/Hard), Nabel, Mist/Mu, Inae, Bakal,
/// Legacy Raids (FiendWar, Prey, Siroco, Ozma), and Semiraids.
/// Defaults to <see cref="Enabled"/> = false so official PVF parity tests stay 100% unchanged;
/// enable in server.json under "game": { "raidSquadFriendly": { "enabled": true, ... } }.
/// </summary>
public sealed class RaidSquadFriendlyOptions
{
    public static RaidSquadFriendlyOptions Official { get; } = new();

    /// <summary>Master toggle. False = 100% official PVF rules.</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Extended main raid / phase countdown in minutes (default 999 minutes = 59,940s).</summary>
    public int RaidTimeLimitMinutes { get; set; } = 999;

    /// <summary>Extended per-dungeon battle limit inside Legacy Raids in minutes (default 999 minutes).</summary>
    public int LegacyDungeonLimitMinutes { get; set; } = 999;

    /// <summary>
    /// Speed multiplier for fail/wipe gauges (0.1 = 1/10 speed, 0.0 = completely frozen).
    /// Applies to Bakal anger, Nabel dream drain, Inae invasion penalty, Diregie pollution,
    /// Michaela fail gauge drains, and Prey Slenikon HP damage.
    /// </summary>
    public double FailGaugeRateScale { get; set; } = 0.1;

    /// <summary>
    /// When true, reaching a wipe-gauge threshold (100% anger/pollution, 0 fail gauge, 0 Slenikon HP,
    /// FiendWar base breach, or PVF fail-phase trigger) will NOT forcibly fail the raid.
    /// </summary>
    public bool PreventGaugeWipeFailure { get; set; } = true;

    /// <summary>
    /// Stretch multiplier for wipe/penalty countdown timers (e.g. Diregie Hard P1 120s timeout,
    /// Michaela red/blue/angry timers, FiendWar enemy invasion timers). Default 10.0 (10x slower).
    /// </summary>
    public double WipeTimerStretchFactor { get; set; } = 10.0;

    /// <summary>Optional cap on retreat retry cooldowns in seconds (default 15s; null = keep official).</summary>
    public int? MaxRetreatRetrySeconds { get; set; } = 15;

    public bool BlocksWipeFailure => Enabled && PreventGaugeWipeFailure;

    public double EffectiveGaugeScale => Enabled ? Math.Clamp(FailGaugeRateScale, 0.0, 1.0) : 1.0;

    public double EffectiveWipeTimerStretch => Enabled ? Math.Clamp(WipeTimerStretchFactor, 1.0, 1000.0) : 1.0;

    public int EffectiveRaidDurationSeconds(int officialSeconds)
    {
        if (!Enabled || RaidTimeLimitMinutes <= 0)
        {
            return officialSeconds;
        }
        int target = checked(Math.Clamp(RaidTimeLimitMinutes, 1, 10080) * 60);
        return Math.Max(officialSeconds, target);
    }

    public int EffectiveLegacyDungeonLimitSeconds(int officialSeconds)
    {
        if (!Enabled || officialSeconds <= 0 || LegacyDungeonLimitMinutes <= 0)
        {
            return officialSeconds;
        }
        int target = checked(Math.Clamp(LegacyDungeonLimitMinutes, 1, 10080) * 60);
        return Math.Max(officialSeconds, target);
    }

    public int EffectiveWipeTimerSeconds(int officialSeconds)
    {
        if (!Enabled || officialSeconds <= 0)
        {
            return officialSeconds;
        }
        double stretched = Math.Round(officialSeconds * EffectiveWipeTimerStretch);
        return (int)Math.Clamp(stretched, officialSeconds, 86400.0 * 7.0);
    }

    public double ScaleGaugeDelta(double officialDelta)
    {
        if (!Enabled || officialDelta <= 0.0)
        {
            return officialDelta;
        }
        return officialDelta * EffectiveGaugeScale;
    }

    public int ScaleGaugePenaltyInt(int officialAmount)
    {
        if (!Enabled || officialAmount <= 0)
        {
            return officialAmount;
        }
        double scale = EffectiveGaugeScale;
        if (scale <= 0.0)
        {
            return 0;
        }
        return Math.Max(1, (int)Math.Round(officialAmount * scale));
    }

    public int EffectiveRetreatRetrySeconds(int officialSeconds)
    {
        if (!Enabled || !MaxRetreatRetrySeconds.HasValue || officialSeconds <= 0)
        {
            return officialSeconds;
        }
        return Math.Min(officialSeconds, Math.Max(0, MaxRetreatRetrySeconds.Value));
    }

    public RaidSquadFriendlyOptions Clone() => new()
    {
        Enabled = Enabled,
        RaidTimeLimitMinutes = RaidTimeLimitMinutes,
        LegacyDungeonLimitMinutes = LegacyDungeonLimitMinutes,
        FailGaugeRateScale = FailGaugeRateScale,
        PreventGaugeWipeFailure = PreventGaugeWipeFailure,
        WipeTimerStretchFactor = WipeTimerStretchFactor,
        MaxRetreatRetrySeconds = MaxRetreatRetrySeconds,
    };
}
