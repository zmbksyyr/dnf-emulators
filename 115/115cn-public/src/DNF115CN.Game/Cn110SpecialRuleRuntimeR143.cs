#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    internal sealed record Cn110SpecialRuleSnapshotR143(
        int ChannelType,
        uint Dungeon,
        uint[] RouteMaps,
        int[] TrialBossOrder,
        int Stage,
        int Revives,
        DateTimeOffset Deadline,
        bool TimedOut,
        bool Failed,
        bool Clear,
        bool Settled,
        int Mode,
        DateTimeOffset FrozenAt);

    private sealed class Cn110SpecialRuleStateR143
    {
        internal Cn110SpecialRuleStateR143(
            int channelType,
            uint dungeon,
            DateTimeOffset started,
            DateTimeOffset deadline,
            int mode,
            int[] trialBossOrder)
        {
            ChannelType = channelType;
            Dungeon = dungeon;
            Started = started;
            Deadline = deadline;
            Mode = mode;
            TrialBossOrder = trialBossOrder;
        }

        internal int ChannelType { get; }
        internal uint Dungeon { get; }
        internal DateTimeOffset Started { get; }
        internal DateTimeOffset Deadline { get; set; }
        internal int Mode { get; }
        internal int[] TrialBossOrder { get; }
        internal List<uint> RouteMaps { get; } = new();
        internal HashSet<(int Room, int Layer)> Scenes { get; } = new();
        internal int LastLifeRequestCount { get; set; }
        internal int Revives { get; set; }
        internal int ReviveBonus { get; set; }
        internal bool Failed { get; set; }
        internal Cn110SpecialRuleSnapshotR143? Frozen { get; set; }
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110SpecialRuleStateR143>
        Cn110SpecialRuleRunsR143 = new();

    private void BindSpecialRulesR143(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        int channelType)
    {
        DateTimeOffset now = Clock.GetLocalNow();
        int seed = StableSpecialSeedR143(run.RunId, run.Profile.Id);
        DateTimeOffset deadline = channelType switch
        {
            101 => now.AddSeconds(Cn110ConquestR34.Get(Cn110ConquestR34.Dungeon.MoonLake).ReconnectSeconds),
            130 => now.AddSeconds(Cn110EmberResistanceR34.TimeLimitSeconds),
            113 => Cn110WorldBossR34.Start(now, run.Profile.IsPractice).Deadline,
            _ => now.AddSeconds(Cn110ConquestR34.Get(Cn110ConquestR34.Dungeon.FinalTrial).ReconnectSeconds)
        };
        int[] order = channelType == 122
            ? Cn110ConquestR34.TrialBossOrder(seed)
            : Array.Empty<int>();

        Cn110SpecialRuleRunsR143.Remove(run);
        var state = new Cn110SpecialRuleStateR143(
                channelType,
                run.Profile.Id,
                now,
                deadline,
                run.Profile.Difficulty,
                order);
        Cn110SpecialRuleRunsR143.Add(run, state);
        StartSpecialRulePersistenceR151(connection, character, run, state);
    }

    // InstallRoom reaches entry, graph/sequential movement and reconnect replay.  The
    // scene key makes this observer idempotent, so replay cannot advance a stage twice.
    private void ObserveSpecialRulesRoomR143(QuestAdventureState run)
    {
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state) ||
            state.Dungeon != run.Profile.Id || state.Frozen != null ||
            !state.Scenes.Add((run.Room, run.Layer)))
        {
            return;
        }

        uint map = run.CurrentRoom.Map.MapId;
        if (!state.RouteMaps.Contains(map)) state.RouteMaps.Add(map);

        DateTimeOffset now = Clock.GetLocalNow();
        if (state.ChannelType == 130 && now >= state.Deadline) state.Failed = true;
        PersistSpecialRulesR151(run);
    }

    internal static bool CanSpecialRuleReviveR143(QuestAdventureState run, out bool allowOverrideMapRebirth)
    {
        allowOverrideMapRebirth = false;
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state) ||
            state.Dungeon != run.Profile.Id || state.Frozen != null)
        {
            return true;
        }
        if (state.Failed) return false;
        if (state.ChannelType == 101)
        {
            allowOverrideMapRebirth = true;
            return state.Revives < Cn110ConquestR34.MoonLakeMaxRevives(state.ReviveBonus);
        }
        if (state.ChannelType == 122)
        {
            return state.Revives < Cn110ConquestR34.Get(Cn110ConquestR34.Dungeon.FinalTrial).Revives;
        }
        if (state.ChannelType == 130)
        {
            return false;
        }
        return true;
    }

    public static void GrantMoonLakeReviveBonusR143(QuestAdventureState run, int bonus)
    {
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state) ||
            state.ChannelType != 101 || state.Frozen != null)
        {
            return;
        }
        state.ReviveBonus = Math.Clamp(state.ReviveBonus + bonus, 0, 4);
        PersistSpecialRulesR151(run);
    }

    public static bool TrySpecialRuleLiveStateR143(
        QuestAdventureState run,
        out int channelType,
        out int revives,
        out int maxRevives,
        out DateTimeOffset deadline)
    {
        channelType = 0;
        revives = 0;
        maxRevives = 0;
        deadline = default;
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state)) return false;
        channelType = state.ChannelType;
        revives = state.Revives;
        maxRevives = state.ChannelType switch
        {
            101 => Cn110ConquestR34.MoonLakeMaxRevives(state.ReviveBonus),
            122 => Cn110ConquestR34.Get(Cn110ConquestR34.Dungeon.FinalTrial).Revives,
            _ => 0
        };
        deadline = state.Deadline;
        return true;
    }

    internal static int CountSpecialRuleLifeEventsR143(int channelType, IEnumerable<string> lifeRequests)
    {
        if (channelType == 130)
        {
            return lifeRequests.Count();
        }
        return lifeRequests.Count(request => request.StartsWith("41:", StringComparison.Ordinal));
    }

    // Character-life requests are the existing, decoded revive evidence.  Practice
    // world-boss runs keep their full clock; other modes lose twenty seconds per
    // accepted, distinct revive request as required by the already reviewed R34 rule.
    internal static void ObserveSpecialRulesLifeR143(QuestAdventureState run)
    {
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state) ||
            state.Dungeon != run.Profile.Id || state.Frozen != null)
        {
            return;
        }

        int accepted = CountSpecialRuleLifeEventsR143(state.ChannelType, run.LifeRequests);
        int delta = Math.Max(0, accepted - state.LastLifeRequestCount);
        state.LastLifeRequestCount = accepted;
        if (delta == 0) return;

        if (state.ChannelType == 101)
        {
            int maximum = Cn110ConquestR34.MoonLakeMaxRevives(state.ReviveBonus);
            state.Revives = Math.Min(maximum, state.Revives + delta);
        }
        else if (state.ChannelType == 113)
        {
            state.Revives += delta;
            if (!run.Profile.IsPractice) state.Deadline = state.Deadline.AddSeconds(-20 * delta);
        }
        else if (state.ChannelType == 122)
        {
            int maximum = Cn110ConquestR34.Get(Cn110ConquestR34.Dungeon.FinalTrial).Revives;
            state.Revives = Math.Min(maximum, state.Revives + delta);
        }
        else if (state.ChannelType == 130)
        {
            // The update log states that death ends Ember Resistance.  A life request
            // is the strongest decoded evidence available without inventing its UI.
            state.Failed = true;
        }
        PersistSpecialRulesR151(run);
    }

    private void FreezeSpecialRulesR143(QuestAdventureState run)
    {
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state) ||
            state.Dungeon != run.Profile.Id || state.Frozen != null)
        {
            return;
        }

        DateTimeOffset now = Clock.GetLocalNow();
        bool timedOut = now >= state.Deadline;
        if (state.ChannelType == 130 && timedOut) state.Failed = true;
        int stage = state.ChannelType switch
        {
            122 => Math.Min(4, state.Scenes.Count),
            130 => state.RouteMaps.Count,
            _ => state.Scenes.Count
        };
        state.Frozen = new Cn110SpecialRuleSnapshotR143(
            state.ChannelType,
            state.Dungeon,
            state.RouteMaps.ToArray(),
            state.TrialBossOrder.ToArray(),
            stage,
            state.Revives,
            state.Deadline,
            timedOut,
            state.Failed,
            run.Clear,
            run.Settled,
            state.Mode,
            now);
        PersistSpecialRulesR151(run);
    }

    internal static bool TrySpecialRuleSnapshotR143(
        QuestAdventureState run,
        out Cn110SpecialRuleSnapshotR143? snapshot)
    {
        snapshot = null;
        if (!Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state)) return false;
        snapshot = state.Frozen;
        return snapshot != null;
    }

    private static int StableSpecialSeedR143(string runId, uint dungeon)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{runId}/{dungeon}"));
        return BinaryPrimitives.ReadInt32LittleEndian(hash);
    }
}
