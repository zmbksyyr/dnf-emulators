#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Configurable rule profile for Michaela Raid (Normal &amp; Hard).
/// Default values strictly match official CN 115 PVF (michaelaraid.hard.ctp / michaelaraid.hard.object.ctp).
/// Enabling <see cref="FriendSquadMode"/> keeps every mechanic intact (chains, black moon, locks, intrude,
/// reserve/revive, converge, apocalypse/truth gauges) while relaxing 3-party simultaneous occupancy penalties
/// for single-squad / solo+AI runs.
/// </summary>
public sealed class MichaelaHardRulesOptions
{
    public bool FriendSquadMode { get; set; } = false;

    /// <summary>Official: true. Auto-enters 3P_MICHAELA_INTRUDE (100005149) after Phase 3 UI delay.</summary>
    public bool AutoIntrudeEnabled { get; set; } = true;

    /// <summary>Official: 1.0s ([TIMER : INTER PHASE][3 UI DELAY]). Delay before auto-entering 3P_MICHAELA_INTRUDE.</summary>
    public double IntrudeDelaySeconds { get; set; } = 1.0;

    /// <summary>Relaxed mode minimum delay (default 5.0s) before auto-entering 3P_MICHAELA_INTRUDE so Home C37 loads cleanly.</summary>
    public double FriendIntrudeDelaySeconds { get; set; } = 5.0;

    /// <summary>Extra grace window (default 5.0s) after IntrudeDelaySeconds to wait for all Home members' C37 Loaded ack before force-starting 3P Intrude.</summary>
    public double IntrudeLoadGraceSeconds { get; set; } = 5.0;

    /// <summary>Official: true. Hard Phase 3 Uriel/Raphael/Michael spawn locked until Lutariel A/B is cleared.</summary>
    public bool EnforceGatekeeperLock { get; set; } = true;

    /// <summary>Official: 180s per-boss retry cooldown on C72 retreat. Relaxed mode default override: 30s.</summary>
    public int RetreatRetrySeconds { get; set; } = 180;

    /// <summary>Relaxed retreat retry cooldown when <see cref="FriendSquadMode"/> is enabled (default 30s).</summary>
    public int FriendRetreatRetrySeconds { get; set; } = 30;

    /// <summary>Official: 1.0 (full unoccupied -450/30s). Relaxed single-squad busy-fighting scale default: 0.25.</summary>
    public double UnoccupiedPenaltyScale { get; set; } = 1.0;

    /// <summary>Relaxed scale applied to unoccupied boss/angry penalties when the lone squad is actively fighting another node.</summary>
    public double FriendBusyUnoccupiedPenaltyScale { get; set; } = 0.25;

    /// <summary>Official: 1.0 (-10 every 3s). Relaxed mode default scale: 0.5.</summary>
    public double NaturalFailDrainScale { get; set; } = 1.0;

    /// <summary>Relaxed scale for passive fail gauge drain.</summary>
    public double FriendNaturalFailDrainScale { get; set; } = 0.5;

    /// <summary>Official: 12 shared coins per phase (refilled to min 12 on Phase 3 transition).</summary>
    public int PhaseCoinLimit { get; set; } = 12;

    /// <summary>Official: 150s auto-refill for +1 chains_of_precepts (cap 5).</summary>
    public int ChainRefillSeconds { get; set; } = 150;

    /// <summary>Official: 240s location lock on the old tile after pulling a monster out with chains.</summary>
    public int ChainOutLocationLockSeconds { get; set; } = 240;

    /// <summary>Official: 240s revive countdown once the black moon sweeps a Hard P3 _RESERVE node.</summary>
    public int ReviveCountdownSeconds { get; set; } = 240;

    /// <summary>Official: 210s blue phase before switching to 60s red warning on 2P/3P Michaela.</summary>
    public int MichaelaBlueSeconds { get; set; } = 210;

    /// <summary>Official: 60s red warning before -1500 (20%) fail gauge explosion on 2P/3P Michaela.</summary>
    public int MichaelaRedSeconds { get; set; } = 60;

    /// <summary>Official: 90s startup delay before angry gatekeeper unoccupied penalties begin.</summary>
    public int AngryStartSeconds { get; set; } = 90;

    /// <summary>When true, randomly picks from all PVF Normal (11..14/21..24) &amp; Hard (21/22, 31/32) opening branches.</summary>
    public bool RandomizeOpeningPresets { get; set; } = false;

    /// <summary>When true, Hard clear opens raid auction at HardAuctionProbabilityBps (35% = 3500). Default false for deterministic tests.</summary>
    public bool HardAuctionEnabled { get; set; } = false;

    /// <summary>Official: 3500 (35.00% out of 10000) probability of Hard clear raid auction.</summary>
    public int HardAuctionProbabilityBps { get; set; } = 3500;

    public int EffectiveRetreatRetrySeconds() =>
        Math.Max(0, FriendSquadMode ? FriendRetreatRetrySeconds : RetreatRetrySeconds);

    public double EffectiveIntrudeDelaySeconds()
    {
        double raw = FriendSquadMode
            ? Math.Max(IntrudeDelaySeconds, FriendIntrudeDelaySeconds)
            : IntrudeDelaySeconds;
        return Math.Clamp(raw, 1.0, 30.0);
    }

    public double EffectiveIntrudeLoadGraceSeconds() =>
        Math.Clamp(IntrudeLoadGraceSeconds, 0.0, 30.0);

    public int ScaleFailDrain(int officialAmount, bool isUnoccupiedPenalty, bool singleSquadBusyElsewhere)
    {
        if (officialAmount <= 0) return 0;
        double scale = isUnoccupiedPenalty
            ? (FriendSquadMode && singleSquadBusyElsewhere ? FriendBusyUnoccupiedPenaltyScale : UnoccupiedPenaltyScale)
            : (FriendSquadMode ? FriendNaturalFailDrainScale : NaturalFailDrainScale);
        if (scale <= 0) return 0;
        return Math.Max(1, (int)Math.Round(officialAmount * scale));
    }

    public MichaelaHardRulesOptions Clone() => new()
    {
        FriendSquadMode = FriendSquadMode,
        AutoIntrudeEnabled = AutoIntrudeEnabled,
        IntrudeDelaySeconds = IntrudeDelaySeconds,
        FriendIntrudeDelaySeconds = FriendIntrudeDelaySeconds,
        IntrudeLoadGraceSeconds = IntrudeLoadGraceSeconds,
        EnforceGatekeeperLock = EnforceGatekeeperLock,
        RetreatRetrySeconds = RetreatRetrySeconds,
        FriendRetreatRetrySeconds = FriendRetreatRetrySeconds,
        UnoccupiedPenaltyScale = UnoccupiedPenaltyScale,
        FriendBusyUnoccupiedPenaltyScale = FriendBusyUnoccupiedPenaltyScale,
        NaturalFailDrainScale = NaturalFailDrainScale,
        FriendNaturalFailDrainScale = FriendNaturalFailDrainScale,
        PhaseCoinLimit = PhaseCoinLimit,
        ChainRefillSeconds = ChainRefillSeconds,
        ChainOutLocationLockSeconds = ChainOutLocationLockSeconds,
        ReviveCountdownSeconds = ReviveCountdownSeconds,
        MichaelaBlueSeconds = MichaelaBlueSeconds,
        MichaelaRedSeconds = MichaelaRedSeconds,
        AngryStartSeconds = AngryStartSeconds,
        RandomizeOpeningPresets = RandomizeOpeningPresets,
        HardAuctionEnabled = HardAuctionEnabled,
        HardAuctionProbabilityBps = HardAuctionProbabilityBps,
    };
}
