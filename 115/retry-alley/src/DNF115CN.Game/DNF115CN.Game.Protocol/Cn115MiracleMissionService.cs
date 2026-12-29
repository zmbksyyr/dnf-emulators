#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Server-owned ACT-885 progress and reward claims.</summary>
public sealed class Cn115MiracleMissionService
{
    private const int EventId = 885;
    private const string Edition = "pvf-act885-policy-v1";
    private static readonly JsonSerializerOptions JsonOptions = new() { AllowDuplicateProperties = false };

    private sealed class State
    {
        [JsonRequired] public string DailyPeriod { get; set; } = "";
        [JsonRequired] public string WeeklyPeriod { get; set; } = "";
        [JsonRequired] public Dictionary<int, uint> Progress { get; set; } = new();
        [JsonRequired] public Dictionary<int, uint> DailyClaims { get; set; } = new();
        [JsonRequired] public Dictionary<int, uint> WeeklyClaims { get; set; } = new();
        [JsonRequired] public HashSet<string> ClaimedTiers { get; set; } = new(StringComparer.Ordinal);
        [JsonRequired] public Dictionary<int, int> LastClaimOrder { get; set; } = new();
        [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalFields { get; set; }
    }

    private readonly SqliteActivityEventStore store;
    private readonly PvfMiracleMissionCatalog catalog;
    private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> planReward;
    private readonly IProtocolLog log;

    // The scoped clock must be shared by all period writers, not only daily mission callbacks.
    public Func<long, long, DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
    private DateTimeOffset PeriodTime(long account, long character, DateTimeOffset fallback)
        => IsolatedFixtureUtc?.Invoke(account, character) ?? fallback;

    public Cn115MiracleMissionService(SqliteActivityEventStore store, PvfMiracleMissionCatalog catalog,
        Func<uint, uint, IReadOnlyList<MailAttachment>?> planReward, IProtocolLog log)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.planReward = planReward ?? throw new ArgumentNullException(nameof(planReward));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// [SERVER_POLICY] C681 on an authenticated selected-character session records one connect
    /// receipt per UTC day across sessions and process restarts. C680 word 0 claims eligible
    /// unclaimed tiers up to the PVF daily/weekly quota. The shared opcode acknowledgement is
    /// returned, while durable progress and unique reward mail remain authoritative server state.
    /// </summary>
    public async Task<bool> HandleAsync(GameConnectionState connection, CharacterRecord character,
        ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
    {
        if (command.Event != EventId || (opcode != ActivityEventCn115.RequestCommand && opcode != ActivityEventCn115.RewardCommand))
            return false;

        DateTimeOffset now = PeriodTime(character.AccountId, character.Id, DateTimeOffset.UtcNow);
        ActivityClaimStatus status;
        uint missionWord = command.Word(0);
        int claimedOrder = -1;
        if (opcode == ActivityEventCn115.RequestCommand)
        {
            status = RecordConnect(character.AccountId, character.Id, connection.ConnectionId, now);
        }
        else if (missionWord <= int.MaxValue)
        {
            var selection = Cn115TitleSync.CaptureSelection(connection);
            object? token = connection.Session.Token;
            void EnsureCurrent()
            {
                ct.ThrowIfCancellationRequested();
                if (token is null || !ReferenceEquals(token, connection.Session.Token) ||
                    !Cn115TitleSync.IsCurrentSelection(connection, character.AccountId, character.Id, selection))
                    throw new OperationCanceledException("ACT885 selected character changed", ct);
            }
            EnsureCurrent();
            status = ClaimEligibleGuarded(character.AccountId, character.Id, (int)missionWord, now, out claimedOrder, EnsureCurrent);
        }
        else
        {
            status = ActivityClaimStatus.Conflict;
        }

        bool accepted = status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed;
        byte[] reply = accepted
            ? ActivityEventCn115.Success(opcode, EventId, opcode == ActivityEventCn115.RequestCommand
                ? ReadOnlySpan<uint>.Empty : new[] { missionWord, checked((uint)Math.Max(claimedOrder, 0)) })
            : ActivityEventCn115.Failure(opcode, (ushort)(status == ActivityClaimStatus.MailboxFull
                ? ActivityEventCn115.SpaceError : ActivityEventCn115.SilentError), EventId);
        byte[] sealedBody = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, opcode, reply, true);
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, sealedBody), "CN115 ACT-885 reply", ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event885 C{opcode} word={missionWord} accepted={accepted} status={status} tier={claimedOrder}", connection.ConnectionId);
        return true;
    }

    private ActivityClaimStatus RecordConnect(long account, long character, long connectionId, DateTimeOffset now)
    {
        string day = now.UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            ActivityEventRecord? row = store.Find(account, EventId);
            State? state = ReadState(row);
            if (state is null) return ActivityClaimStatus.Conflict;
            NormalizePeriods(state, day, WeekKey(now));
            bool found = false;
            foreach (PvfMiracleMissionCatalog.Mission mission in catalog.Missions)
            {
                if (mission.Thresholds.Count == 0 || PvfMiracleMissionCatalog.ClassifyCondition(mission.Thresholds[0].Condition) != MissionConditionKind.Connect)
                    continue;
                found = true;
                uint goal = checked((uint)mission.Thresholds.Max(t => t.Goal));
                state.Progress[mission.Index] = Math.Min(checked(state.Progress.GetValueOrDefault(mission.Index) + 1), goal);
            }
            if (!found) return ActivityClaimStatus.Conflict;
            string recordKey = $"act885-connect-day:{day}";
            string fingerprint = Hash($"{Edition}|connect-day|{day}|account={account}");
            ActivityClaimStatus result = store.RecordProgress(account, EventId, Edition, row?.Revision ?? 0,
                SerializeState(state), recordKey, fingerprint, now.ToUnixTimeSeconds());
            if (result != ActivityClaimStatus.Stale) return result;
        }
        return ActivityClaimStatus.Stale;
    }

    /// <summary>[SERVER_POLICY] Count one validated proper ordinary clear, committed with settlement.</summary>
    public ActivityStateGrant? BuildProperDungeonClearGrant(long account, long character, string runId, uint dungeonId, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(runId)
            || !catalog.TryGetMission(11, out PvfMiracleMissionCatalog.Mission? mission)
            || mission is null || mission.Thresholds.Count == 0
            || mission.Thresholds.Any(t => PvfMiracleMissionCatalog.ClassifyCondition(t.Condition) != MissionConditionKind.ClearProperDungeon))
            return null;
        ActivityEventRecord? row = store.Find(account, EventId);
        now = PeriodTime(account, character, now);
        State? initial = ReadState(row);
        if (initial is null) return null;
        if (row is not null && row.Edition != Edition)
        {
            ActivityClaimStatus migration = store.RecordProgress(account, EventId, Edition, row.Revision,
                JsonSerializer.Serialize(initial, JsonOptions), "act885-empty-state-migration",
                Hash($"{Edition}|empty-state-migration|account={account}"), now.ToUnixTimeSeconds());
            if (migration is not (ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)) return null;
            row = store.Find(account, EventId);
            if (row is null || row.Edition != Edition) return null;
        }
        string day = now.UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        string week = WeekKey(now);
        string key = $"act885:proper-dungeon:{character}:{runId}";
        string fingerprint = Hash($"{Edition}|proper-dungeon|account={account}|character={character}|run={runId}|dungeon={dungeonId}");
        uint goal = checked((uint)mission.Thresholds.Max(t => t.Goal));
        return new ActivityStateGrant(EventId, Edition, json =>
        {
            State? state = json is null ? new State() : ReadState(new ActivityEventRecord(account, EventId, Edition, json, 0, 0));
            if (state is null) return null;
            NormalizePeriods(state, day, week);
            uint progress = state.Progress.GetValueOrDefault(mission.Index);
            state.Progress[mission.Index] = progress >= goal ? goal : checked(progress + 1);
            return SerializeState(state);
        }, key, fingerprint) { RequireMatchingEdition = true };
    }

    /// <summary>[SERVER_POLICY] A committed terminal Legion/Raid clear counts once and completes its category guide4.</summary>
    public ActivityStateGrant? BuildLegionRaidClearGrant(long account, long character, string sourceKey, DateTimeOffset now)
    {
        if (account <= 0 || character <= 0 || string.IsNullOrWhiteSpace(sourceKey) || now < DateTimeOffset.UnixEpoch
            || ReadState(store.Find(account, EventId)) is null) return null;
        now = PeriodTime(account, character, now);
        var targets = catalog.Missions.Where(m => m.Thresholds.Count > 0 && m.Thresholds.All(t =>
            PvfMiracleMissionCatalog.ClassifyCondition(t.Condition) == MissionConditionKind.ClearLegionOrRaid)).ToArray();
        if (!targets.Select(m => m.Index).SequenceEqual(new[] { 9, 18 })
            || !catalog.TryGetMission(4, out PvfMiracleMissionCatalog.Mission? guide) || guide is null
            || !guide.Thresholds.All(t => PvfMiracleMissionCatalog.ClassifyCondition(t.Condition) == MissionConditionKind.PlayGuide)) return null;
        string day = now.UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        string week = WeekKey(now), sourceHash = Hash($"{character}|{sourceKey}");
        string key = $"act885:legion-raid:{sourceHash}";
        string fingerprint = Hash($"{Edition}|legion-raid-clear|{sourceHash}");
        return new ActivityStateGrant(EventId, Edition, json =>
        {
            State? state = json is null ? new State() : ReadState(new ActivityEventRecord(account, EventId, Edition, json, 0, 0));
            if (state is null) return null;
            NormalizePeriods(state, day, week);
            foreach (PvfMiracleMissionCatalog.Mission mission in targets)
            {
                uint goal = checked((uint)mission.Thresholds.Max(t => t.Goal));
                state.Progress[mission.Index] = (uint)Math.Min(goal, (ulong)state.Progress.GetValueOrDefault(mission.Index) + 1);
            }
            state.Progress[guide.Index] = checked((uint)guide.Thresholds.Max(t => t.Goal));
            return SerializeState(state);
        }, key, fingerprint) { RequireMatchingEdition = true, EmptyMigrationEdition = "generic-v1" };
    }

    /// <summary>[SERVER_POLICY] Count persisted daily/weekly mission transitions in their committing transaction.</summary>
    public ActivityStateGrant? BuildDfMissionCompletionGrant(long account, long character, string sourceKey,
        int dailyCompleted, int weeklyCompleted, long nowMs)
    {
        if (account <= 0 || character <= 0 || string.IsNullOrWhiteSpace(sourceKey)
            || dailyCompleted < 0 || weeklyCompleted < 0 || dailyCompleted + (long)weeklyCompleted is <= 0 or > 64
            || nowMs < 0 || ReadState(store.Find(account, EventId)) is null) return null;
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(nowMs);
        string day = now.UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        string week = WeekKey(now);
        string sourceHash = Hash($"{character}|{day}|{sourceKey}");
        string key = $"act885:df-mission:{sourceHash}";
        string fingerprint = Hash($"{Edition}|df-mission|{sourceHash}|daily={dailyCompleted}|weekly={weeklyCompleted}");
        return new ActivityStateGrant(EventId, Edition, json =>
        {
            State? state = json is null ? new State() : ReadState(new ActivityEventRecord(account, EventId, Edition, json, 0, 0));
            if (state is null) return null;
            NormalizePeriods(state, day, week);
            foreach (PvfMiracleMissionCatalog.Mission mission in catalog.Missions)
            {
                MissionConditionKind kind = PvfMiracleMissionCatalog.ClassifyCondition(mission.Thresholds[0].Condition);
                uint amount = kind switch
                {
                    MissionConditionKind.DfMission => checked((uint)(dailyCompleted + weeklyCompleted)),
                    MissionConditionKind.DailyDfMission => checked((uint)dailyCompleted),
                    MissionConditionKind.WeeklyDfMission => checked((uint)weeklyCompleted),
                    _ => 0
                };
                if (amount == 0) continue;
                uint goal = checked((uint)mission.Thresholds.Max(t => t.Goal));
                state.Progress[mission.Index] = (uint)Math.Min(goal, (ulong)state.Progress.GetValueOrDefault(mission.Index) + amount);
            }
            // [SERVER_POLICY] The first persisted DF mission completion also completes
            // its PVF prerequisite guide2. A panel read does not count as participation.
            if (catalog.TryGetMission(2, out PvfMiracleMissionCatalog.Mission? guide) && guide is not null
                && guide.Thresholds.All(t => PvfMiracleMissionCatalog.ClassifyCondition(t.Condition) == MissionConditionKind.PlayGuide))
                state.Progress[guide.Index] = checked((uint)guide.Thresholds.Max(t => t.Goal));
            return SerializeState(state);
        }, key, fingerprint) { RequireMatchingEdition = true, EmptyMigrationEdition = "generic-v1" };
    }

    private ActivityClaimStatus ClaimEligible(long account, long character, int missionIndex, DateTimeOffset now, out int claimedOrder) =>
        ClaimEligibleGuarded(account, character, missionIndex, now, out claimedOrder, null);

    private ActivityClaimStatus ClaimEligibleGuarded(long account, long character, int missionIndex, DateTimeOffset now, out int claimedOrder, Action? ensureCurrent)
    {
        claimedOrder = -1;
        if (!catalog.TryGetMission(missionIndex, out PvfMiracleMissionCatalog.Mission? mission) || mission is null)
            return ActivityClaimStatus.Conflict;
        string day = now.UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        string week = WeekKey(now);
        ActivityEventRecord? row = store.Find(account, EventId);
        State? current = ReadState(row);
        if (current is null) return ActivityClaimStatus.Conflict;
        NormalizePeriods(current, day, week);

        bool prerequisite = catalog.IsPrerequisiteSatisfied(missionIndex, prior =>
        {
            if (!catalog.TryGetMission(prior, out PvfMiracleMissionCatalog.Mission? previous) || previous is null) return false;
            return previous.Thresholds.All(t => current.ClaimedTiers.Contains(TierKey(previous.Index, t.Order)));
        });
        if (!prerequisite) return ActivityClaimStatus.Conflict;

        uint progress = current.Progress.GetValueOrDefault(missionIndex);
        List<PvfMiracleMissionCatalog.Threshold> eligible = mission.Thresholds
            .Where(t => progress >= (uint)t.Goal && !current.ClaimedTiers.Contains(TierKey(missionIndex, t.Order)))
            .OrderBy(t => t.Order).ToList();
        if (eligible.Count == 0)
        {
            if (current.LastClaimOrder.TryGetValue(missionIndex, out int previousOrder))
            {
                claimedOrder = previousOrder;
                return ActivityClaimStatus.Replayed;
            }
            return ActivityClaimStatus.Conflict;
        }

        uint allowance = checked((uint)eligible.Count);
        if (mission.DailyMaxCount > 0)
        {
            uint dailyMaximum = checked((uint)mission.DailyMaxCount);
            uint dailyUsed = current.DailyClaims.GetValueOrDefault(missionIndex);
            allowance = Math.Min(allowance, dailyUsed >= dailyMaximum ? 0u : dailyMaximum - dailyUsed);
        }
        if (mission.WeeklyMaxCount > 0)
        {
            uint weeklyMaximum = checked((uint)mission.WeeklyMaxCount);
            uint weeklyUsed = current.WeeklyClaims.GetValueOrDefault(missionIndex);
            allowance = Math.Min(allowance, weeklyUsed >= weeklyMaximum ? 0u : weeklyMaximum - weeklyUsed);
        }
        if (allowance == 0) return ActivityClaimStatus.Conflict;
        eligible = eligible.Take(checked((int)allowance)).ToList();

        var attachments = new List<MailAttachment>();
        foreach (PvfMiracleMissionCatalog.Threshold tier in eligible)
        {
            IReadOnlyList<MailAttachment>? planned = planReward(tier.Reward.ItemId, tier.Reward.Count);
            if (planned is null || planned.Count == 0) return ActivityClaimStatus.MailboxFull;
            attachments.AddRange(planned);
        }
        State next = Clone(current);
        foreach (PvfMiracleMissionCatalog.Threshold tier in eligible)
            next.ClaimedTiers.Add(TierKey(missionIndex, tier.Order));
        if (mission.DailyMaxCount > 0) next.DailyClaims[missionIndex] = checked(next.DailyClaims.GetValueOrDefault(missionIndex) + (uint)eligible.Count);
        if (mission.WeeklyMaxCount > 0) next.WeeklyClaims[missionIndex] = checked(next.WeeklyClaims.GetValueOrDefault(missionIndex) + (uint)eligible.Count);
        claimedOrder = eligible[^1].Order;
        next.LastClaimOrder[missionIndex] = claimedOrder;
        string claimKey = $"mission:{missionIndex}:tiers:{string.Join('-', eligible.Select(t => t.Order))}";
        // [SERVER_POLICY] UTC calendar days and ISO Monday weeks scope resettable rewards.
        // Non-resetting mission keys stay byte-compatible with the prior edition.
        if (mission.ResetPeriod != MissionResetPeriod.None)
            claimKey += ":period:" + (mission.ResetPeriod == MissionResetPeriod.Daily ? day : week);
        var linked = new List<ActivityStateGrant>();
        foreach (var tier in eligible)
        {
            var grant = Cn115Research389Progress.Create(mission, tier, Edition, day, week);
            if (grant is not null) linked.Add(grant);
        }
        string fingerprint = RewardFingerprint(mission, eligible, attachments);
        if (linked.Count != 0) fingerprint = Hash(fingerprint + "|" + string.Join('|', linked.Select(g => g.RecordKey + ":" + g.Fingerprint)));
        var mail = new ActivityRewardMail(
            new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"activity|{account}|{EventId}|{Edition}|{claimKey}")).AsSpan(0, 16)),
            Cn115ActivityEvents.Sender("Miracle Mission", EventId), attachments,
            checked(now.ToUnixTimeSeconds() + 2592000), "ACT-885 mission rewards");
        string serialized = JsonSerializer.Serialize(next, JsonOptions);
        return linked.Count == 0
            ? store.Claim(account, character, EventId, Edition, row?.Revision ?? 0, serialized, claimKey, fingerprint, mail, now.ToUnixTimeSeconds(), ensureCurrent)
            : store.ClaimWithLinkedProgress(account, character, EventId, Edition, row?.Revision ?? 0, serialized, claimKey, fingerprint, mail, now.ToUnixTimeSeconds(), linked, ensureCurrent);
    }

    private State? ReadState(ActivityEventRecord? row)
    {
        if (row is null) return new State();
        if (row.Edition != Edition)
        {
            // The previous generic router created empty event rows. Migrate only an empty
            // generic-v1 row. Preserve every non-empty or unknown edition without rewriting it.
            if (row.Edition == "generic-v1" && string.Equals(row.State.Trim(), "{}", StringComparison.Ordinal))
                return new State();
            return null;
        }
        try
        {
            State? state = JsonSerializer.Deserialize<State>(row.State, JsonOptions);
            return state is { Progress: not null, DailyClaims: not null, WeeklyClaims: not null, ClaimedTiers: not null, LastClaimOrder: not null } ? state : null;
        }
        catch (JsonException) { return null; }
    }

    private void NormalizePeriods(State state, string day, string week)
    {
        if (state.DailyPeriod != day)
        {
            ResetMissions(state, MissionResetPeriod.Daily);
            state.DailyClaims.Clear();
            state.DailyPeriod = day;
        }
        if (state.WeeklyPeriod != week)
        {
            ResetMissions(state, MissionResetPeriod.Weekly);
            state.WeeklyClaims.Clear();
            state.WeeklyPeriod = week;
        }
        RefreshAggregates(state);
    }

    private void ResetMissions(State state, MissionResetPeriod reset)
    {
        foreach (PvfMiracleMissionCatalog.Mission mission in catalog.Missions)
        {
            if (mission.ResetPeriod != reset) continue;
            state.Progress.Remove(mission.Index);
            state.LastClaimOrder.Remove(mission.Index);
            string prefix = mission.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
            state.ClaimedTiers.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    private void RefreshAggregates(State state)
    {
        // [SERVER_POLICY] A referenced mission is complete when its PVF thresholds are met.
        // Parameter -1 means all tiers. Reward collection is independent of completion.
        foreach (PvfMiracleMissionCatalog.Mission mission in catalog.Missions)
        {
            MissionConditionKind kind = PvfMiracleMissionCatalog.ClassifyCondition(mission.Thresholds[0].Condition);
            if (kind is not (MissionConditionKind.ClearDailyMission or MissionConditionKind.ClearWeeklyMission)) continue;
            uint completed = 0;
            for (int i = 0; i < mission.ClearParameters.Count; i += 2)
            {
                int reference = mission.ClearParameters[i], order = mission.ClearParameters[i + 1];
                if (!catalog.TryGetMission(reference, out PvfMiracleMissionCatalog.Mission? prior) || prior is null) continue;
                var required = prior.Thresholds.Where(t => order < 0 || t.Order == order).ToArray();
                if (required.Length > 0 && required.All(t => state.Progress.GetValueOrDefault(reference) >= (uint)t.Goal)) completed++;
            }
            state.Progress[mission.Index] = completed;
        }
    }

    private string SerializeState(State state)
    {
        RefreshAggregates(state);
        return JsonSerializer.Serialize(state, JsonOptions);
    }

    private static State Clone(State state) => new()
    {
        DailyPeriod = state.DailyPeriod,
        WeeklyPeriod = state.WeeklyPeriod,
        Progress = new Dictionary<int, uint>(state.Progress),
        DailyClaims = new Dictionary<int, uint>(state.DailyClaims),
        WeeklyClaims = new Dictionary<int, uint>(state.WeeklyClaims),
        ClaimedTiers = new HashSet<string>(state.ClaimedTiers, StringComparer.Ordinal),
        LastClaimOrder = new Dictionary<int, int>(state.LastClaimOrder),
        AdditionalFields = state.AdditionalFields is null ? null : new Dictionary<string, JsonElement>(state.AdditionalFields)
    };

    private static string TierKey(int mission, int order) => $"{mission}:{order}";
    private static string WeekKey(DateTimeOffset now)
    {
        DateTime date = now.UtcDateTime.Date;
        return $"{System.Globalization.ISOWeek.GetYear(date)}-W{System.Globalization.ISOWeek.GetWeekOfYear(date):00}";
    }
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string RewardFingerprint(PvfMiracleMissionCatalog.Mission mission, IReadOnlyList<PvfMiracleMissionCatalog.Threshold> tiers, IReadOnlyList<MailAttachment> attachments)
    {
        StringBuilder input = new($"{Edition}|{mission.Index}|{string.Join(',', tiers.Select(t => $"{t.Order}:{t.Reward.ItemId}:{t.Reward.Count}"))}");
        foreach (MailAttachment attachment in attachments)
            input.Append('|').Append(attachment.Item).Append(':').Append(attachment.Quantity).Append(':').Append(Hash(Convert.ToHexString(attachment.State)));
        return Hash(input.ToString());
    }
}