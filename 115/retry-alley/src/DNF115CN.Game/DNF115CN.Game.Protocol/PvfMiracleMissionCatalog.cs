#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Parsed current-CN PVF mission rows for Miracle Mission (event 885).</summary>
public enum MissionConditionKind
{
    Unknown,
    PlayGuide,
    ClearMaleficDungeon,
    ClearEndkeeperOfOrder,
    DfMission,
    ClearJooncheonHigherDungeon,
    ClearLegionOrRaid,
    Connect,
    ClearProperDungeon,
    DailyDfMission,
    ClearDailyMission,
    WeeklyDfMission,
    ClearWeeklyMission
}

public enum MissionResetPeriod { None, Daily, Weekly }

public sealed class PvfMiracleMissionCatalog
{
    public const uint EventId = 885;

    public sealed record Reward(uint ItemId, uint Count);
    public sealed record AdditionalEventValue(int Event, uint Value, int RawMode);
    public sealed record Threshold(int Order, string Condition, int Goal, Reward Reward)
    {
        public AdditionalEventValue? AdditionalValue { get; init; }
    }
    public sealed record Mission(
        int Index,
        int? PriorMissionIndex,
        int DailyMaxCount,
        int WeeklyMaxCount,
        int StepCount,
        IReadOnlyList<Threshold> Thresholds,
        IReadOnlyList<int> ClearParameters)
    {
        public MissionResetPeriod ResetPeriod { get; init; }
    }

    public static MissionConditionKind ClassifyCondition(string? condition) => condition?.Trim().ToLowerInvariant() switch
    {
        "play guide" => MissionConditionKind.PlayGuide,
        "clear malefic dungeon" => MissionConditionKind.ClearMaleficDungeon,
        "clear endkeeper of order" => MissionConditionKind.ClearEndkeeperOfOrder,
        "df mission" => MissionConditionKind.DfMission,
        "clear jooncheon higher dungeon" => MissionConditionKind.ClearJooncheonHigherDungeon,
        "clear legion or raid" => MissionConditionKind.ClearLegionOrRaid,
        "connect" => MissionConditionKind.Connect,
        "clear proper dungeon" => MissionConditionKind.ClearProperDungeon,
        "daily df mission" => MissionConditionKind.DailyDfMission,
        "clear daily mission" => MissionConditionKind.ClearDailyMission,
        "weekly df mission" => MissionConditionKind.WeeklyDfMission,
        "clear weekly mission" => MissionConditionKind.ClearWeeklyMission,
        _ => MissionConditionKind.Unknown
    };

    public IReadOnlyList<Mission> Missions { get; }

    public bool TryGetMission(int index, out Mission? mission)
    {
        if ((uint)index < (uint)Missions.Count && Missions[index].Index == index)
        {
            mission = Missions[index];
            return true;
        }
        mission = null;
        return false;
    }

    public bool IsPrerequisiteSatisfied(int index, Func<int, bool> isMissionSatisfied)
    {
        ArgumentNullException.ThrowIfNull(isMissionSatisfied);
        if (!TryGetMission(index, out Mission? mission)) return false;
        return !mission.PriorMissionIndex.HasValue || isMissionSatisfied(mission.PriorMissionIndex.Value);
    }

    private PvfMiracleMissionCatalog(List<Mission> missions) => Missions = missions.AsReadOnly();

    public static PvfMiracleMissionCatalog FromTokens(IReadOnlyList<PvfToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var missions = new List<Mission>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Label != "mission") continue;
            int end = FindClose(tokens, i + 1, "/mission");
            missions.Add(ParseMission(tokens, i + 1, end));
            i = end;
        }

        if (missions.Count != 20 || missions.Select(m => m.Index).Distinct().Count() != 20 ||
            !missions.Select(m => m.Index).Order().SequenceEqual(Enumerable.Range(0, 20)))
            throw Bad("expected unique mission indices 0..19");
        return new PvfMiracleMissionCatalog(missions.OrderBy(m => m.Index).ToList());
    }

    private static Mission ParseMission(IReadOnlyList<PvfToken> tokens, int start, int end)
    {
        int index = RequiredInt(tokens, start, end, "index");
        int? prior = OptionalInt(tokens, start, end, "prior mission index");
        int daily = OptionalInt(tokens, start, end, "daily max count") ?? 0;
        int weekly = OptionalInt(tokens, start, end, "weekly max count") ?? 0;
        int stepCount = CountLabels(tokens, start, end, "step");
        if (index is < 0 or >= 20 || daily < 0 || weekly < 0 ||
            (prior.HasValue && (prior.Value < 0 || prior.Value >= index)))
            throw Bad("invalid mission index, prerequisite, or quota");

        List<PvfToken> conditionValues = SectionValues(tokens, start, end, "clear condition");
        List<PvfToken> rewardValues = SectionValues(tokens, start, end, "reward");
        if (conditionValues.Count == 0 || conditionValues.Count % 2 != 0 || rewardValues.Count == 0 || rewardValues.Count % 2 != 0)
            throw Bad($"mission {index} has incomplete condition or reward pairs");
        int tierCount = conditionValues.Count / 2;
        if (rewardValues.Count / 2 != tierCount || (stepCount != 0 && stepCount != tierCount))
            throw Bad($"mission {index} step, condition, and reward counts differ");

        List<PvfToken> orderValues = SectionValues(tokens, start, end, "order");
        if (orderValues.Count != 0 && orderValues.Count != tierCount)
            throw Bad($"mission {index} order and threshold counts differ");
        List<PvfToken> additionalValues = SectionValues(tokens, start, end, "addtional event value");
        if (additionalValues.Count != 0 && additionalValues.Count != tierCount * 3)
            throw Bad($"mission {index} additional value and threshold counts differ");
        var thresholds = new List<Threshold>(tierCount);
        var seenOrders = new HashSet<int>();
        for (int tier = 0; tier < tierCount; tier++)
        {
            int order = orderValues.Count == 0 ? tier : Integer(orderValues[tier]);
            string condition = Text(conditionValues[tier * 2]);
            int goal = Integer(conditionValues[tier * 2 + 1]);
            int item = Integer(rewardValues[tier * 2]);
            int count = Integer(rewardValues[tier * 2 + 1]);
            if (order < 0 || !seenOrders.Add(order) || condition.Length == 0 || goal <= 0 || item <= 0 || count <= 0)
                throw Bad($"mission {index} has an invalid threshold or reward");
            AdditionalEventValue? additional = null;
            if (additionalValues.Count != 0)
            {
                int target = Integer(additionalValues[tier * 3]);
                int value = Integer(additionalValues[tier * 3 + 1]);
                int rawMode = Integer(additionalValues[tier * 3 + 2]);
                if (target <= 0 || value < 0) throw Bad($"mission {index} invalid additional event value");
                additional = new(target, checked((uint)value), rawMode);
            }
            thresholds.Add(new Threshold(order, condition, goal, new Reward(checked((uint)item), checked((uint)count))) { AdditionalValue = additional });
        }
        thresholds.Sort((left, right) => left.Order.CompareTo(right.Order));

        List<PvfToken> resetValues = SectionValues(tokens, start, end, "reset");
        if (resetValues.Count != 1) throw Bad($"mission {index} requires one reset value");
        MissionResetPeriod reset = Text(resetValues[0]) switch
        {
            "none" => MissionResetPeriod.None,
            "daily" => MissionResetPeriod.Daily,
            "weekly" => MissionResetPeriod.Weekly,
            _ => throw Bad($"mission {index} has an unknown reset period")
        };
        int[] parameters = SectionValues(tokens, start, end, "clear param").Select(Integer).ToArray();
        MissionConditionKind kind = ClassifyCondition(thresholds[0].Condition);
        if (kind is MissionConditionKind.ClearDailyMission or MissionConditionKind.ClearWeeklyMission)
        {
            if (parameters.Length == 0 || parameters.Length % 2 != 0)
                throw Bad($"mission {index} requires referenced mission/order pairs");
            var references = new HashSet<int>();
            for (int i = 0; i < parameters.Length; i += 2)
                if (parameters[i] < 0 || parameters[i] >= index || parameters[i + 1] < -1 || !references.Add(parameters[i]))
                    throw Bad($"mission {index} has invalid aggregate references");
        }
        return new Mission(index, prior, daily, weekly, stepCount,
            thresholds.AsReadOnly(), Array.AsReadOnly(parameters)) { ResetPeriod = reset };
    }

    private static List<PvfToken> SectionValues(IReadOnlyList<PvfToken> tokens, int start, int end, string label)
    {
        var values = new List<PvfToken>();
        for (int i = start; i < end; i++)
        {
            if (tokens[i].Label != label) continue;
            for (int j = i + 1; j < end && tokens[j].Label is null; j++) values.Add(tokens[j]);
        }
        return values;
    }

    private static int CountLabels(IReadOnlyList<PvfToken> tokens, int start, int end, string label)
    {
        int count = 0;
        for (int i = start; i < end; i++) if (tokens[i].Label == label) count++;
        return count;
    }

    private static int RequiredInt(IReadOnlyList<PvfToken> tokens, int start, int end, string label) =>
        OptionalInt(tokens, start, end, label) ?? throw Bad($"missing [{label}]");

    private static int? OptionalInt(IReadOnlyList<PvfToken> tokens, int start, int end, string label)
    {
        List<PvfToken> values = SectionValues(tokens, start, end, label);
        if (values.Count == 0) return null;
        if (values.Count != 1) throw Bad($"[{label}] must have one value");
        return Integer(values[0]);
    }

    private static int FindClose(IReadOnlyList<PvfToken> tokens, int start, string close)
    {
        for (int i = start; i < tokens.Count; i++) if (tokens[i].Label == close) return i;
        throw Bad("missing " + close);
    }

    private static int Integer(PvfToken token)
    {
        if (!token.IsInteger) throw Bad("expected integer token");
        return token.Bits;
    }

    private static string Text(PvfToken token)
    {
        if (token.Label is not null || token.IsInteger) throw Bad("expected text token");
        return (token.Text ?? string.Empty).Trim().Trim('`');
    }

    private static InvalidDataException Bad(string message) => new("ACT-885 PVF mission: " + message);
}