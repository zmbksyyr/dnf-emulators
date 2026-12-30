using System;
using System.Collections.Generic;
using System.Globalization;

namespace DNFOrigin.Dungeon;

/// <summary>
/// Runtime switches for the dungeon timing work. Everything defaults to the vanilla
/// (unpatched) behaviour: if no variable is present the server keeps sending exactly
/// what it sent before, in exactly the same order.
///
/// Reading environment variables on every call is intentional. A restart is not needed
/// to roll a feature back, and a rolled-back process cannot be left in a half state
/// because nothing is cached between kills.
/// </summary>
public sealed record DungeonTimingOptions
{
    /// <summary>Master switch. Turns all three features on without listing them.</summary>
    public const string MasterVariable = "DFO_DUNGEON_FIX";

    /// <summary>Feature A: flush a monster's ground rows in the dispatch that killed it.</summary>
    public const string DropOnDeathVariable = "DFO_DROP_ON_DEATH";

    /// <summary>Feature A/B tuning: ground rows per N38 body (1..255).</summary>
    public const string DropChunkVariable = "DFO_DROP_CHUNK";

    /// <summary>Feature A/B tuning: pause between two N38 bodies of the same death.</summary>
    public const string DropPaceVariable = "DFO_DROP_PACE_MS";

    /// <summary>Feature B: split the room-clear tail instead of firing it in one burst.</summary>
    public const string ClearBatchVariable = "DFO_CLEAR_BATCH";

    /// <summary>Feature B tuning: pause between clear-tail phases and between replayed deaths.</summary>
    public const string ClearPaceVariable = "DFO_CLEAR_PACE_MS";

    /// <summary>Feature C: a boss death retires the rest of its room.</summary>
    public const string BossClearRoomVariable = "DFO_BOSS_CLEAR_ROOM";

    /// <summary>Feature C guard: hard cap on actors retired by one boss death.</summary>
    public const string BossSweepMaxVariable = "DFO_BOSS_SWEEP_MAX";

    /// <summary>Feature C tuning: pause between two retire notifications.</summary>
    public const string BossSweepPaceVariable = "DFO_BOSS_SWEEP_PACE_MS";

    /// <summary>Feature C guard: also retire other boss-rank actors in the room.</summary>
    public const string BossSweepOtherBossesVariable = "DFO_BOSS_SWEEP_BOSSES";

    /// <summary>Feature C guard: also retire clear-signal (non blocking) actors.</summary>
    public const string BossSweepSignalsVariable = "DFO_BOSS_SWEEP_SIGNALS";

    /// <summary>Diagnostics: append one line per emitted batch to this path.</summary>
    public const string TraceVariable = "DFO_TRACE";

    /// <summary>Feature D: widen the death search to the whole run and book unknown targets.</summary>
    public const string DeathFallbackVariable = "DFO_DEATH_FALLBACK";

    /// <summary>Feature D-3: count an unknown kill towards quest objectives (needs a code).</summary>
    public const string DeathFallbackKillVariable = "DFO_DEATH_FALLBACK_KILL";

    /// <summary>Feature D-3: roll default rewards for an unknown kill. Off by default.</summary>
    public const string DeathFallbackDropVariable = "DFO_DEATH_FALLBACK_DROP";

    /// <summary>Feature D-3: monster code an unknown kill is accounted as. 0 = use the run hunt monster.</summary>
    public const string DeathFallbackCodeVariable = "DFO_DEATH_FALLBACK_CODE";

    public const int DefaultDropChunkRows = 32;
    public const int DefaultDropPaceMs = 0;
    public const int DefaultClearPaceMs = 0;
    public const int DefaultBossSweepMax = 64;
    public const int DefaultBossSweepPaceMs = 0;

    public bool Enabled { get; init; }

    public bool DropOnDeath { get; init; }

    public int DropChunkRows { get; init; } = DefaultDropChunkRows;

    public int DropPaceMs { get; init; } = DefaultDropPaceMs;

    public bool ClearBatch { get; init; }

    public int ClearPaceMs { get; init; } = DefaultClearPaceMs;

    public bool BossClearRoom { get; init; }

    public int BossSweepMaxActors { get; init; } = DefaultBossSweepMax;

    public int BossSweepPaceMs { get; init; } = DefaultBossSweepPaceMs;

    public bool BossSweepOtherBosses { get; init; }

    public bool BossSweepClearSignals { get; init; } = true;

    public bool DeathFallback { get; init; }

    public bool DeathFallbackCountsKill { get; init; } = true;

    public bool DeathFallbackGrantsDrops { get; init; }

    public uint DeathFallbackMonsterCode { get; init; }

    public string? TracePath { get; init; }

    /// <summary>Options that reproduce the unpatched server exactly.</summary>
    public static DungeonTimingOptions Vanilla { get; } = new DungeonTimingOptions
    {
        Enabled = false,
        DropOnDeath = false,
        ClearBatch = false,
        BossClearRoom = false,
        BossSweepOtherBosses = false,
        BossSweepClearSignals = false,
        BossSweepMaxActors = DefaultBossSweepMax,
        DeathFallback = false,
        DeathFallbackCountsKill = false,
        DeathFallbackGrantsDrops = false,
    };

    /// <summary>
    /// Snapshot of the process environment. <paramref name="read"/> exists so tests can
    /// feed a dictionary without touching the real process environment.
    /// </summary>
    public static DungeonTimingOptions FromEnvironment(Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;

        bool master = Flag(read, MasterVariable) ?? false;
        bool? drop = Flag(read, DropOnDeathVariable);
        bool? batch = Flag(read, ClearBatchVariable);
        bool? boss = Flag(read, BossClearRoomVariable);
        bool? fallback = Flag(read, DeathFallbackVariable);

        bool dropOnDeath = drop ?? master;
        bool clearBatch = batch ?? master;
        bool bossClearRoom = boss ?? master;
        bool deathFallback = fallback ?? false;

        return new DungeonTimingOptions
        {
            Enabled = master || dropOnDeath || clearBatch || bossClearRoom || deathFallback,
            DropOnDeath = dropOnDeath,
            DropChunkRows = Clamp(Number(read, DropChunkVariable) ?? DefaultDropChunkRows, 1, 255),
            DropPaceMs = Clamp(Number(read, DropPaceVariable) ?? DefaultDropPaceMs, 0, 5000),
            ClearBatch = clearBatch,
            ClearPaceMs = Clamp(Number(read, ClearPaceVariable) ?? DefaultClearPaceMs, 0, 5000),
            BossClearRoom = bossClearRoom,
            BossSweepMaxActors = Clamp(Number(read, BossSweepMaxVariable) ?? DefaultBossSweepMax, 0, 4096),
            BossSweepPaceMs = Clamp(Number(read, BossSweepPaceVariable) ?? DefaultBossSweepPaceMs, 0, 5000),
            BossSweepOtherBosses = Flag(read, BossSweepOtherBossesVariable) ?? false,
            BossSweepClearSignals = Flag(read, BossSweepSignalsVariable) ?? true,
            DeathFallback = deathFallback,
            DeathFallbackCountsKill = Flag(read, DeathFallbackKillVariable) ?? true,
            DeathFallbackGrantsDrops = Flag(read, DeathFallbackDropVariable) ?? false,
            DeathFallbackMonsterCode = (uint)Clamp(Number(read, DeathFallbackCodeVariable) ?? 0, 0, int.MaxValue),
            TracePath = Trimmed(read, TraceVariable),
        };
    }

    /// <summary>Compact form used in the server log so a session records which switches were live.</summary>
    public string Describe()
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"enabled={Enabled} dropOnDeath={DropOnDeath} chunk={DropChunkRows} dropPace={DropPaceMs} " +
            $"clearBatch={ClearBatch} clearPace={ClearPaceMs} bossClearRoom={BossClearRoom} " +
            $"sweepMax={BossSweepMaxActors} sweepPace={BossSweepPaceMs} sweepBosses={BossSweepOtherBosses} " +
            $"sweepSignals={BossSweepClearSignals} deathFallback={DeathFallback} " +
            $"fallbackKill={DeathFallbackCountsKill} fallbackDrop={DeathFallbackGrantsDrops} " +
            $"fallbackCode={DeathFallbackMonsterCode} trace={TracePath ?? "-"}");
    }

    private static string? Trimmed(Func<string, string?> read, string name)
    {
        string? value = read(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        value = value.Trim();
        return value.Length == 0 ? null : value;
    }

    private static int? Number(Func<string, string?> read, string name)
    {
        string? raw = Trimmed(read, name);
        if (raw is null)
        {
            return null;
        }

        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
    }

    /// <summary>Accepts 1/0, true/false, yes/no, on/off. Anything else means "not set".</summary>
    private static bool? Flag(Func<string, string?> read, string name)
    {
        string? raw = Trimmed(read, name);
        if (raw is null)
        {
            return null;
        }

        switch (raw.ToLowerInvariant())
        {
            case "1":
            case "true":
            case "yes":
            case "on":
            case "y":
                return true;
            case "0":
            case "false":
            case "no":
            case "off":
            case "n":
                return false;
            default:
                return null;
        }
    }

    private static int Clamp(int value, int min, int max)
    {
        if (value < min)
        {
            return min;
        }

        return value > max ? max : value;
    }

    /// <summary>All variables this module understands, for documentation and log lines.</summary>
    public static IReadOnlyList<string> KnownVariables { get; } = new[]
    {
        MasterVariable,
        DropOnDeathVariable,
        DropChunkVariable,
        DropPaceVariable,
        ClearBatchVariable,
        ClearPaceVariable,
        BossClearRoomVariable,
        BossSweepMaxVariable,
        BossSweepPaceVariable,
        BossSweepOtherBossesVariable,
        BossSweepSignalsVariable,
        DeathFallbackVariable,
        DeathFallbackKillVariable,
        DeathFallbackDropVariable,
        DeathFallbackCodeVariable,
        TraceVariable,
    };
}
